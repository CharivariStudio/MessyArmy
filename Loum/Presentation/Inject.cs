namespace Loum.Presentation;

/// <summary>
/// A member a node receives from the presenter's composition (decision 477): a property or field it's given, or a
/// method called with what its parameters ask. A Godot node with one gets a constructor that fills it
/// (Loum.Godot.Generators), Godot creating the node; any other class built by the composition gets it filled too.
/// </summary>
/// <param name="tag">The binding's tag, for a type bound more than once; none for the untagged one.</param>
/// <param name="ordinal">When it's filled among the node's other members, the lowest first.</param>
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
