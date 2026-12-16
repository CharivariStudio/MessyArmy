using Godot;

namespace MessyArmy;

/// <summary>
/// Decision 518's <c>SimNode2D</c>, stood in for (its S11): the non-generic level, holding the id and the look taken
/// from the instancing scope at construction, the inspector's exports and the per-entity signal.
/// </summary>
internal partial class BenchNode2D : Node2D
{
    /// <summary>The entity this node shows set off or stopped.</summary>
    [Signal]
    public delegate void MovingChangedEventHandler(bool moving);

    /// <summary>Takes the instancing scope's id and look, as the first node constructed inside it.</summary>
    public BenchNode2D() => (Id, LookResource) = BenchSpawning.Take();

    /// <summary>The entity it shows, from its construction; 0 when none was given.</summary>
    public long Id { get; }

    /// <summary>Its look, untyped; the generic level casts it once.</summary>
    public Resource? LookResource { get; }

    /// <summary>Whether a system sets its position.</summary>
    [Export]
    public bool FollowsSim { get; set; } = true;

    /// <summary>For a node placed by hand: the entity it shows.</summary>
    [Export]
    public long PlacedId { get; set; }

    /// <summary>Raises <c>MovingChanged</c> on this node, as a system would.</summary>
    internal void RaiseMovingChanged(bool moving) => EmitSignal(SignalName.MovingChanged, [moving]);
}
