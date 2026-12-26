using System;
using System.Collections.Generic;

namespace LingFan.Media.Abstractions;

/// <summary>
/// 音频保音调时间拉伸引擎（倍速播放）。改变样本数量而不改变音调。
/// </summary>
/// <remarks>
/// <para><b>1->N 语义</b>：一个输入帧可产出 0..N 个输出帧（内部缓冲）。输出帧的
/// <see cref="AudioFrame.Timestamp"/> / <see cref="AudioFrame.Duration"/> 按<b>原始媒体时间</b>打标
/// （Duration = 输出样本数 / 采样率 * Rate），<see cref="AudioFrame.FrameCount"/> / <see cref="AudioFrame.Data"/>
/// 是拉伸后的实际样本。调用方按输出帧逐帧喂主时钟与输出，即在原始媒体进度上按 Rate 推进。</para>
/// <para><b>所有权</b>：<see cref="Process"/> 接管并 Dispose 输入帧，返回新帧列表，由调用方归还或释放。</para>
/// <para><b>线程</b>：仅音频管线线程调用，非线程安全；纯 CPU 同步处理，无 I/O、无 async。</para>
/// <para><b>能力自报</b>：<see cref="IsAvailable"/> 为 false 时引擎不可用，调用方须回退到已披露的倍速限制，不得假定倍速可用。</para>
/// </remarks>
public interface IAudioTimeStretch : IDisposable
{
    /// <summary>引擎是否可用（能力自报）。不可用时调用方回退限制。</summary>
    bool IsAvailable { get; }

    /// <summary>目标倍速（1.0 = 透传）。由管线每轮从主时钟 Speed 同步。</summary>
    double Rate { get; set; }

    /// <summary>配置输入格式；采样率/声道/采样格式变化时重建内部状态。</summary>
    void Configure(int sampleRate, int channels, SampleFormat format);

    /// <summary>
    /// 处理一帧：接管并 Dispose 输入帧，返回 0..N 个拉伸帧（按原始媒体时间打标）。
    /// Rate=1.0 时透传，返回单帧且不改变样本。
    /// </summary>
    IReadOnlyList<AudioFrame> Process(AudioFrame frame);

    /// <summary>流末冲刷：输出内部缓冲残留的拉伸尾巴（按原始媒体时间打标）。</summary>
    IReadOnlyList<AudioFrame> Flush();

    /// <summary>重置跨位置内部状态（Seek/Flush 后调用）：丢弃内部缓冲并回到初始静默态。</summary>
    void Reset();

    /// <summary>让后续输出从指定输入时间戳继续；已缓冲内容须先通过 Flush 交付。</summary>
    /// <param name="nextInputTimestamp">后续首个输入帧的媒体时间戳。</param>
    void Reanchor(TimeSpan nextInputTimestamp) => Reset();

    /// <summary>交付旧速率尾帧并切换到新速率，保持连续媒体时间轴。</summary>
    /// <param name="rate">新的目标倍速。</param>
    /// <returns>旧速率尚未交付的尾帧，所有权归调用方。</returns>
    IReadOnlyList<AudioFrame> ChangeRate(double rate)
    {
        var tail = Flush();
        Rate = rate;
        return tail;
    }
}