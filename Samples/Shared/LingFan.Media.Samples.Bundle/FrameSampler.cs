using LingFan.Media.Abstractions;

namespace LingFan.Media.Samples.Bundle;

/// <summary>
/// Chooses a bounded set of frames from a delivery-ordered stream: the first frame, evenly spaced
/// interior frames and the frame that covers the end of the media.
/// </summary>
public sealed class FrameSampler
{
    private readonly TimeSpan _duration;
    private readonly List<TimeSpan> _interiorTargets = new();
    private int _nextInterior;
    private int _frameIndex = -1;
    private bool _capturedFirst;
    private bool _capturedLast;
    private TimeSpan _lastPts;
    private TimeSpan _observedInterval;
    private bool _hasLastPts;
    private readonly bool _enabled;

    /// <summary>Creates a sampler for media of the given duration; targetCount includes first and last frames.</summary>
    public FrameSampler(TimeSpan duration, int targetCount = 12)
    {
        _duration = duration;
        _enabled = targetCount >= 2 && duration > TimeSpan.Zero;
        if (!_enabled) return;

        int interiorCount = targetCount - 2;
        for (int i = 1; i <= interiorCount; i++)
        {
            double fraction = (double)i / (targetCount - 1);
            _interiorTargets.Add(TimeSpan.FromTicks((long)(duration.Ticks * fraction)));
        }
    }

    /// <summary>Number of frames offered so far; valid after ShouldCapture returns.</summary>
    public int FrameIndex => _frameIndex;

    /// <summary>Returns true when the offered frame should be sampled; reason is first, even or last.</summary>
    public bool ShouldCapture(VideoFrame frame, out string reason)
    {
        reason = "";
        _frameIndex++;
        if (!_enabled) return false;

        if (_hasLastPts)
        {
            TimeSpan delta = frame.Timestamp - _lastPts;
            if (delta > TimeSpan.Zero && delta < TimeSpan.FromSeconds(1))
                _observedInterval = delta;
        }
        _lastPts = frame.Timestamp;
        _hasLastPts = true;

        if (!_capturedFirst)
        {
            _capturedFirst = true;
            reason = "first";
            return true;
        }

        // Backends may leave VideoFrame.Duration at zero. Fall back to the interval observed
        // between consecutive presentation timestamps so the closing frame is still sampled.
        TimeSpan estimatedDuration = frame.Duration > TimeSpan.Zero ? frame.Duration : _observedInterval;
        if (!_capturedLast && estimatedDuration > TimeSpan.Zero
            && frame.Timestamp + estimatedDuration >= _duration - TimeSpan.FromMilliseconds(1))
        {
            _capturedLast = true;
            reason = "last";
            return true;
        }

        if (_nextInterior < _interiorTargets.Count && frame.Timestamp >= _interiorTargets[_nextInterior])
        {
            reason = "even";
            _nextInterior++;
            return true;
        }
        return false;
    }
}
