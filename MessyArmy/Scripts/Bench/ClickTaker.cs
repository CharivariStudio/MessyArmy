using Godot;

namespace MessyArmy;

/// <summary>The order clicks reach nodes in, shared by every node of one measure.</summary>
internal sealed class ClickLog
{
    /// <summary>How many nodes a click reached so far.</summary>
    public int Count { get; set; }
}

/// <summary>An entity's node taking clicks itself, as decision 518's unit script does in <c>_UnhandledInput</c>.</summary>
internal sealed partial class ClickTaker : Node2D
{
    private readonly ClickLog _log;

    /// <summary>Godot's constructor, for a scene: a node logging to a log of its own.</summary>
    public ClickTaker()
        : this(new ClickLog()) { }

    /// <summary>A node logging to <paramref name="log"/>.</summary>
    public ClickTaker(ClickLog log) => _log = log;

    /// <summary>Where the last click reached it among the measure's nodes, from 1.</summary>
    public int Place { get; private set; }

    /// <summary>Notes where the click reached it.</summary>
    public override void _UnhandledInput(InputEvent @event) => Place = ++_log.Count;
}
