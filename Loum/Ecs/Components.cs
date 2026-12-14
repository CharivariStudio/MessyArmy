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
public sealed class StateAttribute : Attribute
{
    /// <summary>
    /// Its save version (decision 376), from 1, bumped by hand when a value's meaning changes, with its
    /// migration. None of that is in force before a first release (decision 390).
    /// </summary>
    public int Version { get; set; } = 1;

    /// <summary>
    /// How it's held: in the entity's table, always. <see cref="Storage.Bits"/> is a generator error (decision 511): a
    /// component with fields has values a bit can't hold; only a [Tag] may be bits.
    /// </summary>
    public Storage Storage { get; set; }
}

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
public sealed class SharedStateAttribute : Attribute
{
    /// <summary>Its save version (decision 376), as <see cref="StateAttribute.Version"/>.</summary>
    public int Version { get; set; } = 1;
}

/// <summary>Presence only, no fields: asleep, selected.</summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class TagAttribute : Attribute
{
    /// <summary>
    /// How it's held (decision 511): in the entity's table unless set, or <see cref="Storage.Bits"/>, a bit in Loum's
    /// own word set of tags, flipped in place by <c>SpawnSystem.Add</c> and <c>Remove</c> with no table changing, read by a
    /// query's masked walk, saved by name.
    /// </summary>
    public Storage Storage { get; set; }
}

/// <summary>
/// A value few entities hold, changed often, mostly as pairs: a trait's stacks. Kept apart from the
/// tables (decision 259), looked up on the entity, never queried. Saved.
/// </summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class SparseAttribute : Attribute
{
    /// <summary>Its save version (decision 376), as <see cref="StateAttribute.Version"/>.</summary>
    public int Version { get; set; } = 1;
}

/// <summary>
/// An event kind of Loum's own a sim streams (decision 162), whose kept events a save holds, so the
/// generator lists its fields as it does a component's (decision 392). A game's are <c>[HookEvent]</c>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class SavedEventAttribute : Attribute
{
    /// <summary>Its save version (decision 376), as <see cref="StateAttribute.Version"/>.</summary>
    public int Version { get; set; } = 1;
}

/// <summary>
/// A row of a table a game's system saves (decision 449): state that isn't entities, a map's grid of terrains or the
/// map objects placed on it, which the system declares at setup (<c>SystemSetup.Table</c>) and reads back from a save
/// before it's made (<c>SystemSetup.Loaded</c>). The generator lists its fields as it does a component's, so a table
/// gets what saved components have: matching by name, a <c>Ref</c> by its key, <c>save dump</c> and the checksum. Its
/// fields are numbers and <c>Ref</c>s, with no padding between them: no entity, position or bits. A row's <c>Ref</c> is
/// never none: a load of the same build and data refuses one, none being what a key gone from the data becomes on a
/// dev load, for the system to say what it is.
/// </summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class SavedTableAttribute : Attribute
{
    /// <summary>Its save version (decision 376), as <see cref="StateAttribute.Version"/>.</summary>
    public int Version { get; set; } = 1;
}

/// <summary>
/// The door generated code uses to register an assembly's components (decision 43): each
/// assembly's <c>LoumComponents.Register(World)</c>, written by Loum.Generators from the marks
/// above, calls it once per component. Not for handwritten code: a component registered here
/// without its mark would escape the rules the generator checks.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ComponentRegistration
{
    /// <summary>Registers <typeparamref name="T"/>, a component a save doesn't hold, in <paramref name="world"/> as <paramref name="kind"/>.</summary>
    /// <exception cref="InvalidOperationException"><paramref name="kind"/> is one a save holds: with no field list, it would be lost (decision 387).</exception>
    public static void Register<T>(World world, ComponentKind kind)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(world);
        if (kind is ComponentKind.State or ComponentKind.SharedState or ComponentKind.Sparse)
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} is a {kind}: a save holds it, so it registers with its field list, as the generator writes it (decision 387)."
            );
        }
        world.Register<T>(kind);
    }

    /// <summary>
    /// Registers <typeparamref name="T"/>, a component a save holds, with its save's field list
    /// (decision 387): <paramref name="name"/> and <paramref name="version"/> as the save calls it,
    /// <paramref name="size"/> and <paramref name="fields"/> as the generator laid it out.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="kind"/> is one a save doesn't hold, or <paramref name="size"/> isn't the struct's:
    /// the generator's layout isn't the runtime's.
    /// </exception>
    public static void Register<T>(
        World world,
        ComponentKind kind,
        string name,
        int version,
        int size,
        IReadOnlyList<SavedField> fields
    )
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(world);
        if (kind is not (ComponentKind.State or ComponentKind.SharedState or ComponentKind.Sparse))
            throw new InvalidOperationException($"{name} is a {kind}: a save holds no such component (decision 382).");
        var layout = new SavedLayout<T>(name, kind, version, size, fields);
        world.Register<T>(kind);
        world.AddSaved(layout);
    }

    /// <summary>
    /// Lists <typeparamref name="T"/>, an event kind a sim may stream, with its save's field list
    /// (decision 392), as <see cref="Register{T}(World, ComponentKind, string, int, int, IReadOnlyList{SavedField})"/> does a component.
    /// </summary>
    /// <exception cref="InvalidOperationException"><paramref name="size"/> isn't the struct's, or the kind is listed already.</exception>
    public static void RegisterEvent<T>(
        World world,
        string name,
        int version,
        int size,
        IReadOnlyList<SavedField> fields
    )
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(world);
        world.AddSavedEvent(typeof(T), new SavedLayout<T>(name, null, version, size, fields));
    }

    /// <summary>
    /// Lists <typeparamref name="T"/>, a row of a table a game's system saves (decision 449), with its save's field
    /// list, as <see cref="RegisterEvent{T}"/> does an event kind.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="size"/> isn't the struct's, a field is neither a number nor a <c>Ref</c>, the fields leave a gap,
    /// or the row is listed already.
    /// </exception>
    public static void RegisterTable<T>(
        World world,
        string name,
        int version,
        int size,
        IReadOnlyList<SavedField> fields
    )
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(fields);
        var covered = 0;
        foreach (var field in fields)
        {
            if (
                field.Kind
                is SavedKind.Entity
                    or SavedKind.Gauge
                    or SavedKind.Zone
                    or SavedKind.Effect
                    or SavedKind.Bits
            )
            {
                throw new InvalidOperationException(
                    $"{name}.{field.Name} is {field.Kind}: a table's row holds numbers and Refs only (decision 449)."
                );
            }
            if (field.Offset != covered)
            {
                throw new InvalidOperationException(
                    $"{name}.{field.Name} is at {field.Offset}, after {covered} bytes: a table's row has no padding, so the same rows write the same bytes."
                );
            }
            covered += field.Width;
        }
        if (covered != size)
            throw new InvalidOperationException($"{name}'s fields cover {covered} of its {size} bytes: no padding.");
        world.AddSavedTable(typeof(T), new SavedLayout<T>(name, null, version, size, fields));
    }

    /// <summary>
    /// Lists <typeparamref name="T"/>, a command kind a system of the game handles, with the field list its command log
    /// writes it by (decision 414, #304): its name the command catalogue's, <c>move_unit</c>, its fields by name, as a
    /// saved table's rows. A kind two assemblies' handlers name is listed once.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="size"/> isn't the struct's, a field is an entity, a gauge, a zone, an effect or bits, or another
    /// kind is listed by <paramref name="name"/>.
    /// </exception>
    public static void RegisterCommand<T>(World world, string name, int size, IReadOnlyList<SavedField> fields)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(fields);
        foreach (var field in fields)
        {
            if (
                field.Kind
                is SavedKind.Entity
                    or SavedKind.Gauge
                    or SavedKind.Zone
                    or SavedKind.Effect
                    or SavedKind.Bits
            )
            {
                throw new InvalidOperationException(
                    $"{name}.{field.Name} is {field.Kind}: a command holds numbers, enums, bools and Refs, a unit by its SimId (decision 414)."
                );
            }
        }
        world.AddSavedCommand(typeof(T), new SavedLayout<T>(name, null, 1, size, fields));
    }

    /// <summary>
    /// Registers <typeparamref name="T"/>, a [Tag] held as bits (<c>[Tag(Storage = Storage.Bits)]</c>, decision 511):
    /// its bit in Loum's own word set of tags, given when the world's components are sealed, saved by its name.
    /// </summary>
    public static void RegisterBits<T>(World world)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(world);
        world.RegisterBitsTag<T>();
    }

    /// <summary>
    /// Registers that holding <typeparamref name="T"/> grants the named trait whose component is
    /// <typeparamref name="TTrait"/> (<c>[Grants&lt;TTrait&gt;]</c>, decision 511): both registered before.
    /// </summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="TTrait"/> isn't a trait's component, or <typeparamref name="T"/> is neither a [Tag] nor a [State].</exception>
    public static void Grants<T, TTrait>(World world)
        where T : unmanaged
        where TTrait : unmanaged
    {
        ArgumentNullException.ThrowIfNull(world);
        world.RegisterGrant<T, TTrait>();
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

/// <summary>What a saved field holds (decision 387), so a dump reads it and a load matches it after an edit.</summary>
public enum SavedKind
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

    /// <summary>An <see cref="Entity"/>, which a save writes as a number: above 0 a <c>SimId</c>, below 0 a name in the header, 0 none (decision 392).</summary>
    Entity,

    /// <summary>A <c>Ref&lt;T&gt;</c>: an entry or key of the game's data (decision 394), its place plus one, 0 for none.</summary>
    Ref,

    /// <summary>A <c>GaugeRef</c>: a gauge among the data's (decision 398), its place plus one, 0 for none.</summary>
    Gauge,

    /// <summary>A <c>ZoneRef</c>: a zone in its gauge, its place plus one, 0 for none; its gauge is the struct's <see cref="Gauge"/> field, or else the pair's target (decision 398), which a capture refuses to be anything but a gauge.</summary>
    Zone,

    /// <summary>An <c>EffectRef</c>: an effect among the data's, its place plus one, 0 for none, a name in the header saying which line it is (decision 398).</summary>
    Effect,

    /// <summary>Bits by name (decision 391), a component of words': never a struct's.</summary>
    Bits,
}

/// <summary>
/// One field of a save's list (decision 387), a nested struct's flat, <c>Inner.Rate</c>: its name, what it
/// holds, where it is in the struct, how wide. <paramref name="Target"/> is what a
/// <see cref="SavedKind.Ref"/> points at, the data struct's full name, and <paramref name="Bits"/> a
/// <see cref="SavedKind.Bits"/> field's names, one per bit.
/// </summary>
/// <param name="Name">Its name; a property's backing field goes by the property's.</param>
/// <param name="Kind">What it holds.</param>
/// <param name="Offset">Its first byte in the struct.</param>
/// <param name="Width">Its bytes.</param>
/// <param name="Target">A <see cref="SavedKind.Ref"/>'s data struct, by full name.</param>
/// <param name="Bits">A <see cref="SavedKind.Bits"/> field's names, by bit, each with holes for its keys (decision 399).</param>
/// <param name="Text">A field a component of words repeats for each stat: <paramref name="Name"/> with a hole for the stat (decision 399), which a schema leaves out, it being the data's.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record SavedField(
    string Name,
    SavedKind Kind,
    int Offset,
    int Width,
    string? Target = null,
    IReadOnlyList<SavedText>? Bits = null,
    SavedText? Text = null
);

/// <summary>
/// A save's field list for one component or event kind (decision 387), independent of what Flecs'
/// reflection takes: a field named in the game's language is saved like any other.
/// </summary>
internal class SavedLayout
{
    /// <summary>A list, as the generator or a component of words gives it.</summary>
    /// <param name="name">Its name in a save, the type's with <c>::</c>: <c>Loum::Core::SimId</c>.</param>
    /// <param name="kind">Its mark; null for an event kind.</param>
    /// <param name="version">Its version (decision 376).</param>
    /// <param name="size">Its bytes a row.</param>
    /// <param name="fields">Its fields, by offset.</param>
    public SavedLayout(string name, ComponentKind? kind, int version, int size, IReadOnlyList<SavedField> fields)
    {
        Name = name;
        Kind = kind;
        Version = version;
        Size = size;
        Fields = fields;
    }

    /// <summary>Its name in a save.</summary>
    public string Name { get; }

    /// <summary>Its mark; null for an event kind.</summary>
    public ComponentKind? Kind { get; }

    /// <summary>Its version (decision 376).</summary>
    public int Version { get; }

    /// <summary>Its bytes a row.</summary>
    public int Size { get; }

    /// <summary>Its fields, by offset.</summary>
    public IReadOnlyList<SavedField> Fields { get; }

    /// <summary>True for a struct's list, the generator's; false for a component of words, whose list the data decides, and for a list a save's header gave.</summary>
    public virtual bool Typed => false;

    /// <summary>The component this lists, in <paramref name="world"/>.</summary>
    /// <exception cref="InvalidOperationException">The list is a save's, read from a file: it names no component of a world.</exception>
    internal virtual ulong IdIn(World world) =>
        throw new InvalidOperationException(
            $"{Name}'s list came from a save's header: it names no component of a world."
        );

    /// <summary>A type's name in a save, its full name with <c>::</c>, as the generator writes it.</summary>
    public static string NameOf(Type type) =>
        type.FullName!.Replace(".", "::", StringComparison.Ordinal).Replace("+", "::", StringComparison.Ordinal); // !: a concrete type's
}

/// <summary>The list of a typed component or event kind: what the generator wrote for <typeparamref name="T"/>, checked against the runtime's layout.</summary>
internal sealed class SavedLayout<T> : SavedLayout
    where T : unmanaged
{
    /// <summary>The generator's list for <typeparamref name="T"/>, checked against the struct's size when it registers.</summary>
    /// <exception cref="InvalidOperationException"><paramref name="size"/> isn't the struct's: the generator's layout isn't the runtime's.</exception>
    public SavedLayout(string name, ComponentKind? kind, int version, int size, IReadOnlyList<SavedField> fields)
        : base(name, kind, version, size, fields)
    {
        if (System.Runtime.CompilerServices.Unsafe.SizeOf<T>() != size)
        {
            throw new InvalidOperationException(
                $"{name} is {System.Runtime.CompilerServices.Unsafe.SizeOf<T>()} bytes, its save's field list says {size}: the generator laid it out otherwise than the runtime (decision 387). Rebuild, and if it persists, report the struct: LOUM1007 should refuse what it can't lay out."
            );
        }
    }

    /// <inheritdoc/>
    public override bool Typed => true;

    /// <inheritdoc/>
    internal override ulong IdIn(World world) => world.Id<T>();
}

/// <summary>The list of a component of words: its bits' names are the data's (decision 391).</summary>
internal sealed class SavedWordsLayout : SavedLayout
{
    private readonly WordsComponent _component;

    /// <param name="name">Its name in a save.</param>
    /// <param name="component">The component.</param>
    /// <param name="fields">Its fields, by offset.</param>
    public SavedWordsLayout(string name, WordsComponent component, IReadOnlyList<SavedField> fields)
        : base(name, component.Kind, version: 1, component.Bytes, fields) => _component = component;

    /// <inheritdoc/>
    internal override ulong IdIn(World world) => _component.Id;
}
