using System;
using System.Collections.Generic;

namespace LingFan.Media.Abstractions;

/// <summary>
/// 音频保音调时间拉伸引擎（倍速播放）。改变样本数量而不改变音调。
/// </summary>
/// <remarks>
/// <para><b>1->N 语义</b>：时间拉伸改变样本数，一个输入帧可产出 0..N 个输出帧（内部缓冲）。
/// 输出帧的 <see cref="AudioFrame.Timestamp"/> / <see cref="AudioFrame.Duration"/> 按<b>原始媒体时间</b>打标
/// （Duration = 输出样本数 / 采样率 * Rate），<see cref="AudioFrame.FrameCount"/> / <see cref="AudioFrame.Data"/>
/// 为拉伸后的实际样本。调用方按输出帧逐帧喂主时钟与输出，即可在原始媒体进度上按 Rate 推进。</para>
/// <para><b>所有权</b>：<see cref="Process"/> 接管输入帧所有权并 Dispose 它，返回新帧列表（调用方负责归还/释放）。</para>
/// <para><b>线程模型</b>：单线程（音频管线线程）调用，非线程安全。纯 CPU 同步处理，无 I/O、无 async。</para>
/// <para><b>能力自报</b>：<see cref="IsAvailable"/> 为 false 时引擎不可用，调用方应回退到已披露的倍速限制，不假绿。</para>
/// </remarks>
public interface IAudioTimeStretch : IDisposable
{
    /// <summary>引擎是否可用（能力自报）。不可用时调用方回退限制。</summary>
    bool IsAvailable { get; }

    /// <summary>目标倍速（1.0 = 透传）。由管线每轮从主时钟 Speed 同步。</summary>
    double Rate { get; set; }

    /// <summary>配置输入格式（采样率/声道/采样格式变化时重建内部状态）。</summary>
    void Configure(int sampleRate, int channels, SampleFormat format);

    /// <summary>
    /// 处理一帧：接管并 Dispose 输入帧，返回 0..N 个拉伸帧（原始媒体时间打标）。
    /// Rate=1.0 时透传（返回单帧，不改变样本）。
    /// </summary>
    IReadOnlyList<AudioFrame> Process(AudioFrame frame);

    /// <summary>流末冲刷：输出内部缓冲残留的拉伸尾巴（原始媒体时间打标）。</summary>
    IReadOnlyList<AudioFrame> Flush();

    /// <summary>重置跨位置内部状态（Seek/Flush 后调用），回到初始静默态，不重分配缓冲。</summary>
    void Reset();
}