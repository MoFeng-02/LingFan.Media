namespace LingFan.Media.Outputs.OHAudio;

/// <summary>
/// OHAudio 音频输出工厂（OpenHarmony / HarmonyOS 真实实现）。
/// </summary>
/// <remarks>
/// <para>DI 生命周期：Singleton 工厂。<see cref="OHAudioOutput"/> 是 Session 级对象，由工厂 Create() 每次新建。</para>
/// <para>Create() 为同步操作，手动 new，无 I/O；平台判定与原生库加载延迟到输出的 InitializeAsync/Initialize。</para>
/// </remarks>
public sealed class OHAudioOutputFactory : IAudioOutputFactory
{
    private readonly ILoggerFactory _loggerFactory;

    /// <summary>
    /// 初始化 <see cref="OHAudioOutputFactory"/> 的新实例。
    /// </summary>
    /// <param name="loggerFactory">日志器工厂（用于创建 <see cref="OHAudioOutput"/> 的日志器）。</param>
    public OHAudioOutputFactory(ILoggerFactory loggerFactory)
    {
        _loggerFactory = loggerFactory;
    }

    /// <inheritdoc/>
    public IAudioOutput Create() => new OHAudioOutput(_loggerFactory.CreateLogger<OHAudioOutput>());
}
