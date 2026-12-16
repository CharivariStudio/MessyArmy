using System.Diagnostics;

namespace MessyArmy;

/// <summary>
/// Times a run of frames from inside Godot's process phase: a <see cref="FrameProbe"/> processed first opens each
/// frame, one processed last closes it, so the phase between them holds every other node's <c>_Process</c>, Godot's
/// calls into C# included, which no timer inside one <c>_Process</c> could see. The host's step, run at the opening,
/// is before the phase's clock. The frame is from one opening to the next: the host's step, the phase, physics, drawing
/// (none, headless) and Godot's own work. Managed bytes are counted on the main thread inside the phase only, so the
/// bench's own awaits, which run outside it, aren't.
/// </summary>
internal sealed class FrameRecorder
{
    private readonly int _warmup;
    private readonly long[] _phases;
    private readonly long[] _frames;
    private readonly Action? _beforeFrame;
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _closed; // frames closed so far, warm-up ones included
    private long _opened; // when this frame opened, in Stopwatch ticks; 0 before the first
    private long _phaseOpened; // when its phase's clock started, after the host's step
    private long _bytesAtOpen;

    /// <summary>
    /// A recorder of <paramref name="frames"/> frames after <paramref name="warmup"/>; <paramref name="beforeFrame"/>
    /// runs at each opening before the phase's clock, as a host's step would, and stops once the frames are in, so what
    /// the nodes show afterwards is the last frame's.
    /// </summary>
    public FrameRecorder(int warmup, int frames, Action? beforeFrame = null)
    {
        _warmup = warmup;
        _phases = new long[frames];
        _frames = new long[frames];
        _beforeFrame = beforeFrame;
    }

    /// <summary>Completes once the frames are in.</summary>
    public Task Done => _done.Task;

    /// <summary>Managed bytes the main thread allocated inside the measured frames' phases.</summary>
    public long Bytes { get; private set; }

    /// <summary>The median phase, in Stopwatch ticks.</summary>
    public double PhaseMedian => CostTable.Median((long[])_phases.Clone());

    /// <summary>The median frame, in Stopwatch ticks.</summary>
    public double FrameMedian => CostTable.Median((long[])_frames.Clone());

    /// <summary>
    /// Opens a frame: called by the probe processed first. Ends the frame before it, then, once the last measured frame
    /// has ended, completes instead of opening another.
    /// </summary>
    public void Open()
    {
        if (_done.Task.IsCompleted)
            return;
        var now = Stopwatch.GetTimestamp();
        if (_opened != 0 && _closed > _warmup)
            _frames[_closed - _warmup - 1] = now - _opened;
        if (_closed == _warmup + _phases.Length)
        {
            _done.SetResult();
            return;
        }
        _opened = now;
        _beforeFrame?.Invoke();
        _bytesAtOpen = GC.GetAllocatedBytesForCurrentThread();
        _phaseOpened = Stopwatch.GetTimestamp();
    }

    /// <summary>Closes a frame's phase: called by the probe processed last.</summary>
    public void Close()
    {
        if (_done.Task.IsCompleted || _opened == 0)
            return;
        var now = Stopwatch.GetTimestamp();
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        if (_closed >= _warmup)
        {
            _phases[_closed - _warmup] = now - _phaseOpened;
            Bytes += bytes - _bytesAtOpen;
        }
        _closed++;
    }
}
