namespace Loum.Presentation;

/// <summary>
/// Marks a member a node receives from the game's services: a property or a field given the service of its type, or a
/// method called with the services its parameters ask for. Put it on a Godot node's member to get a sound player, the
/// looks or the scenes without looking for them: it's filled as Godot creates the node, before <c>_Ready</c>. A class
/// the game's composition builds gets its members filled too. A service only some scenes have is
/// <see cref="InjectFromSceneAttribute"/>'s instead.
/// </summary>
/// <remarks>
/// Decision 477. The services are bound in the presenter's composition, the game's Pure.DI setup (Messy's
/// <c>MessyArmy/Scripts/Main/Composition.cs</c>). A Godot node with an injected member gets a constructor that fills
/// it, written by Loum.Godot.Generators, which Godot calls as it creates the node. The member is an instance member,
/// <c>internal</c> or <c>public</c>: a field not read-only, a property with an <c>internal</c> or <c>public</c>
/// <c>set</c>, or a method (LOUM1409); never <c>[Export]</c> too, since Godot sets exports after the constructor
/// (LOUM1402); and never in a <c>[Tool]</c> node, which the editor would construct (LOUM1403).
/// </remarks>
/// <param name="tag">
/// The tag of the binding to take, for a type the composition binds more than once (<c>[Inject("ui")]</c>); none for
/// its untagged binding.
/// </param>
/// <param name="ordinal">When it's filled among the node's other injected members, the lowest first.</param>
/// <example>
/// A node given the game's console:
/// <code source="Docs/Presenter/Snippets/Kit/Injection.cs" region="Inject" lang="csharp"/>
/// </example>
[AttributeUsage(
    AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Method | AttributeTargets.Parameter,
    Inherited = true
)]
public sealed class InjectAttribute(object? tag = null, int ordinal = 0) : Attribute
{
    /// <summary>The tag of the binding to take, null for the type's untagged binding.</summary>
    public object? Tag { get; } = tag;

    /// <summary>When it's filled among the node's other injected members, the lowest first.</summary>
    public int Ordinal { get; } = ordinal;
}

/// <summary>
/// Names the game's composition, the partial class whose Pure.DI setup binds the services the nodes'
/// <see cref="InjectAttribute"/> members receive: <c>[assembly: LoumComposition(typeof(Composition))]</c>, once in
/// the game's assembly. The constructors written for injected nodes take the services from its one instance,
/// <c>Shared</c>, which the generator adds to the class.
/// </summary>
/// <remarks>Decision 477.</remarks>
/// <param name="composition">The composition: a partial class of the same assembly.</param>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class LoumCompositionAttribute(Type composition) : Attribute
{
    /// <summary>The composition the attribute names.</summary>
    public Type Composition { get; } = composition;
}

/// <summary>
/// Offers a node to its scene as a service, while it's in the tree: the nodes below its scene's root find it through
/// a property marked <see cref="InjectFromSceneAttribute"/>. Use it for a service only some scenes have, a time
/// manager the game's scene has and the menu's hasn't, say. The node implements the service, checked at build. Put
/// several for several services; a subclass keeps its base's.
/// </summary>
/// <remarks>
/// Decision 486. Loum.Godot.Generators writes the hooks in the node's constructor: on its own <c>TreeEntered</c> and
/// <c>TreeExiting</c>, so its <c>_EnterTree</c> stays free. LOUM1410 when the node doesn't implement the service.
/// </remarks>
/// <param name="service">The interface or class it's provided as.</param>
/// <example>
/// A service of the game's scene, provided by a node of it and found by another:
/// <code source="Docs/Presenter/Snippets/Kit/Injection.cs" region="SceneServices" lang="csharp"/>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class ProvideToSceneAttribute(Type service) : Attribute
{
    /// <summary>The interface or class it's provided as.</summary>
    public Type Service { get; } = service;
}

/// <summary>
/// Marks a node's partial get-only property to be filled from its scene: the node that provides the property's type
/// to the scene (<see cref="ProvideToSceneAttribute"/>), anywhere in it, found on the nearest scene root above the
/// node it's offered to. It's looked up once the node is in the tree, so read it from <c>_Ready</c> on, and kept once
/// found. A nullable one gives null in a scene without one; a non-nullable one throws
/// there. Unlike <see cref="InjectAttribute"/>, nothing is filled in the constructor, and the build can't see whether a
/// scene has one.
/// </summary>
/// <remarks>
/// Decision 486. The property is <c>partial</c> and get-only, its type an interface or a plain class, never a Godot
/// class (LOUM1411). Its getter walks up the tree on each read until it finds one: in a scene that may have none, read
/// it once in <c>_Ready</c> into a field.
/// </remarks>
/// <example>
/// A service of the game's scene, provided by a node of it and found by another:
/// <code source="Docs/Presenter/Snippets/Kit/Injection.cs" region="SceneServices" lang="csharp"/>
/// </example>
[AttributeUsage(AttributeTargets.Property)]
public sealed class InjectFromSceneAttribute : Attribute
{
    /// <summary>Marks the property: <c>[InjectFromScene]</c>, with no argument.</summary>
    public InjectFromSceneAttribute() { }
}
