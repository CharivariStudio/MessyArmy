using Godot;

namespace MessyArmy;

/// <summary>
/// An entity's node with no <c>_Process</c>: a system sets its position, as decision 518's unit scripts are. It draws
/// a dot once, so a windowed run draws every node.
/// </summary>
internal sealed partial class FollowedNode : Node2D
{
    /// <summary>A dot, drawn once and kept by the canvas as the node moves.</summary>
    public override void _Draw() => DrawCircle(Vector2.Zero, 2, Colors.Orange);
}
