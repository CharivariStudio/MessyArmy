namespace Loum.Ecs;

/// <summary>
/// How a presence is held (decisions 510 and 511): a component in its entity's table, or a bit in a word set. One rule
/// for components and named traits alike: a table unless something flipping many units at once can change it (a zone, a
/// <c>while</c>, a data effect, which the bake says for a named trait), or an override after measuring.
/// </summary>
public enum Storage
{
    /// <summary>
    /// In the entity's table: a Flecs tag a query matches, the entity changing table when it comes or goes, its rows
    /// read a chunk at a time.
    /// </summary>
    Table,

    /// <summary>
    /// A bit in a word set: flipped in place, no table changing, and read by a query's masked walk, a row's bit at a
    /// time. A named trait's is its bit in the trait words; a code tag's (<c>[Tag(Storage = Storage.Bits)]</c>) its
    /// bit in Loum's own word set of tags, saved by name.
    /// </summary>
    Bits,
}

/// <summary>
/// Holding the marked component grants the named trait <typeparamref name="T"/> (decisions 510 and 511): its modifiers
/// and <c>when: { has: … }</c> come with it, and go when the entity holds no component granting it and no other source
/// (its template, a <c>while</c>, an effect) gives it. On a [Tag] or a [State]; <typeparamref name="T"/> is a trait
/// component the bake writes (<c>[TraitComponent]</c>), one with no stats: a granted trait's columns would come and go in
/// play.
/// </summary>
/// <typeparam name="T">The trait's component, <c>Building</c>.</typeparam>
[AttributeUsage(AttributeTargets.Struct, Inherited = false, AllowMultiple = true)]
public sealed class GrantsAttribute<T> : Attribute
    where T : unmanaged;

/// <summary>
/// Stores the named trait <typeparamref name="T"/> as bits where the data would make it a table (decision 511): an
/// override after measuring, for a trait code grants to many units at once. Only to bits: a trait a zone, a
/// <c>while</c> or an effect changes can't be a table, nothing keeping its tag in step, and <c>check</c> refuses such an
/// override at its place.
/// </summary>
/// <typeparam name="T">The trait's component, <c>Builder</c>.</typeparam>
/// <param name="storage">How it's stored: <see cref="Storage.Bits"/>.</param>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class TraitStorageAttribute<T>(Storage storage) : Attribute
    where T : unmanaged
{
    /// <summary>How the trait is stored.</summary>
    public Storage Storage { get; } = storage;
}
