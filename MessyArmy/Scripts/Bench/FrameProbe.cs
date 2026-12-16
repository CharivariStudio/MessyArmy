using Godot;

namespace MessyArmy;

/// <summary>
/// One end of a <see cref="FrameRecorder"/>'s phase: processed first of all nodes when it opens, last when it closes.
/// </summary>
internal sealed partial class FrameProbe : Node
{
    private readonly FrameRecorder? _recorder;
    private readonly bool _opens;

    /// <summary>Godot's constructor, for a scene: a probe that records nothing.</summary>
    public FrameProbe() { }

    /// <summary>A probe of <paramref name="recorder"/>, which opens its frames or closes them.</summary>
    public FrameProbe(FrameRecorder recorder, bool opens)
    {
        _recorder = recorder;
        _opens = opens;
        ProcessPriority = opens ? int.MinValue : int.MaxValue;
    }

    /// <summary>Opens or closes the frame's phase.</summary>
    public override void _Process(double delta)
    {
        if (_opens)
            _recorder?.Open();
        else
            _recorder?.Close();
    }
}
