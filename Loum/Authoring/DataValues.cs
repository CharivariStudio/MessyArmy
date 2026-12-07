namespace Loum.Authoring;

/// <summary>
/// An entry of a section, by its place among the section's entries (ids in ordinal order,
/// decision 70): <c>is: goblin</c>, <c>recruits: { goblin: 3 }</c> (decision 92). Can't be mixed
/// up with another section's; its key is <see cref="GameData.Key{T}(Id{T})"/>. A class (decision
/// 103): the loaded data makes one per entry, so the same entry is always the same object.
/// </summary>
/// <typeparam name="T">The section's entry type, <c>UnitEntry</c>.</typeparam>
public sealed class Id<T>
    where T : struct, ISectionData<T>
{
    internal Id(int index) => Index = index;

    /// <summary>The entry's place in its section, from 0.</summary>
    internal int Index { get; }

    /// <summary>The entry as a component or an event holds it (decision 394): read back with <see cref="GameData.IdOf{T}(Ref{T})"/>.</summary>
    public Ref<T> AsRef => new(Index);

    /// <summary>The same entry is the same object (decision 103): equal only to itself.</summary>
    public override bool Equals(object? obj) => ReferenceEquals(this, obj);

    /// <summary>The entry's place: the same on every run, unlike the runtime's identity hash (D5).</summary>
    public override int GetHashCode() => Index;
}

/// <summary>
/// A value pointing into a game's data, as a component or an event holds it (decision 394): an entry
/// of the section <typeparamref name="T"/>, or a key of the keyed trait <typeparamref name="T"/>. The
/// generator sees it, so a save names the entry by its key and a data edit can't make it point at
/// another; a plain <c>int</c> is always a number. <c>default</c> is none. Made from
/// <see cref="Id{T}.AsRef"/> or <see cref="TraitKey{T}.AsRef"/>, read back with
/// <see cref="GameData.IdOf{T}(Ref{T})"/> or <see cref="GameData.KeyOf{T}(Ref{T})"/>.
/// </summary>
/// <typeparam name="T">The section's entry type or the trait's data type: <c>UnitEntry</c>, <c>StatData</c>.</typeparam>
public readonly record struct Ref<T>
    where T : struct
{
    private readonly int _place; // from 1, so a zeroed field is none

    internal Ref(int index) => _place = index + 1;

    /// <summary>True for <c>default</c>: it points at nothing.</summary>
    public bool IsNone => _place == 0;

    /// <summary>The entry's or key's place, from 0; -1 for none.</summary>
    internal int Index => _place - 1;

    /// <summary>What it points at, for what's shown: <c>Ref&lt;PlaceEntry&gt;(2)</c>, its place; <c>(none)</c> for none.</summary>
    public override string ToString() => $"Ref<{typeof(T).Name}>({Positions.Text(_place)})";
}

/// <summary>
/// A gauge's place among the data's gauges (<c>data.Gauges</c>), as a value holds it (decision 398): typed,
/// so the generator sees it and a save knows it's a position, not a number. <c>default</c> is none, as a
/// <see cref="Ref{T}"/>'s is, so a field a load adds to a component (decision 397) points at no gauge.
/// Made from <see cref="GameData.GaugeRefOf"/>, or from a place.
/// </summary>
public readonly record struct GaugeRef
{
    private readonly int _place; // from 1, so a zeroed field is none

    /// <summary>The gauge at <paramref name="index"/> of <c>data.Gauges</c>; -1 for none.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is below -1.</exception>
    public GaugeRef(int index)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(index, -1);
        _place = index + 1;
    }

    /// <summary>True for <c>default</c>: no gauge.</summary>
    public bool IsNone => _place == 0;

    /// <summary>The gauge's place, from 0; -1 for none.</summary>
    public int Index => _place - 1;

    /// <summary>What it points at, for what's shown: <c>Gauge(2)</c>; <c>Gauge(none)</c> for none.</summary>
    public override string ToString() => $"Gauge({Positions.Text(_place)})";
}

/// <summary>
/// A zone's place in its gauge, as a value holds it (decision 398): typed as <see cref="GaugeRef"/> is, so a
/// save can name it, and a zone inserted in the data leaves a unit where it was. Its gauge is the struct's
/// own <see cref="GaugeRef"/>, or else the pair's target. <c>default</c> is none. Made from
/// <see cref="GameData.ZoneRefOf"/>, or from a place.
/// </summary>
public readonly record struct ZoneRef
{
    private readonly int _place; // from 1, so a zeroed field is none

    /// <summary>The zone at <paramref name="index"/> of its gauge, from 0 (the first) up; -1 for none.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is below -1.</exception>
    public ZoneRef(int index)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(index, -1);
        _place = index + 1;
    }

    /// <summary>True for <c>default</c>: in no zone.</summary>
    public bool IsNone => _place == 0;

    /// <summary>The zone's place, from 0 (the gauge's first) up; -1 for none.</summary>
    public int Index => _place - 1;

    /// <summary>What it points at, for what's shown: <c>Zone(2)</c>; <c>Zone(none)</c> for none.</summary>
    public override string ToString() => $"Zone({Positions.Text(_place)})";
}

/// <summary>
/// An effect's place among the data's, as a value holds it (decision 398): typed as <see cref="GaugeRef"/>
/// is, a save naming it by its line's identity (decision 391). <c>default</c> is none. A game takes one
/// from an event, or makes one from a place.
/// </summary>
public readonly record struct EffectRef
{
    private readonly int _place; // from 1, so a zeroed field is none

    /// <summary>The effect numbered <paramref name="index"/> among the data's; -1 for none.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is below -1.</exception>
    public EffectRef(int index)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(index, -1);
        _place = index + 1;
    }

    /// <summary>True for <c>default</c>: no effect.</summary>
    public bool IsNone => _place == 0;

    /// <summary>The effect's place, from 0; -1 for none.</summary>
    public int Index => _place - 1;

    /// <summary>What it points at, for what's shown: <c>Effect(2)</c>; <c>Effect(none)</c> for none.</summary>
    public override string ToString() => $"Effect({Positions.Text(_place)})";
}

/// <summary>What a position shows, whichever kind it is.</summary>
internal static class Positions
{
    /// <summary>A place from 1, 0 for none, as people read it: its index from 0, or <c>none</c>.</summary>
    public static string Text(int place) =>
        place == 0 ? "none" : (place - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// An entry named in code by its key (decision 117): a generated handle, <c>Factions.Goblin</c>,
/// resolved against the data in use by <see cref="GameData.Id{T}(EntryKey{T})"/>, the baked content
/// or a YAML load alike, hot reload included. A class (decision 132): no zeroed handle with no key.
/// It holds nothing of a load, so every sim and thread can share it.
/// </summary>
/// <typeparam name="T">The section's entry type, <c>FactionEntry</c>.</typeparam>
public sealed class EntryKey<T>
    where T : struct, ISectionData<T>
{
    /// <summary>The handle of the entry keyed <paramref name="key"/>; the bake writes one per entry (decisions 129 and 130).</summary>
    /// <exception cref="ArgumentException">
    /// <paramref name="key"/> isn't snake_case, so no data could have it (decision 131).
    /// </exception>
    public EntryKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!DataKeys.IsSnakeCase(key))
            throw new ArgumentException(DataKeys.Refusal(key), nameof(key));
        Key = key;
    }

    /// <summary>The entry's key, as the data writes it: <c>goblin</c>.</summary>
    public string Key { get; }

    /// <summary>The handle as code names it: <c>Factions.Goblin</c>, <c>Gauges.Needs.Hunger</c>.</summary>
    internal string Handle => DataKeys.Handle(T.Shape.Key, Key);

    /// <summary>The entry as the data names it: <c>factions.goblin</c>.</summary>
    public override string ToString() => $"{T.Shape.Key}.{Key}";
}

/// <summary>
/// A stat as code names it (decisions 301 and 304): its trait's key and its own, <c>hunger</c> and
/// <c>value</c> for <c>hunger.value</c>. The bake writes one per stat, nested by trait,
/// <c>Stats.Hunger.Value</c>; <c>data.Stat(Stats.Hunger.Value)</c> is its key in that data, so
/// removing the stat from the data fails the build where code names it.
/// </summary>
public sealed class StatKey
{
    /// <summary>The handle of the stat <paramref name="stat"/> of the named trait <paramref name="trait"/>; the bake writes one per stat.</summary>
    /// <exception cref="ArgumentException">Either isn't snake_case, so no data could have it (decision 131).</exception>
    public StatKey(string trait, string stat)
    {
        ArgumentNullException.ThrowIfNull(trait);
        ArgumentNullException.ThrowIfNull(stat);
        if (!DataKeys.IsSnakeCase(trait))
            throw new ArgumentException(DataKeys.Refusal(trait), nameof(trait));
        if (!DataKeys.IsSnakeCase(stat))
            throw new ArgumentException(DataKeys.Refusal(stat), nameof(stat));
        Key = $"{trait}.{stat}";
    }

    /// <summary>The stat's key, as the data names it: <c>hunger.value</c>.</summary>
    public string Key { get; }

    /// <summary>The handle as code names it: <c>Stats.Hunger.Value</c>.</summary>
    internal string Handle => DataKeys.Handle(StatData.Trait.Key, Key);

    /// <summary>The stat as the data names it: <c>hunger.value</c>.</summary>
    public override string ToString() => Key;
}

/// <summary>
/// A map from entries of a section to a whole number, <c>recruits: { goblin: 3 }</c>, in the order
/// of the entries' ids, so its order never depends on how the data writes it. A class, as
/// <see cref="Id{T}"/> is (decision 103).
/// </summary>
public sealed class IdMap<TKey, TValue>
    where TKey : struct, ISectionData<TKey>
    where TValue : struct
{
    private readonly (Id<TKey> Id, TValue Value)[] _items;

    internal IdMap((Id<TKey> Id, TValue Value)[] items) => _items = items;

    /// <summary>How many entries the map holds.</summary>
    public int Count => _items.Length;

    /// <summary>The pairs, in the order of the entries' ids.</summary>
    public ReadOnlySpan<(Id<TKey> Id, TValue Value)> Items => _items;

    /// <summary>Iterates the pairs, in the order of the entries' ids.</summary>
    public ReadOnlySpan<(Id<TKey> Id, TValue Value)>.Enumerator GetEnumerator() => Items.GetEnumerator();
}

/// <summary>
/// A count of units per entry of a section, and <see cref="Any"/>, units of any entry on top of them (decision 502):
/// <c>families: { mage: 2, any: 3 }</c> is five units, two of them mages; <c>families: 3</c> is <c>{ any: 3 }</c>. Its
/// entries in the order of their ids, as an <see cref="IdMap{TKey, TValue}"/>'s are, so its order never depends on how
/// the data writes it. A class, as <see cref="Id{T}"/> is (decision 103).
/// </summary>
/// <typeparam name="T">The section whose entries it counts, <c>FamilyEntry</c>.</typeparam>
public sealed class IdQuota<T>
    where T : struct, ISectionData<T>
{
    private readonly (Id<T> Id, long Value)[] _items;
    private readonly long? _any; // null when not written, so a merge takes it from further up (decision 293)

    // The section's table, whose links within the section are set once the data is whole: what a unit's chain is walked
    // up by. Null where no table is known, the builder's quota of a section not given, which names no entry.
    private readonly SectionTable? _section;

    internal IdQuota((Id<T> Id, long Value)[] items, long? any, SectionTable? section)
    {
        _items = items;
        _any = any;
        _section = section;
    }

    /// <summary>How many entries it names, <c>any</c> aside.</summary>
    public int Count => _items.Length;

    /// <summary>The entries it names, each with its count of units, in the order of the entries' ids.</summary>
    public ReadOnlySpan<(Id<T> Id, long Value)> Items => _items;

    /// <summary>The units of any entry it asks for on top of the named entries' counts: its <c>any</c>, 0 when not written.</summary>
    public long Any => _any ?? 0;

    /// <summary>Its <c>any</c> as written, null when not: what a merge, the dump and the bake keep apart from 0.</summary>
    internal long? AnyWritten => _any;

    /// <summary>The section's table, whose links within the section a unit's chain is walked up by; null where none is known.</summary>
    internal SectionTable? Section => _section;

    /// <summary>Iterates the named entries with their counts, in the order of the entries' ids.</summary>
    public ReadOnlySpan<(Id<T> Id, long Value)>.Enumerator GetEnumerator() => Items.GetEnumerator();

    /// <summary>
    /// True when <paramref name="units"/> fill the quota (decision 502): each unit may fill any one named entry its
    /// <c>is</c> chain reaches within the section, its own or one it inherits from there (a veteran that <c>is: grunt</c>
    /// fills a grunt's place), each counted once; the quota is filled when they can be shared out so that every named
    /// entry has its count and the units left number at least <see cref="Any"/>. A count below 0 asks for none. Within
    /// a section whose entries name no entry of their own section (families), a unit fills its own entry's place
    /// alone. Allocates nothing, so a system may ask it every tick.
    /// </summary>
    /// <param name="units">
    /// For each unit, the first entry of <typeparamref name="T"/> its <c>is</c> chain reaches, as a component holds it
    /// (decision 394), the quota walking on up the section's own links: <c>default</c> for a unit whose chain reaches
    /// none, which counts toward <see cref="Any"/> only.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Its data isn't whole yet, the bake's builder not built: before that, its entries' links aren't known.
    /// </exception>
    public bool FilledBy(ReadOnlySpan<Ref<T>> units)
    {
        if (_section is { Linked: false })
        {
            throw new InvalidOperationException(
                $"A quota of `{T.Shape.Key}` is asked once its data is whole: build the data first (GameDataBuilder.Build)."
            );
        }
        // Each entry has one `is`, so the named entries a unit reaches lie on one line up the section and the units each
        // can take are nested or apart. So by Hall's theorem every entry gets its count when each one's units number at
        // least the counts of the entries reaching it, its own included (the units a set of entries can take being its
        // topmost entries', apart); and every such share takes the counts' sum, leaving the rest to `any`.
        var parents = _section is null ? default : _section.Parents;
        long named = 0;
        foreach (var (key, count) in _items)
        {
            long within = 0; // the counts of the named entries reaching this one: no more than the units, plus one
            foreach (var (other, otherCount) in _items)
            {
                if (Reaches(parents, other.Index, key.Index))
                    within += Math.Clamp(otherCount, 0, units.Length + 1L);
            }
            var reaching = 0;
            foreach (var unit in units)
            {
                if (Reaches(parents, unit.Index, key.Index))
                    reaching++;
            }
            if (reaching < within)
                return false;
            named += Math.Max(count, 0); // met: each top entry's counts within its units, apart, so no more than the units
        }
        return units.Length - named >= Any;
    }

    // True when the entry at `from` is the one at `to` or inherits from it within the section; none (-1) reaches none.
    // At most one step an entry: a chain looping, which `check` refuses, ends the walk all the same.
    private static bool Reaches(ReadOnlySpan<int> parents, int from, int to)
    {
        for (int at = from, steps = 0; at >= 0 && steps <= parents.Length; steps++)
        {
            if (at == to)
                return true;
            at = at < parents.Length ? parents[at] : -1;
        }
        return false;
    }
}

/// <summary>
/// A list of entries of a section, <c>traits: [riot, proud]</c> (decision 249), each once, in the
/// order of the entries' ids, so its order never depends on how the data writes it. A class, as
/// <see cref="Id{T}"/> is (decision 103).
/// </summary>
public sealed class IdList<T>
    where T : struct, ISectionData<T>
{
    private readonly Id<T>[] _items;

    internal IdList(Id<T>[] items) => _items = items;

    /// <summary>How many entries it lists, at least one.</summary>
    public int Count => _items.Length;

    /// <summary>The entries, in the order of their ids.</summary>
    public ReadOnlySpan<Id<T>> Items => _items;

    /// <summary>Iterates the entries, in the order of their ids.</summary>
    public ReadOnlySpan<Id<T>>.Enumerator GetEnumerator() => Items.GetEnumerator();
}

/// <summary>
/// A stat named in the data (decisions 276 and 304): a named trait's stat, by the trait's name and
/// its own, <c>hunger.value</c>. The reader resolves it once every key is known, reporting a name
/// that names no stat at its line; at bake it becomes the key's entity, so no name reaches the sim. A class, as
/// <see cref="Id{T}"/> is (decision 103).
/// </summary>
public sealed class Stat
{
    internal Stat(string key) => Key = key;

    /// <summary>The stat's name, its key among <see cref="StatData"/>'s: <c>hunger.value</c>.</summary>
    internal string Key { get; }

    /// <summary>The trait holding it, once resolved: <see cref="StatData"/>'s; null until then, or when the name names no stat.</summary>
    internal TraitShape? Shape { get; private set; }

    /// <summary>The key's place among the trait's keys, once resolved.</summary>
    internal int Index { get; private set; } = -1;

    /// <summary>Points the name at its key: the reader's, after every key is numbered, or the builder's.</summary>
    internal void Resolve(TraitShape shape, int index)
    {
        Shape = shape;
        Index = index;
    }

    /// <summary>The stat as the data writes it: <c>hunger.value</c>.</summary>
    public override string ToString() => Key;
}

/// <summary>
/// A stat and one of its parts, as a modifier names it (decision 322): <c>hunger.value.decay</c>,
/// the decay of <c>hunger.value</c>. A field naming a stat's value is a <see cref="Authoring.Stat"/>;
/// one that can name a part is a <see cref="StatPath"/>. A class, as <see cref="Authoring.Stat"/> is.
/// </summary>
public sealed class StatPath
{
    internal StatPath(Stat stat, StatPart part)
    {
        Stat = stat;
        Part = part;
    }

    /// <summary>The stat, resolved once every key is known.</summary>
    public Stat Stat { get; }

    /// <summary>What of the stat: its value, its decay, or a limit.</summary>
    public StatPart Part { get; }

    /// <summary>The path as the data writes it: <c>hunger.value</c>, <c>hunger.value.decay</c>.</summary>
    public override string ToString() =>
        Part == StatPart.Value ? Stat.ToString() : $"{Stat}.{Part.ToString().ToLowerInvariant()}";
}

/// <summary>
/// A field written as one key among several (decisions 323 and 324): which key, <typeparamref name="TKind"/>'s
/// member, and its value. A modifier's <c>flat: -20</c> is <c>(AmountKind.Flat, -2000)</c>; the
/// struct can't hold two keys or none, so the rule is the shape.
/// </summary>
/// <typeparam name="TKind">The enum whose members name the keys, each with its unit attribute.</typeparam>
/// <typeparam name="TValue">The value every key holds.</typeparam>
/// <param name="Kind">The key written.</param>
/// <param name="Value">Its value, in sim units.</param>
public readonly record struct Choice<TKind, TValue>(TKind Kind, TValue Value)
    where TKind : struct, Enum;

/// <summary>
/// Names the designer picks, each with a whole number, in the order the data writes them: a
/// stat's zones' bounds, <c>{ starving: 0, hungry: 20, fed: 50 }</c> once read (decision 180). A class, as <see cref="IdMap{TKey, TValue}"/> is.
/// </summary>
public sealed class NameMap
{
    private readonly (string Name, long Value)[] _items;

    internal NameMap((string Name, long Value)[] items) => _items = items;

    /// <summary>How many names the map holds.</summary>
    public int Count => _items.Length;

    /// <summary>The pairs, in the order the data writes them.</summary>
    public ReadOnlySpan<(string Name, long Value)> Items => _items;

    /// <summary>Iterates the pairs, in the order the data writes them.</summary>
    public ReadOnlySpan<(string Name, long Value)>.Enumerator GetEnumerator() => Items.GetEnumerator();
}

/// <summary>
/// One of the keys the designer picks under a keyed trait: a need, <c>hunger</c>. Keys are numbered
/// in ordinal order across all the data, so the same data gives the same keys. A class, as
/// <see cref="Id{T}"/> is (decision 106): the loaded data makes one per key, so a key from another
/// load is refused rather than read as another key.
/// </summary>
/// <typeparam name="T">The trait's data type, <c>NeedData</c>.</typeparam>
public sealed class TraitKey<T>
    where T : struct, ITraitData<T>
{
    internal TraitKey(int index) => Index = index;

    /// <summary>The key's place among the trait's keys, from 0.</summary>
    internal int Index { get; }

    /// <summary>The key as a component or an event holds it (decision 394): read back with <see cref="GameData.KeyOf{T}(Ref{T})"/>.</summary>
    public Ref<T> AsRef => new(Index);

    /// <summary>The same key is the same object (decision 106): equal only to itself.</summary>
    public override bool Equals(object? obj) => ReferenceEquals(this, obj);

    /// <summary>The key's place: the same on every run, unlike the runtime's identity hash (D5).</summary>
    public override int GetHashCode() => Index;
}

/// <summary>
/// An entry's traits, as it holds them (decision 294): those written under its <c>traits:</c> that
/// have code (decision 76), with those of the named traits it includes, its own winning (decision
/// 165), then its section's own block (decision 285), then what its <c>is</c> chain holds, merged
/// field by field (decision 292), every value whole.
/// </summary>
public readonly struct TraitBlock
{
    private readonly TraitsData? _data;

    internal TraitBlock(TraitsData data) => _data = data;

    /// <summary>The traits, or null for a <c>default</c> value that was never read.</summary>
    internal TraitsData? Data => _data;

    /// <summary>
    /// True when the entry holds the trait: itself, through what it includes, its section's block
    /// (decision 285) or its <c>is</c> chain (decision 294).
    /// </summary>
    /// <remarks>A line trait: true when this level gives a line (<see cref="Lines{T}"/>).</remarks>
    public bool Has<T>()
        where T : struct, ITraitData<T> =>
        T.Shape.Lines ? _data?.Baked.LinesOf<T>().Count > 0 : _data?.Holds.Find<T>() is not null;

    /// <summary>The value of a trait holding one value, whole; false when the entry doesn't hold it.</summary>
    /// <exception cref="InvalidOperationException">The trait is keyed, or written as lines: read it with <see cref="Keyed{T}"/> or <see cref="Lines{T}"/>.</exception>
    public bool TryGet<T>(out T value)
        where T : struct, ITraitData<T>
    {
        value = default;
        if (T.Shape.Lines)
        {
            throw new InvalidOperationException(
                $"`{T.Shape.Key}` is written as lines: read it with Lines<{typeof(T).Name}>()."
            );
        }
        if (_data?.Holds.Find<T>() is not { } trait)
            return false;
        if (trait.Keyed)
        {
            throw new InvalidOperationException(
                $"`{T.Shape.Key}` is keyed by {T.Shape.KeyedBy}: read it with Keyed<{typeof(T).Name}>()."
            );
        }

        value = trait.Value;
        return true;
    }

    /// <summary>The values of a keyed trait, in the order of its keys, each whole; empty when the entry doesn't hold it.</summary>
    /// <exception cref="InvalidOperationException">The trait holds one value, or is written as lines: read it with <see cref="TryGet{T}"/> or <see cref="Lines{T}"/>.</exception>
    public ReadOnlySpan<(TraitKey<T> Key, T Data)> Keyed<T>()
        where T : struct, ITraitData<T>
    {
        if (T.Shape.Lines)
        {
            throw new InvalidOperationException(
                $"`{T.Shape.Key}` is written as lines: read it with Lines<{typeof(T).Name}>()."
            );
        }
        if (T.Shape.KeyedBy is null)
        {
            throw new InvalidOperationException(
                $"`{T.Shape.Key}` holds one value: read it with TryGet<{typeof(T).Name}>()."
            );
        }

        return _data?.Holds.Find<T>() is { } trait ? trait.Items : default;
    }

    /// <summary>
    /// The lines of a line trait this level gives (decisions 317 and 318): its own, its includes'
    /// and its section's block's, in that order; each level of its chain gives its own, as its
    /// prefab does (decision 153). Empty when it gives none.
    /// </summary>
    /// <exception cref="InvalidOperationException">The trait isn't a line trait.</exception>
    public IReadOnlyList<T> Lines<T>()
        where T : struct, ITraitData<T>
    {
        if (!T.Shape.Lines)
        {
            throw new InvalidOperationException(
                $"`{T.Shape.Key}` isn't written as lines: read it with {(T.Shape.KeyedBy is null ? "TryGet" : "Keyed")}<{typeof(T).Name}>()."
            );
        }

        return _data is null ? [] : [.. _data.Baked.LinesOf<T>().AsValueEnumerable().Select(static l => l.Data)];
    }
}

/// <summary>The traits of one entry, by type: lookups only, never iterated (D2).</summary>
internal sealed class TraitsData
{
    /// <summary>The builder that made these traits, for the bake (decision 114); null when the loader read them.</summary>
    public object? Owner { get; init; }

    private readonly Dictionary<Type, object> _traits = [];

    /// <summary>Its conditional traits (decision 196), in the order written; once expanded, its includes' too.</summary>
    public List<WhileRule> Whiles { get; } = [];

    /// <summary>The named traits it includes (decision 165), each with where it's named; in the order written.</summary>
    public List<(int Trait, SourceRange At)> Includes { get; } = [];

    /// <summary>
    /// Its hooks (decisions 248, 270 and 271), in the order written: this block's own, never merged
    /// down a chain, each firing on whoever holds the block.
    /// </summary>
    public List<Hook> Hooks { get; } = [];

    /// <summary>
    /// Its includes in the order they merged, once expanded (decision 298): what the trait tree
    /// lists them in, so its replaced marks match; null until then.
    /// </summary>
    public List<(int Trait, SourceRange At)>? MergeOrder { get; set; }

    /// <summary>
    /// Its level's traits with every included trait's, once the load expands them, its own fields
    /// winning (decision 292); for an entry, its section's block below them (decision 285) unless
    /// an entry of its own section up its chain holds it; with the level's modifiers and
    /// <c>while</c>s. Null until then, and for traits that include nothing and hold no block.
    /// </summary>
    public TraitsData? Expanded { get; set; }

    /// <summary>What a level gives, its modifiers and `while`s among them: the expanded traits, or these.</summary>
    public TraitsData Baked => Expanded ?? this;

    /// <summary>
    /// For an entry: what it holds, its own level's traits over its `is` chain's, merged field by
    /// field (decision 294), every value whole; null for a named trait's or a grant's traits.
    /// Traits declared in C# only: modifiers stay each level's own, stacking up the chain (decision 153).
    /// </summary>
    public TraitsData? Held { get; set; }

    /// <summary>What a reader of an entry's traits reads: what it holds, or what its level gives.</summary>
    public TraitsData Holds => Held ?? Baked;

    /// <summary>The trait's value on this entry, or null when it doesn't write it.</summary>
    public TraitValues<T>? Find<T>()
        where T : struct, ITraitData<T> => _traits.TryGetValue(typeof(T), out var trait) ? (TraitValues<T>)trait : null;

    /// <summary>Adds a trait read on this entry; a map's keys being unique, at most once.</summary>
    public void Add<T>(TraitValues<T> trait)
        where T : struct, ITraitData<T> => _traits.Add(typeof(T), trait);

    /// <summary>Takes a trait away: one whose every key was left out (decision 281).</summary>
    public void Remove<T>()
        where T : struct, ITraitData<T> => _traits.Remove(typeof(T));

    /// <summary>The lines of a line trait written here (decision 318), each with its fields and its place; empty when there's none.</summary>
    public IReadOnlyList<(T Data, ulong Written, SourceRange At)> LinesOf<T>()
        where T : struct, ITraitData<T> => Find<T>()?.Lines ?? (IReadOnlyList<(T, ulong, SourceRange)>)[];

    /// <summary>
    /// Takes away the lines of a line trait that <paramref name="drop"/> says don't bind (decision
    /// 307), the trait with its last line (decision 318); true when one went.
    /// </summary>
    public bool RemoveLines<T>(Predicate<(T Data, ulong Written, SourceRange At)> drop)
        where T : struct, ITraitData<T>
    {
        if (Find<T>() is not { } trait || trait.Lines.RemoveAll(drop) == 0)
            return false;
        if (trait.Lines.Count == 0)
            Remove<T>();
        return true;
    }
}

/// <summary>
/// A trait's value on one entry: one value, or one per key once the keys are numbered; each with
/// the fields it writes (decision 292: a value written lower wins field by field) and where.
/// </summary>
internal sealed class TraitValues<T>
    where T : struct, ITraitData<T>
{
    private readonly List<(string Key, T Data, ulong Written, SourceRange At)> _pending = [];
    private (TraitKey<T> Key, T Data)[] _items = [];
    private (ulong Written, SourceRange At)[] _itemsWritten = [];

    /// <param name="keyed">True for a trait with one value per key.</param>
    public TraitValues(bool keyed) => Keyed = keyed;

    /// <summary>True for a trait with one value per key.</summary>
    public bool Keyed { get; }

    /// <summary>
    /// A line trait's lines (decision 318), in the order written, each with the fields it writes and
    /// where: one at least, a trait whose lines all went being taken away; empty for any other trait.
    /// </summary>
    public List<(T Data, ulong Written, SourceRange At)> Lines { get; } = [];

    /// <summary>The value of a trait holding one.</summary>
    public T Value { get; set; }

    /// <summary>The fields <see cref="Value"/> writes, a bit per field in the trait's order.</summary>
    public ulong Written { get; set; }

    /// <summary>Where <see cref="Value"/> is written: its trait's key; nowhere for the bake's.</summary>
    public SourceRange At { get; set; }

    /// <summary>The values of a keyed trait, once its keys are numbered.</summary>
    public (TraitKey<T> Key, T Data)[] Items => _items;

    /// <summary>The fields each of <see cref="Items"/> writes and where, in the same order.</summary>
    public ReadOnlySpan<(ulong Written, SourceRange At)> ItemsWritten => _itemsWritten;

    /// <summary>The values of a keyed trait as read, by the keys as written.</summary>
    public IReadOnlyList<(string Key, T Data, ulong Written, SourceRange At)> Pending => _pending;

    /// <summary>Adds a key's value as read, with the fields it writes and where its key is.</summary>
    public void AddPending(string key, T data, ulong written, SourceRange at) => _pending.Add((key, data, written, at));

    /// <summary>The values of a keyed trait given whole, keys already made: the bake's (decision 114), or a merge's.</summary>
    public void SetItems((TraitKey<T> Key, T Data, ulong Written, SourceRange At)[] items)
    {
        (TraitKey<T> Key, T Data, ulong Written, SourceRange At)[] sorted = [.. items];
        Array.Sort(sorted, static (a, b) => a.Key.Index.CompareTo(b.Key.Index));
        _items = [.. sorted.AsValueEnumerable().Select(static i => (i.Key, i.Data))];
        _itemsWritten = [.. sorted.AsValueEnumerable().Select(static i => (i.Written, i.At))];
    }

    /// <summary>Marks fields of the value at <paramref name="item"/> unwritten: left unset (decision 306), its chain's apply.</summary>
    public void Unwrite(int item, ulong bits) =>
        _itemsWritten[item] = (_itemsWritten[item].Written & ~bits, _itemsWritten[item].At);

    /// <summary>Takes a keyed trait's value away, by its key's place: a tune that doesn't bind (decision 281).</summary>
    public void RemoveKey(int key) => SetItems([.. All().AsValueEnumerable().Where(item => item.Key.Index != key)]);

    /// <summary>The values of a keyed trait with what they write, in the order of the keys.</summary>
    public (TraitKey<T> Key, T Data, ulong Written, SourceRange At)[] All()
    {
        var all = new (TraitKey<T>, T, ulong, SourceRange)[_items.Length];
        for (var i = 0; i < all.Length; i++)
            all[i] = (_items[i].Key, _items[i].Data, _itemsWritten[i].Written, _itemsWritten[i].At);
        return all;
    }

    /// <summary>Gives each value its key once every entry is read, in the order of the keys.</summary>
    /// <param name="keys">The load's one key object per key, by its text.</param>
    public void Number(IReadOnlyDictionary<string, TraitKey<T>> keys) =>
        SetItems([.. _pending.AsValueEnumerable().Select(item => (keys[item.Key], item.Data, item.Written, item.At))]);
}
