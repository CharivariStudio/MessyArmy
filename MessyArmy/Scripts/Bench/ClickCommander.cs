using Godot;

namespace MessyArmy;

/// <summary>
/// Decision 518's <c>Commander</c>: one node taking the clicks for a selection, placed after the entities' nodes, and
/// marking a click handled when it's told to, so they never see it.
/// </summary>
internal sealed partial class ClickCommander : Node
{
    private readonly ClickLog _log;
    private readonly bool _handles;

    /// <summary>Godot's constructor, for a scene: a commander that lets clicks through.</summary>
    public ClickCommander()
        : this(new ClickLog(), handles: false) { }

    /// <summary>A commander logging to <paramref name="log"/>, handling clicks when <paramref name="handles"/>.</summary>
    public ClickCommander(ClickLog log, bool handles)
    {
        _log = log;
        _handles = handles;
    }

    /// <summary>Where the last click reached it among the measure's nodes, from 1.</summary>
    public int Place { get; private set; }

    /// <summary>Counts the click, and handles it when told to.</summary>
    public override void _UnhandledInput(InputEvent @event)
    {
        Place = ++_log.Count;
        if (_handles)
            GetViewport().SetInputAsHandled();
    }
}
