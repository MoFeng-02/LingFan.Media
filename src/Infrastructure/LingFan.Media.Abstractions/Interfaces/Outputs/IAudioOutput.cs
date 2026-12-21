using System.Threading;
using System.Threading.Tasks;

namespace LingFan.Media.Abstractions;

/// <summary>
/// 音频输出接口。
/// </summary>
/// <remarks>
/// <para>线程模型：Submit 在音频线程调用。</para>
/// <para>所有权语义：Submit 不接管帧所有权，不 Dispose 帧；调用方负责 Submit 后归还池或释放。</para>
/// <para>实现仅同步拷贝 PCM 数据到输出缓冲；调用方（AudioPipeline）负责 Submit 后将帧 Return 到 FramePool 或 Dispose。</para>
/// <para>IFrameResource 非线程安全，需在单线程内使用。</para>
/// </remarks>
public interface IAudioOutput : IMediaComponent
{
    /// <summary>参数化配置：设置采样率和声道数。</summary>
    /// <param name="sampleRate">输出采样率（Hz），须为合法固定率。</param>
    /// <param name="channels">输出声道数。</param>
    void Initialize(int sampleRate, int channels);

    /// <summary>
    /// 提交音频帧。不接管帧所有权；仅同步拷贝 PCM 数据，
    /// 调用方负责 Submit 后释放帧（Return 到池或 Dispose）。
    /// 音频线程调用，缓冲满时阻塞（COM 背压，同步阻塞背压是正常机制，非伪异步）。
    /// </summary>
    /// <param name="frame">待提交的音频帧；所有权仍归调用方。</param>
    void Submit(AudioFrame frame);

    /// <summary>暂停播放。</summary>
    void Pause();

    /// <summary>恢复播放。</summary>
    void Resume();

    /// <summary>
    /// 开始流式输出，但在缓冲区预填足够真实 PCM 后再启动设备时钟（preroll 语义），
    /// 返回时音频已开始流动。默认实现直接恢复播放（无预填需求的后端，如无声/无设备输出）；
    /// WASAPI 重写为解决起播静默窗（引擎抓取的是真实数据而非静音）。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>音频已开始流动时结束的任务。</returns>
    ValueTask BeginStreamingAsync(CancellationToken ct)
    {
        Resume();
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// 清空输出缓冲并复位播放位置：Flush 后 <see cref="GetPlaybackPosition"/> 从零重新起算
    /// （设备游标经复位归零，或托管消费记账归零、下一帧提交重新锚定），
    /// 供定位（Seek）后主时钟与新位置对齐。已提交到设备的残留缓冲按各后端语义清空或自然放完。
    /// </summary>
    void Flush();

    /// <summary>获取已播放位置（用于时钟同步）。</summary>
    /// <returns>自本遍播放起已输出的音频时长。</returns>
    TimeSpan GetPlaybackPosition();

    /// <summary>
    /// 高频、线程安全的播放位置读取（可选优化）。默认实现回落到 <see cref="GetPlaybackPosition"/>。
    /// <para><b>用途</b>：视频主时钟需要以视频帧率（~30Hz）轮询播放位置。某些后端
    /// （WASAPI）的 <see cref="GetPlaybackPosition"/> 走跨线程封送，高频调用有成本；
    /// 这类后端应重写本方法，直接读取设备时钟（<c>IAudioClock::GetPosition</c> 可由任意线程调用，无需跨线程），
    /// 既平滑又零封送开销。</para>
    /// </summary>
    /// <returns>已播放位置；默认实现与 <see cref="GetPlaybackPosition"/> 相同。</returns>
    TimeSpan GetPlaybackPositionDirect() => GetPlaybackPosition();

    /// <summary>
    /// 重播（Ended->Playing）主时钟归零：音频尚未为本遍播放 Start 前，<see cref="GetPlaybackPositionDirect"/>
    /// 应返回 0，避免沿用上一遍播放的时钟锚点导致重播首帧被错判为过期而丢弃。
    /// 默认空实现（无主时钟后端无需处理）；WASAPI 重写为真正的去武装逻辑。
    /// </summary>
    void ResetPlaybackClock() { }

    /// <summary>当前输出延迟。</summary>
    TimeSpan Latency { get; }

    /// <summary>
    /// 当前真实在途延迟：已提交但尚未被设备消费的音频时长（含设备自身处理延迟，若可测）。
    /// 与 <see cref="Latency"/>（容量/固定估算，装配期一次性读取）不同，本属性随播放实时变化——
    /// 起播缓冲未满与收尾缓冲排空阶段显著小于容量值，主时钟按它校准可消除收尾段视频提前/音频拖尾。
    /// 默认实现返回 <see cref="Latency"/>（无法测量在途量的后端保持固定估算口径）。
    /// </summary>
    TimeSpan CurrentLatency => Latency;

    /// <summary>输出音量 (0.0~1.0)。</summary>
    float Volume { get; set; }
}
