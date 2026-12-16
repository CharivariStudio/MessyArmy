using Godot;

namespace MessyArmy;

/// <summary>
/// An entity's node that follows the sim itself, the shape decision 518 set aside: its own <c>_Process</c> reads its
/// position through the sim's interface and sets it, every frame, moved or not.
/// </summary>
internal sealed partial class SelfFollowingNode : Node2D
{
    private readonly IBenchSim? _sim;
    private readonly BenchId _id;

    /// <summary>Godot's constructor, for a scene: a node that follows nothing.</summary>
    public SelfFollowingNode() { }

    /// <summary>A node showing <paramref name="id"/>, read from <paramref name="sim"/>.</summary>
    public SelfFollowingNode(IBenchSim sim, BenchId id)
    {
        _sim = sim;
        _id = id;
    }

    /// <summary>Sets its position from the sim's.</summary>
    public override void _Process(double delta)
    {
        if (_sim is not null)
            Position = _sim.PositionOf(_id);
    }

    /// <summary>The same dot as <see cref="FollowedNode"/>'s.</summary>
    public override void _Draw() => DrawCircle(Vector2.Zero, 2, Colors.Orange);
}
