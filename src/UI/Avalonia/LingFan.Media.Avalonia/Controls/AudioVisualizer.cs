using System;
using System.Buffers;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Avalonia;

/// <summary>
/// 音频可视化控件。显示频谱/波形/柱状频谱。
/// </summary>
/// <remarks>
/// <para><b>异步策略</b>：全部同步——
/// Render 受 Avalonia void 签名硬限制（原生回调），OnData/OnAudioFrame 为纯内存 Span 操作。
/// 无任何 I/O 或 await，补 async 即伪异步（禁止）。</para>
/// <para><b>数据源</b>：对接真实音频管线数据（通过 <see cref="IMediaPlayer.AudioDataAvailable"/>
/// 事件），实现 FFT 频谱分析与真实波形/柱状渲染。模拟数据作为无订阅时的回退。</para>
/// <para><b>线程安全</b>：<see cref="_audioData"/> 由音频管线线程（OnAudioFrame）写入、
/// UI 线程（Render）读取，使用 <see cref="_audioDataLock"/> 保护。采用双缓冲语义——
/// 写入方总是构造新数组后整体替换引用，读取方在锁内捕获引用，锁外读取旧数组快照，无竞态。</para>
/// <para><b>AOT 兼容</b>：sealed 类，无反射；FFT 仅用 Span/ArrayPool；PCM->float 用 MemoryMarshal。</para>
/// </remarks>
public sealed partial class AudioVisualizer : Control
{
    private float[] _audioData = [];
    private readonly object _audioDataLock = new();
    private readonly Random _random = new();

    #region StyledProperties

    /// <summary>绑定播放器。</summary>
    public static readonly StyledProperty<IMediaPlayer?> PlayerProperty =
        AvaloniaProperty.Register<AudioVisualizer, IMediaPlayer?>(nameof(Player));

    /// <summary>可视化类型。</summary>
    public static readonly StyledProperty<VisualizerType> VisualizerTypeProperty =
        AvaloniaProperty.Register<AudioVisualizer, VisualizerType>(nameof(VisualizerType), defaultValue: VisualizerType.Bars);

    /// <summary>频谱柱数量。</summary>
    public static readonly StyledProperty<int> BarCountProperty =
        AvaloniaProperty.Register<AudioVisualizer, int>(nameof(BarCount), defaultValue: 32);

    /// <summary>更新频率（Hz）。</summary>
    public static readonly StyledProperty<int> UpdateRateProperty =
        AvaloniaProperty.Register<AudioVisualizer, int>(nameof(UpdateRate), defaultValue: 30);

    /// <summary>主颜色。</summary>
    public static readonly StyledProperty<Color> PrimaryColorProperty =
        AvaloniaProperty.Register<AudioVisualizer, Color>(nameof(PrimaryColor), defaultValue: Colors.White);

    /// <summary>次颜色。</summary>
    public static readonly StyledProperty<Color> SecondaryColorProperty =
        AvaloniaProperty.Register<AudioVisualizer, Color>(nameof(SecondaryColor), defaultValue: Colors.Blue);

    #endregion

    #region StyledProperty Accessors

    /// <summary>绑定播放器。</summary>
    public IMediaPlayer? Player
    {
        get => GetValue(PlayerProperty);
        set => SetValue(PlayerProperty, value);
    }

    /// <summary>可视化类型。</summary>
    public VisualizerType VisualizerType
    {
        get => GetValue(VisualizerTypeProperty);
        set => SetValue(VisualizerTypeProperty, value);
    }

    /// <summary>频谱柱数量。</summary>
    public int BarCount
    {
        get => GetValue(BarCountProperty);
        set => SetValue(BarCountProperty, value);
    }

    /// <summary>更新频率（Hz）。</summary>
    public int UpdateRate
    {
        get => GetValue(UpdateRateProperty);
        set => SetValue(UpdateRateProperty, value);
    }

    /// <summary>主颜色。</summary>
    public Color PrimaryColor
    {
        get => GetValue(PrimaryColorProperty);
        set => SetValue(PrimaryColorProperty, value);
    }

    /// <summary>次颜色。</summary>
    public Color SecondaryColor
    {
        get => GetValue(SecondaryColorProperty);
        set => SetValue(SecondaryColorProperty, value);
    }

    #endregion

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        // 绑定播放器变化时订阅/取消订阅音频数据事件
        if (change.Property == PlayerProperty)
        {
            if (change.OldValue is IMediaPlayer oldPlayer)
                UnsubscribeAudio(oldPlayer);
            if (change.NewValue is IMediaPlayer newPlayer)
                SubscribeAudio(newPlayer);
        }
    }

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // UI-2：控件挂回视觉树时若已绑定播放器，重新订阅音频事件（Detach 时会退订）
        if (Player is IMediaPlayer player)
            SubscribeAudio(player);
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        // UI-2：控件脱离视觉树时退订音频事件，避免播放器通过事件处理器持有本控件导致强引用泄露
        if (Player is IMediaPlayer player)
            UnsubscribeAudio(player);
    }

    /// <summary>
    /// 订阅音频数据事件（先退订再订阅，幂等，防止重复订阅导致一帧触发多次）。
    /// </summary>
    private void SubscribeAudio(IMediaPlayer player)
    {
        player.AudioDataAvailable -= OnAudioFrame;
        player.AudioDataAvailable += OnAudioFrame;
    }

    /// <summary>
    /// 退订音频数据事件。
    /// </summary>
    private void UnsubscribeAudio(IMediaPlayer player)
    {
        player.AudioDataAvailable -= OnAudioFrame;
    }

    /// <summary>
    /// 接收音频帧数据。由 <see cref="IMediaPlayer.AudioDataAvailable"/> 在音频管线线程同步触发。
    /// <b>只读借用</b>传入的 <see cref="AudioFrame"/>：立即拷贝 PCM 字节并转换为单声道 float，
    /// 绝不持有帧引用或 Dispose（帧由管线池管理）。同步方法，无 I/O，无伪异步。
    /// </summary>
    private void OnAudioFrame(AudioFrame frame)
    {
        // 单声道下混后的浮点样本（长度 = 帧样本数）
        var samples = new float[Math.Max(1, frame.FrameCount)];
        DecodePcmToFloatMono(frame.Data.Span, frame.SampleFormat, frame.Channels, samples);

        // 双缓冲：构造新数组后整体替换引用（读取方在锁内捕获引用，锁外读取旧快照，无竞态）
        lock (_audioDataLock)
        {
            _audioData = samples;
        }

        // 本方法由音频管线线程（非 UI 线程）同步触发，InvalidateVisual 必须切回 UI 线程，
        // 否则抛出 InvalidOperationException（与 VideoView.OnSubtitleReceived / PresentFrame 既有模式一致）。
        Dispatcher.UIThread.Post(() => InvalidateVisual());
    }

    /// <summary>
    /// 接收音频数据（兼容 / 测试入口）。同步方法——纯内存 Span 拷贝。
    /// </summary>
    /// <param name="data">音频采样数据。</param>
    public void OnData(Span<float> data)
    {
        float[] copy = data.Length == 0 ? [] : data.ToArray();
        lock (_audioDataLock)
        {
            _audioData = copy;
        }
        // 可能由非 UI 线程调用（如后台数据推送），统一切回 UI 线程刷新（与 OnAudioFrame 一致）。
        Dispatcher.UIThread.Post(() => InvalidateVisual());
    }

    /// <inheritdoc/>
    public override void Render(DrawingContext drawingContext)
    {
        base.Render(drawingContext);

        var type = VisualizerType;
        if (type == VisualizerType.Bars)
            RenderBars(drawingContext);
        else if (type == VisualizerType.Waveform)
            RenderWaveform(drawingContext);
        else
            RenderSpectrum(drawingContext);
    }
}
