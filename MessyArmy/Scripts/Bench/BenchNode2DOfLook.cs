using Godot;

namespace MessyArmy;

/// <summary>
/// The generic level of decision 518's two (its S11): the look typed, cast once at construction; no signal, no export,
/// Godot's generators and the inspector being the non-generic level's. A file of its own: Godot's generators refuse two
/// classes of one name in one script file (GD0003), the generic one included.
/// </summary>
internal partial class BenchNode2D<TLook> : BenchNode2D
    where TLook : Resource
{
    /// <summary>Casts the look the non-generic level took.</summary>
    public BenchNode2D() => Look = LookResource as TLook;

    /// <summary>Its look, typed; null when none was given or it isn't a <typeparamref name="TLook"/>.</summary>
    public TLook? Look { get; }
}
