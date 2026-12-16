using Godot;

namespace Loum.GodotKit;

/// <summary>
/// A look with a prefab: the scene the game instances in the world for its entry, a unit's or a building's. A look's
/// class whose own slots include <c>prefab</c>, a scene, implements it (<c>UnitLook</c>, <c>BuildingLook</c>), so code
/// placing an entity reads the scene to instance without knowing the look's class. A block's class never does: a
/// <c>prefab</c> in a block is another scene of the look.
/// </summary>
/// <remarks>
/// Decision 518 (#453): what the Godot layer's spawner, still to come, reads, so it names no game's look class. A look
/// class implements it when its section's <c>look_schema</c>, or its entry's own, has a slot named <c>prefab</c> of the
/// kind <c>prefab</c> outside any block; a slot of another name or kind, or a block's <c>prefab</c>, a look visual, is
/// no look's own prefab.
/// </remarks>
/// <example>
/// Making a unit's or a building's node from its look, naming neither look's class:
/// <code source="Docs/Presenter/Snippets/Kit/Looks.cs" region="Prefab" lang="csharp"/>
/// </example>
public interface IPrefabLook
{
    /// <summary>
    /// The scene to instance for the entry, which the artist sets in Godot's inspector or the data writes; null until
    /// one of them sets it.
    /// </summary>
    PackedScene? Prefab { get; }
}
