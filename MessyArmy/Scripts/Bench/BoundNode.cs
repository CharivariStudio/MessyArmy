using Godot;

namespace MessyArmy;

/// <summary>
/// A node placed by hand in <c>Bound.tscn</c>, announcing itself as it enters the tree, as decision 518's spawner
/// learns of a hand-placed <c>SimNode2D</c> (its S11) to build its look's visuals under it (its S13): whoever listens
/// adds children then. It logs what it holds when it's ready.
/// </summary>
internal sealed partial class BoundNode : Node2D
{
    /// <summary>Raised from its <c>_EnterTree</c>, before its children enter.</summary>
    public static event Action<BoundNode>? Entering;

    /// <summary>Its children's names when it was ready, and whether each was in the tree then.</summary>
    public string ChildrenWhenReady { get; private set; } = "";

    /// <summary>Announces itself.</summary>
    public override void _EnterTree() => Entering?.Invoke(this);

    /// <summary>Notes its children.</summary>
    public override void _Ready()
    {
        var children = new List<string>();
        foreach (var child in GetChildren())
            children.Add($"{child.Name} ({(child.IsInsideTree() ? "in the tree" : "not in the tree")})");
        ChildrenWhenReady = string.Join(", ", children);
    }
}
