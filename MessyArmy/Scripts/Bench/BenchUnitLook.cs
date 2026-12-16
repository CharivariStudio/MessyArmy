using Godot;

namespace MessyArmy;

/// <summary>A unit's look, stood in for: a resource the spawner hands the node at construction.</summary>
internal sealed partial class BenchUnitLook : Resource
{
    /// <summary>The unit type's name.</summary>
    public string Name { get; set; } = "";
}
