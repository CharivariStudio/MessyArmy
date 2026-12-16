using Godot;

namespace MessyArmy;

/// <summary>
/// An entity's node whose <c>_Process</c> does nothing: what Godot's call into C# costs a node a frame, alone.
/// </summary>
internal sealed partial class EmptyProcessNode : Node2D
{
    /// <summary>Nothing: the call is what's measured.</summary>
    public override void _Process(double delta) { }

    /// <summary>The same dot as <see cref="FollowedNode"/>'s.</summary>
    public override void _Draw() => DrawCircle(Vector2.Zero, 2, Colors.Orange);
}
