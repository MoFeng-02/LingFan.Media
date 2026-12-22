using System.Diagnostics;

namespace LingFan.Media.Samples.Harness;

/// <summary>Thread-safe peak tracker for process working set and managed heap.</summary>
internal sealed class PeakTracker
{
    private readonly Process _process = Process.GetCurrentProcess();
    private readonly object _gate = new();
    private long _workingSet;
    private long _managedHeap;

    /// <summary>Peak process working set in bytes.</summary>
    public long WorkingSet
    {
        get { lock (_gate) return _workingSet; }
    }

    /// <summary>Peak managed heap in bytes.</summary>
    public long ManagedHeap
    {
        get { lock (_gate) return _managedHeap; }
    }

    /// <summary>Samples current memory usage and keeps the maxima.</summary>
    public void Update()
    {
        long workingSet = _process.WorkingSet64;
        long managedHeap = GC.GetTotalMemory(false);
        lock (_gate)
        {
            if (workingSet > _workingSet) _workingSet = workingSet;
            if (managedHeap > _managedHeap) _managedHeap = managedHeap;
        }
    }
}
