using System.ComponentModel;

namespace Loum.Ecs;

/// <summary>
/// What a component is, by who changes its value and where it lives (decision 42 in
/// Docs/Architecture.md). Every component carries one of the marks below.
/// </summary>
public enum ComponentKind
{
    /// <summary>Per unit, from the data, never changes: copied to each instance at spawn.</summary>
    Fixed,

    /// <summary>Per unit, changes during play: copied to each instance at spawn, saved.</summary>
    State,

    /// <summary>
    /// Per unit, a value a system computes from the rest (decision 382): written by systems as a
    /// <see cref="State"/> is and copied at spawn, but never saved; a load computes it again.
    /// </summary>
    Derived,

    /// <summary>One value per prefab, from the data, never changes: inherited by its units.</summary>
    SharedFixed,

    /// <summary>One value per prefab, changed during play with SetShared: inherited, saved.</summary>
    SharedState,

    /// <summary>No data, only presence.</summary>
    Tag,

    /// <summary>
    /// Per entity, held by few and changed often, mostly as pairs (a trait's stacks, decision 253):
    /// kept in Flecs' sparse storage (decision 259), so taking or losing it moves no row; looked up
    /// on the entity, never queried. Saved.
    /// </summary>
    Sparse,
}

/// <summary>A per-unit value from the data, read-only: a speed, a capacity.</summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class FixedAttribute : Attribute;

/// <summary>A per-unit value that systems change: a need, a timer. Saved.</summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class StateAttribute : Attribute;

/// <summary>
/// A per-unit value a system computes from the rest (decision 382): a stat's effective limits and
/// rate. Written by systems as a [State] is, not saved; a load computes it again, so a data fix
/// reaches old saves. The engine's only: on another assembly's struct it's a generator error
/// (LOUM1006), since only the engine's passes rebuild one (<c>Sim.Rebuild</c>) and a game's would
/// load as zero. That lifts when a game needs one.
/// </summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class DerivedAttribute : Attribute;

/// <summary>One value per prefab, from the data, read-only, inherited by its units: a need's limits.</summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class SharedFixedAttribute : Attribute;

/// <summary>
/// One value per prefab that play changes (a faction-wide upgrade), through SetShared only, inherited
/// by its units. Saved.
/// </summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class SharedStateAttribute : Attribute;

/// <summary>Presence only, no fields: asleep, selected.</summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class TagAttribute : Attribute;

/// <summary>
/// A value few entities hold, changed often, mostly as pairs: a trait's stacks. Kept apart from the
/// tables (decision 259), looked up on the entity, never queried. Saved.
/// </summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class SparseAttribute : Attribute;

/// <summary>
/// The door generated code uses to register an assembly's components (decision 43): each
/// assembly's <c>LoumComponents.Register(World)</c>, written by Loum.Generators from the marks
/// above, calls it once per component. Not for handwritten code: a component registered here
/// without its mark would escape the rules the generator checks.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ComponentRegistration
{
    /// <summary>Registers <typeparamref name="T"/> in <paramref name="world"/> as <paramref name="kind"/>.</summary>
    public static void Register<T>(World world, ComponentKind kind)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(world);
        world.Register<T>(kind);
    }

    /// <summary>
    /// Describes <typeparamref name="T"/>'s fields to <paramref name="world"/>'s reflection, so the
    /// Flecs Explorer shows its values field by field (decision 360): each assembly's
    /// <c>LoumComponents.Describe(World)</c> calls it once per component it can describe.
    /// </summary>
    public static void Describe<T>(World world, IReadOnlyList<ComponentField> fields)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(fields);
        world.Describe<T>(fields);
    }
}

/// <summary>What a component's field holds, for its reflection (decision 360).</summary>
public enum FieldKind
{
    /// <summary>A <c>bool</c>.</summary>
    Bool,

    /// <summary>An <c>sbyte</c>.</summary>
    I8,

    /// <summary>A <c>byte</c>.</summary>
    U8,

    /// <summary>A <c>short</c>.</summary>
    I16,

    /// <summary>A <c>ushort</c> or a <c>char</c>.</summary>
    U16,

    /// <summary>An <c>int</c>, or an enum over one.</summary>
    I32,

    /// <summary>A <c>uint</c>.</summary>
    U32,

    /// <summary>A <c>long</c>.</summary>
    I64,

    /// <summary>A <c>ulong</c>.</summary>
    U64,

    /// <summary>A <c>float</c>.</summary>
    F32,

    /// <summary>A <c>double</c>.</summary>
    F64,

    /// <summary>An <see cref="Entity"/>: the Explorer shows it by its name.</summary>
    Entity,

    /// <summary>A struct of its own fields.</summary>
    Struct,
}

/// <summary>
/// One field of a component, for its reflection (decision 360), as the components generator
/// writes it: its name, what it holds, how many (more than one for a fixed buffer), and for a
/// struct its type's name and fields.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record ComponentField(
    string Name,
    FieldKind Kind,
    int Count = 1,
    string? TypeName = null,
    IReadOnlyList<ComponentField>? Fields = null
);
