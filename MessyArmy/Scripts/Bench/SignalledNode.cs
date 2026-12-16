using Godot;

namespace MessyArmy;

/// <summary>
/// An entity's node with decision 518's per-entity signal, <c>MovingChanged</c>, raised on it alone by a system, and a
/// handler for <see cref="SimSignals"/>' shared one, which filters by its id.
/// </summary>
internal sealed partial class SignalledNode : Node2D
{
    /// <summary>The entity this node shows set off or stopped.</summary>
    [Signal]
    public delegate void MovingChangedEventHandler(bool moving);

    /// <summary>The entity it shows.</summary>
    public long Id { get; set; }

    /// <summary>How many times a handler of its was called, for it or not.</summary>
    public long Calls { get; private set; }

    /// <summary>How many of those calls were for it.</summary>
    public long Hits { get; private set; }

    /// <summary>Connects its own handler to its own <c>MovingChanged</c>, as a unit's script would in <c>_Ready</c>.</summary>
    public void Listen() => MovingChanged += OnMovingChanged;

    /// <summary>Raises <c>MovingChanged</c> on this node, through the span overload, as the system would.</summary>
    public void RaiseMovingChanged(bool moving) => EmitSignal(SignalName.MovingChanged, [moving]);

    /// <summary><see cref="SimSignals"/>' handler: every node gets every emit and keeps its own.</summary>
    public void OnEntityChanged(long id)
    {
        Calls++;
        if (id != Id)
            return;
        Hits++;
    }

    private void OnMovingChanged(bool moving)
    {
        Calls++;
        Hits++;
    }
}
