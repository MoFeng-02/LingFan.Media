using System.Diagnostics;

namespace LingFan.Media.Core;

// ClockJumpRecorder 的快照报告段（部分类，由 PacingDiagnostics.cs 按职责拆分，编译期等价）。
internal sealed partial class ClockJumpRecorder
{
    /// <summary>生成快照文本（不清零，累计统计）。</summary>
    internal string Snapshot()
    {
        lock (_lock)
        {
            if (_count == 0)
                // 注意：_count==0 仅在"批内 SyncTo 未被调用"时出现。音频时钟接管时这是预期行为
                // （OnAudioFrameSubmitted 直接返回），故此处如实区分，不再误报"音频未驱动时钟"。
                return _audioDriven
                    ? "SyncTo=0（音频时钟已驱动：批内SyncTo已旁路，无锯齿）"
                    : "SyncTo=0（时钟未活动：尚无音频提交）";

            double meanAbs = _sumAbs / _count;
            double rms = Math.Sqrt(_sumSq / _count);
            double backPct = 100.0 * _backward / _count;
            double rawMeanAbs = _rawSumAbs / _count;
            double rawBackPct = 100.0 * _rawBackward / _count;

            string verdict = _backward == 0
                ? "时钟单调"
                : backPct > 20.0
                    ? $"时钟频繁回退（{backPct:F1}%）⇒ 画面回退/停顿的直接来源"
                    : $"时钟偶发回退（{backPct:F1}%）";

            string mode = ClockTuning.SmoothSync
                ? $"软同步(f={ClockTuning.SmoothFactor:F2} 步长≤{ClockTuning.MaxStepMs:F1}ms 硬跳={_hardSnaps}次)"
                : "硬跳变(基线)";

            // 批内突发判定：SubmitBatch 的第一个 foreach 是纯内存操作（变换链+SyncTo+sink），
            // 真正的 _output.Submit 在其后才执行。若假设成立，同一批内的 SyncTo 会以 <1ms 间隔连发。
            string burstText;
            if (_gapCount == 0)
            {
                burstText = "SyncTo间隔=样本不足";
            }
            else
            {
                double burstPct = 100.0 * _gapBurst / _gapCount;
                double gapMean = _sumGap / _gapCount;
                string burstVerdict = burstPct > 50.0
                    ? "批内突发确认：时钟被整批预支"
                    : burstPct > 10.0
                        ? "部分突发"
                        : "提交节奏均匀（背压主导）";
                burstText = $"SyncTo间隔: 突发(<1ms)={_gapBurst}/{_gapCount}({burstPct:F1}%) " +
                            $"均值={gapMean:F1}ms 最大={_maxGapMs:F1}ms => {burstVerdict}";
            }

            return $"[{mode}] SyncTo={_count} | " +
                   $"施加: 回退={_backward}次({backPct:F1}%) 最大回退={_maxBackwardMs:F1}ms " +
                   $"前跳={_forward}次 最大前跳={_maxForwardMs:F1}ms |applied|均值={meanAbs:F1}ms RMS={rms:F1}ms | " +
                   $"主时钟原始偏差: 回退={rawBackPct:F1}% 最大回退={_rawMaxBackwardMs:F1}ms " +
                   $"最大前跳={_rawMaxForwardMs:F1}ms |drift|均值={rawMeanAbs:F1}ms | " +
                   $"{burstText} => {verdict}";
        }
    }
}
