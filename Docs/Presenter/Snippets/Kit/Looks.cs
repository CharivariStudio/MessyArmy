using Godot;
using Loum.GodotKit;
using Loum.Presentation;
using Messy.Content;
using MessyArmy;

namespace Messy.Snippets;

#region Of
/// <summary>A warehouse drawn from its look: the scene the artist set as its prefab.</summary>
internal sealed partial class WarehouseView : Node2D
{
    [Inject]
    internal ILooks Looks { get; set; } = null!; // !: filled by the composition, in the constructor

    public override void _Ready()
    {
        var look = Looks.Of(Buildings.Warehouse); // a BuildingLook: its name, description, icon, prefab...
        if (look.Prefab?.Instantiate() is { } prefab) // null until the artist sets it
            AddChild(prefab);
    }
}
#endregion

#region Prefab
/// <summary>An entity's node made from its look, a unit's or a building's alike.</summary>
internal static class Prefabs
{
    // UnitLook and BuildingLook are both IPrefabLook: one method makes either's node, null until its scene is set.
    public static Node? Instantiate(IPrefabLook look) => look.Prefab?.Instantiate();

    public static Node? Goblin(ILooks looks) => Instantiate(looks.Of(Units.Goblin));

    public static Node? Warehouse(ILooks looks) => Instantiate(looks.Of(Buildings.Warehouse));
}
#endregion

#region Preload
/// <summary>A loading screen's wait for the looks the next scene shows.</summary>
internal static class BuildingLooks
{
    // Every building's look, in the background: the generated service lists each section's. A later Of gives each at
    // once; one still loading when asked is finished then.
    public static Task Preload(ILooks looks, IProgress<float> screen) => looks.Preload(MessyLooks.Buildings, screen);
}
#endregion
