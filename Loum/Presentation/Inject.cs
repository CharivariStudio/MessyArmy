namespace Loum.Presentation;

/// <summary>
/// A member a node receives from the presenter's composition (decision 477): a property or field it's given, or a
/// method called with what its parameters ask. A Godot node with one gets a constructor that fills it
/// (Loum.Godot.Generators), Godot creating the node; any other class built by the composition gets it filled too.
/// </summary>
/// <param name="tag">The binding's tag, for a type bound more than once; none for the untagged one.</param>
/// <param name="ordinal">When it's filled among the node's other members, the lowest first.</param>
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
    /// <summary>The binding's tag, null for the untagged one.</summary>
    public object? Tag { get; } = tag;

    /// <summary>When it's filled among the node's other members, the lowest first.</summary>
    public int Ordinal { get; } = ordinal;
}

/// <summary>
/// The presenter's composition (decision 477), the class a game's Pure.DI setup names: the constructors generated for
/// injected nodes reach its one instance, <c>Shared</c>, which the generator writes into it. One per assembly.
/// </summary>
/// <param name="composition">The composition: a partial class of the same assembly.</param>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class LoumCompositionAttribute(Type composition) : Attribute
{
    /// <summary>The composition.</summary>
    public Type Composition { get; } = composition;
}

/// <summary>
/// What a node provides to its scene (decision 486): itself, as <paramref name="service"/>, to the nodes below its
/// scene's root that mark a property <see cref="InjectFromSceneAttribute"/>, while it's in the tree. The node
/// implements the service, checked at build; Loum.Godot.Generators writes the hooks in its constructor. Several for
/// several services; a subclass keeps its base's.
/// </summary>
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
/// A node's partial get-only property filled from its scene (decision 486): the nearest node above it providing the
/// property's type (<see cref="ProvideToSceneAttribute"/>), looked up once the node is in the tree, from <c>_Ready</c>
/// on, and kept once found. A nullable one gives null in a scene without one; a non-nullable one throws there. Not
/// <see cref="InjectAttribute"/>: nothing is filled in the constructor, and the build can't see whether a scene has
/// one.
/// </summary>
/// <example>
/// A service of the game's scene, provided by a node of it and found by another:
/// <code source="Docs/Presenter/Snippets/Kit/Injection.cs" region="SceneServices" lang="csharp"/>
/// </example>
[AttributeUsage(AttributeTargets.Property)]
public sealed class InjectFromSceneAttribute : Attribute;
