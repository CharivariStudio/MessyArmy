namespace Loum.Core;

/// <summary>What a matching load did with something a save and the build don't hold alike (s5a, decisions 376, 378 and 388).</summary>
public enum LoadChange
{
    /// <summary>The save holds it and the build doesn't: what it held is gone from the loaded sim.</summary>
    Dropped = 1,

    /// <summary>Both hold it, at another place: moved by its name.</summary>
    Remapped,

    /// <summary>The build holds it and the save doesn't: it starts as a new unit's would (decision 397).</summary>
    New,
}

/// <summary>What a <see cref="LoadNote"/> is about, which says what its <see cref="LoadNote.Key"/> names.</summary>
public enum LoadItem
{
    /// <summary>An assembly of the build, by name: another version, or one the save's build hadn't (decision 376).</summary>
    Build = 1,

    /// <summary>A system, by its type's full name: its random stream (decision 388).</summary>
    System,

    /// <summary>An event reader: the kind it reads, of the system <see cref="LoadNote.Of"/> names (decision 388).</summary>
    Reader,

    /// <summary>A saved component, every field of it, or a tag or a relationship, every pair of it: by its name in a save (decision 376).</summary>
    Component,

    /// <summary>A field, by its name, of the component or event kind <see cref="LoadNote.Of"/> names (decision 376).</summary>
    Field,

    /// <summary>A bit of a unit's or a template's words, by its saved name (decisions 378 and 391), whichever components hold it.</summary>
    Bit,

    /// <summary>
    /// An entity the build makes, by its saved name (decision 392): <c>prefab beasts.cub</c>, <c>key traits.calm.value</c>
    /// (a stat, with its columns), <c>gauge traits.calm.value</c>, a stack's <c>source</c>.
    /// </summary>
    Name,

    /// <summary>A zone, by its trait's key, of the gauge <see cref="LoadNote.Of"/> names by its stat (decision 398).</summary>
    Zone,

    /// <summary>An effect, by its identity (decision 391).</summary>
    Effect,

    /// <summary>A key a <c>Ref</c> points at, of the data struct <see cref="LoadNote.Of"/> names (decision 394).</summary>
    Key,

    /// <summary>An event kind, by its name in a save: every event of it (decision 398).</summary>
    EventKind,

    /// <summary>Events of the kind <see cref="LoadNote.Key"/> names, dropped for the zone, effect or key <see cref="LoadNote.Of"/> names, gone (decision 398).</summary>
    Event,

    /// <summary>
    /// What a template gives its units (decision 423): a component (<c>Loum::Ecs::StatValue of key traits.pride.value</c>),
    /// a tag or a relationship's pair, by name, of the template <see cref="LoadNote.Of"/> names: new to it, kept as the
    /// spawn gave it; or no longer given, taken off the units holding it.
    /// </summary>
    Given,
}

/// <summary>
/// One line of a matching load's report (s5a step 9): typed values and keys, never a sentence, so a presenter
/// translates it. Each line once, in the order the load met it.
/// </summary>
/// <param name="Change">What the load did.</param>
/// <param name="Item">What it's about.</param>
/// <param name="Key">Its name, as <see cref="Item"/> says.</param>
/// <param name="Of">What it belongs to, as <see cref="Item"/> says; null for nothing.</param>
/// <param name="Count">
/// How many of the save's rows, values or events it covers (decision 424): units that held a bit or a column dropped,
/// values a zone, key or entity gone was in, events dropped; 0 for what no row holds, a system or a field new say.
/// </param>
public readonly record struct LoadNote(LoadChange Change, LoadItem Item, string Key, string? Of = null, long Count = 0);
