using System.Globalization;

namespace Loum.Authoring;

/// <summary>A section's entries as read, with their keys: one per declared section.</summary>
internal abstract class SectionTable
{
    private readonly Dictionary<string, int> _index;
    private int[]? _parents; // null until the data is whole

    protected SectionTable(SectionShape shape, IReadOnlyList<string> keys)
    {
        Shape = shape;
        Keys = keys;
        _index = new Dictionary<string, int>(keys.Count, StringComparer.Ordinal);
        for (var i = 0; i < keys.Count; i++)
            _index.Add(keys[i], i);
    }

    /// <summary>The section's declaration.</summary>
    public SectionShape Shape { get; }

    /// <summary>The ids, in ordinal order: an entry's index is its place here.</summary>
    public IReadOnlyList<string> Keys { get; }

    /// <summary>The index of the entry keyed <paramref name="key"/>.</summary>
    public bool TryIndex(string key, out int index) => _index.TryGetValue(key, out index);

    /// <summary>Reads one entry's fields into its slot.</summary>
    /// <param name="shown">Where the entry is written, as messages name it (<see cref="DataEntry.Shown"/>).</param>
    public abstract void Read(int index, DataValue key, DataNode fields, string shown, DataReader reader);

    /// <summary>Runs the game's <c>Check</c> on one entry, or on the one block at 0, if it declares one (decision 94).</summary>
    public abstract void RunCheck(int index, DataCheck check);

    /// <summary>Leaves unset each entry's stat field naming no stat, said where it's written (decision 306).</summary>
    public abstract void Unbind();

    /// <summary>True when <paramref name="id"/> is this table's id object of the entry at <paramref name="index"/> (decision 103).</summary>
    public abstract bool Owns(int index, object id);

    /// <summary>The id object of the entry at <paramref name="index"/>: what a start names it by (decision 77).</summary>
    public abstract object IdAt(int index);

    /// <summary>Writes one entry (or the one block) as lines of the dump under <paramref name="path"/>.</summary>
    public abstract void Dump(int index, string path, DataDump dump);

    /// <summary>One entry (or the one block) as the bake's C# struct literal.</summary>
    public abstract string Code(int index, ContentCode code);

    /// <summary>
    /// The traits the entry at <paramref name="index"/> writes under <c>traits:</c>, given an empty
    /// block when it writes none: an entry of a section with its own block holds that block
    /// (decision 285), unless an entry of its own section up its chain holds it. Null when the
    /// section's entries hold no traits.
    /// </summary>
    public abstract TraitsData? TraitsOf(int index);

    /// <summary>The type's own block the entry at <paramref name="index"/> writes under <c>shared:</c> (decision 327); null when it writes none, or its section has no shared side.</summary>
    public abstract TraitsData? SharedOf(int index);

    /// <summary>True once <see cref="Parents"/> is set: every link of the data read or given.</summary>
    public bool Linked => _parents is not null;

    /// <summary>
    /// Each entry's parent within the section, by index: the first entry of this section up its <c>is</c> chain (a
    /// critter's), -1 for none. What a quota walks a unit's chain up by (decision 502); empty until
    /// <see cref="Linked"/>.
    /// </summary>
    public ReadOnlySpan<int> Parents => _parents;

    /// <summary>Sets <see cref="Parents"/> from every entry's <c>is</c>, once the data is whole.</summary>
    public void LinkParents(
        IReadOnlyDictionary<(Type Section, int Index), (Type Section, int Index, SourceRange At)> links
    )
    {
        var parents = new int[Keys.Count];
        for (var i = 0; i < parents.Length; i++)
        {
            // Through other sections' entries too, should a chain leave the section and come back: at most a step a
            // link, so a chain looping (which `check` refuses, the bake's builder not) ends the walk all the same.
            parents[i] = -1;
            var at = (Section: Shape.Type, Index: i);
            for (var steps = 0; steps <= links.Count && links.TryGetValue(at, out var to); steps++)
            {
                if (to.Section == Shape.Type)
                {
                    parents[i] = to.Index;
                    break;
                }
                at = (to.Section, to.Index);
            }
        }
        _parents = parents;
    }
}

/// <summary>The entries of one section, in their struct.</summary>
internal sealed class SectionTable<T>(SectionShape<T> shape, IReadOnlyList<string> keys) : SectionTable(shape, keys)
    where T : struct, ISectionData<T>
{
    /// <summary>The entries, in the order of their ids.</summary>
    public T[] Entries { get; } = new T[keys.Count];

    /// <summary>One id per entry, made once (decision 103).</summary>
    public Id<T>[] Ids { get; } = [.. ValueEnumerable.Range(0, keys.Count).Select(static index => new Id<T>(index))];

    public override void Read(int index, DataValue key, DataNode fields, string shown, DataReader reader) =>
        Entries[index] = reader.ReadFields(
            key,
            // A named trait is written flat (decision 167): its traits are the entry's own keys, read
            // as the `traits:` its struct declares; its `look` stays the entry's.
            typeof(T) == typeof(TraitEntry)
                ? Flat(fields, reader.NamesOnly)
                : fields,
            shape.TypedFields,
            shape.Key,
            shown,
            entry: !shape.Single
        );

    // A named trait's own keys (decision 167): its look and its stacks (decision 264); everything
    // else is its traits, its `stats` among them (decision 304). Names only (decision 511 amended by #327), of its
    // traits its `stats` alone: its own keys are Loum's, read alike either way.
    private static DataNode Flat(DataNode fields, bool namesOnly)
    {
        if (fields is not DataMap map)
            return fields;
        var traits = map
            .Pairs.AsValueEnumerable()
            .Where(p => !Own(p.Key.Text) && (!namesOnly || p.Key.Text == StatData.Trait.Key))
            .ToArray();
        var kept = map.Pairs.AsValueEnumerable().Where(static p => Own(p.Key.Text)).ToArray();
        var traitsKey = new DataValue(map.Range, TraitEntry.FieldName(nameof(TraitEntry.Traits)), quoted: false);
        return new DataMap(map.Range, [.. kept, new DataPair(traitsKey, new DataMap(map.Range, [.. traits]))]);

        static bool Own(string key) =>
            key is DataReader.Look or DataReader.LookSchema || key == TraitEntry.FieldName(nameof(TraitEntry.Stacks));
    }

    public override void RunCheck(int index, DataCheck check)
    {
        if (shape.Single)
            shape.BlockCheck?.Invoke(in Entries[index], check);
        else
            shape.Check?.Invoke(in Entries[index], Ids[index], check);
    }

    public override void Unbind()
    {
        for (var i = 0; i < Entries.Length; i++)
        {
            foreach (var field in shape.TypedFields)
                field.Unbind(ref Entries[i]);
        }
    }

    public override bool Owns(int index, object id) =>
        index >= 0 && index < Ids.Length && ReferenceEquals(Ids[index], id);

    public override object IdAt(int index) => Ids[index];

    public override void Dump(int index, string path, DataDump dump)
    {
        foreach (var field in shape.TypedFields)
            field.Dump(in Entries[index], path, dump);
    }

    public override string Code(int index, ContentCode code) => code.Struct(in Entries[index], shape.TypedFields);

    public override TraitsData? TraitsOf(int index)
    {
        foreach (var field in shape.TypedFields)
        {
            if (!field.HoldsTraits)
                continue;
            if (field.TraitsOf(in Entries[index]) is { } written)
                return written;
            var traits = new TraitsData();
            field.SetTraits(ref Entries[index], traits);
            return traits;
        }
        return null;
    }

    public override TraitsData? SharedOf(int index)
    {
        foreach (var field in shape.TypedFields)
        {
            if (field.HoldsShared)
                return field.TraitsOf(in Entries[index]);
        }
        return null;
    }

    /// <summary>Sets an entry given whole, by the bake: returns its <c>is</c> link, its traits and its shared block, as the reader records them.</summary>
    public ((Type Section, int Index)? Link, TraitsData? Traits, TraitsData? Shared) Set(int index, in T entry)
    {
        Entries[index] = entry;
        (Type, int)? link = null;
        TraitsData? traits = null,
            shared = null;
        foreach (var field in shape.TypedFields)
        {
            link ??= field.LinkOf(in entry);
            if (field.HoldsTraits)
                traits ??= field.TraitsOf(in entry);
            if (field.HoldsShared)
                shared ??= field.TraitsOf(in entry);
        }
        return (link, traits, shared);
    }
}

/// <summary>
/// The one reader (decision 88): fills data structs from Loum's nodes through their generated
/// field lists, reporting every problem with its place, and what has no code as new (decisions 76
/// and 79). Load time only: nothing here runs in a tick.
/// </summary>
internal sealed class DataReader
{
    /// <summary>An entry's own keys, never fields: its look (decisions 97 and 100).</summary>
    public const string Look = "look",
        LookSchema = "look_schema";

    private readonly Dictionary<Type, SectionTable> _tables;
    private readonly IReadOnlyList<SectionTable> _ordered; // the tables in the shapes' order: what's walked (D2)
    private readonly Dictionary<string, TraitShape> _traitShapes;
    private readonly List<string> _traitKeys;
    private readonly List<string> _sharedKeys;
    private readonly Dictionary<TraitShape, List<TraitsData>> _traits = [];
    private (Type Section, int Index) _entry = (typeof(void), -1);
    private string _shown = ""; // the entry's path in messages: `traits.glutton`, a zone's where it's written
    private bool _atEntry; // reading an entry's own fields, not a trait's or a one-block section's
    private bool _whole; // reading fields whose required ones are checked as read: an entry's, a line's, an effect's
    private string _fieldShown = ""; // the field being read, as its path is said: `constructible.requires`
    private bool _inGrant; // reading a `while`'s grant: a line naming nothing leaves the whole `while` out
    private readonly IReadOnlyList<EffectShape> _effects; // every effect's forms, by verb (decision 341)
    private readonly IReadOnlyList<HookEventShape> _events; // the declared events (decision 342)

    public DataReader(
        Diagnostics diagnostics,
        IReadOnlyList<SectionTable> tables,
        IReadOnlyList<TraitShape> traits,
        IReadOnlyList<EffectShape>? effects = null,
        IReadOnlyList<HookEventShape>? events = null
    )
    {
        Diagnostics = diagnostics;
        _effects = effects ?? [];
        _events = events ?? [];
        _tables = tables.AsValueEnumerable().ToDictionary(static table => table.Shape.Type);
        _ordered = tables;
        _traitShapes = traits.AsValueEnumerable().ToDictionary(static trait => trait.Key, StringComparer.Ordinal);
        // What a designer writes by its key anywhere: `stats` is a named trait's (decisions 296 and 304), not offered.
        _traitKeys =
        [
            .. traits.AsValueEnumerable().Where(static w => w.Type != typeof(StatData)).Select(static w => w.Key),
        ];
        // What a `shared` block may name (decision 316), in the shapes' order (D2).
        _sharedKeys =
        [
            .. traits
                .AsValueEnumerable()
                .Where(static w => w.Type != typeof(StatData) && w.Sharing != Sharing.Never)
                .Select(static w => w.Key),
        ];
    }

    /// <summary>Where every problem and to-do goes.</summary>
    public Diagnostics Diagnostics { get; }

    /// <summary>
    /// True for the names-only load (<see cref="GameData.LoadNames"/>, decision 511 amended by #327): of a named trait's
    /// traits, its <c>stats:</c> alone are read, the others possibly naming the game's words, which that load hasn't;
    /// its own keys, Loum's, are read as a full load reads them.
    /// </summary>
    public bool NamesOnly { get; init; }

    /// <summary><c>sim.ticks_per_second</c>, once read; null before, or when it's wrong (durations then aren't converted).</summary>
    public int? TicksPerSecond { get; set; }

    /// <summary>The dotted path of the field being read, for what has no code inside it (<c>needs.decay</c>).</summary>
    public string Subject { get; private set; } = "";

    /// <summary>
    /// While a line of a line trait is read (decision 318), what a stat naming none leaves out:
    /// <c>This modifier</c>, or <see cref="LeftOutWhile"/> in a grant (decision 306); null otherwise.
    /// </summary>
    public string? LineLeftOut { get; private set; }

    /// <summary>Each entry's <c>is</c>: (section, index) → (section, index, where it's written).</summary>
    public Dictionary<(Type Section, int Index), (Type Section, int Index, SourceRange At)> Links { get; } = [];

    /// <summary>The traits each entry writes under <c>traits:</c>, by its section and index: what a sim bakes (decision 104).</summary>
    public Dictionary<(Type Section, int Index), TraitsData> EntryTraits { get; } = [];

    /// <summary>The block each entry writes under <c>shared:</c>, its type's own (decisions 271 and 327), by its section and index.</summary>
    public Dictionary<(Type Section, int Index), TraitsData> EntryShared { get; } = [];

    /// <summary>Where each field of an entry is written, and each id in an id map (<see cref="DataCheck"/>).</summary>
    public Dictionary<(Type Section, int Index, string Member, int Key), SourceRange> Ranges { get; } = [];

    /// <summary>The table of a section, by its entry type.</summary>
    /// <exception cref="InvalidOperationException">The section isn't among the loaded declarations.</exception>
    public SectionTable Table(Type section) =>
        _tables.TryGetValue(section, out var table)
            ? table
            : throw new InvalidOperationException(
                $"{section.Name} isn't among the sections the data is loaded with: load with the LoumGame.Definition of its assembly."
            );

    /// <summary>The blocks writing each trait declared in C#, for numbering its keys.</summary>
    public IReadOnlyList<TraitsData> TraitsOf(TraitShape trait) => _traits.TryGetValue(trait, out var all) ? all : [];

    /// <summary>Starts an entry: links, ranges and traits in it are its own.</summary>
    /// <param name="shown">Where the entry is written, as messages name it (<see cref="DataEntry.Shown"/>).</param>
    public void BeginEntry(Type section, int index, string shown = "")
    {
        _entry = (section, index);
        _shown = shown;
    }

    /// <summary>Fills a <typeparamref name="T"/> from a map of fields, reporting each problem.</summary>
    /// <param name="key">What the map is under, where a missing field is reported.</param>
    /// <param name="subject">The path a field with no code is grouped under (<c>units</c>, <c>needs</c>).</param>
    /// <param name="shown">The path messages show (<c>units.goblin</c>, <c>needs.hunger</c>).</param>
    /// <param name="entry">True for an entry of a section: its fields' places are kept, and its look keys are its own.</param>
    public T ReadFields<T>(
        DataValue key,
        DataNode node,
        IReadOnlyList<FieldShape<T>> fields,
        string subject,
        string shown,
        bool entry = false
    )
        where T : struct => Read(key, node, fields, subject, shown, entry, required: true, null, out _, out _);

    /// <summary>
    /// A trait's value: its fields and the ones it writes, a bit each in <paramref name="fields"/>'
    /// order. A required field isn't checked here: a value written lower takes the fields it
    /// doesn't write from above (decision 292), checked once each entry's traits are merged.
    /// </summary>
    public T ReadTraitFields<T>(
        DataValue key,
        DataNode node,
        IReadOnlyList<FieldShape<T>> fields,
        string subject,
        string shown,
        out ulong written
    )
        where T : struct =>
        Read(key, node, fields, subject, shown, entry: false, required: false, null, out written, out _);

    /// <summary>
    /// A line of a line trait (decision 318), read whole: its required fields written in it. A
    /// required field naming what has no code yet, or a stat no trait declares, leaves the line
    /// out (decisions 306 and 308): <paramref name="kept"/> false, nothing more said.
    /// </summary>
    /// <param name="noun">What a line is called, <c>modifier</c>.</param>
    public T ReadLine<T>(
        DataValue key,
        DataNode node,
        IReadOnlyList<FieldShape<T>> fields,
        string subject,
        string noun,
        out ulong written,
        out bool kept
    )
        where T : struct
    {
        var outer = LineLeftOut;
        LineLeftOut = _inGrant ? LeftOutWhile : $"This {noun}";
        var line = Read(key, node, fields, subject, noun, entry: false, required: true, noun, out written, out kept);
        LineLeftOut = outer;
        return line;
    }

    private T Read<T>(
        DataValue key,
        DataNode node,
        IReadOnlyList<FieldShape<T>> fields,
        string subject,
        string shown,
        bool entry,
        bool required,
        string? lineNoun,
        out ulong written,
        out bool kept
    )
        where T : struct
    {
        var target = default(T);
        written = 0;
        kept = true;
        var refused = Diagnostics.ErrorCount; // a line with an error isn't kept: the data won't load, and nothing reads half a line
        if (node is DataValue { IsNull: true })
            node = new DataMap(node.Range, []);
        if (node is not DataMap map)
        {
            Diagnostics.Error(node.Range, $"`{key.Text}` is a map of fields.");
            return target;
        }
        var outer = _atEntry;
        var keyOf = new Dictionary<int, string>(); // the key each field was read from: a choice takes one (decision 324)
        foreach (var (name, value) in map.Pairs)
        {
            if (entry && name.Text is Look or LookSchema)
                continue;
            var at = Find(fields, name.Text);
            if (at < 0 && entry && name.Text == DataSet.Shared)
            {
                // Decision 327: a type's shared side is its struct's to declare.
                Diagnostics.Error(
                    name.Range,
                    $"`{shown}.{name.Text}`: its section's entries have no shared side, their struct declares no `Shared` field (decision 327)."
                );
                continue;
            }
            if (at < 0)
            {
                Diagnostics.NotImplemented(
                    name.Range,
                    $"{subject}.{name.Text}",
                    name.Text,
                    fields.AsValueEnumerable().SelectMany(static f => f.Names).ToArray(),
                    lineNoun is null ? $"{shown}.{name.Text}" : $"{subject}.{name.Text}"
                );
                continue;
            }
            if (value is DataValue { IsNull: true })
                continue; // written with nothing: not written, one rule for every kind
            if (keyOf.TryGetValue(at, out var other))
            {
                Diagnostics.Error(name.Range, $"`{other}` and `{name.Text}` are one choice: write one of them.");
                continue;
            }
            keyOf.Add(at, name.Text);
            var field = fields[at];
            _atEntry = entry;
            if (entry)
                Record(field.Member, -1, name.Range);
            Subject = $"{subject}.{name.Text}";
            var (errors, news) = (Diagnostics.ErrorCount, Diagnostics.NewCount);
            var (outerWhole, outerShown) = (_whole, _fieldShown);
            (_whole, _fieldShown) = (required, lineNoun is null ? $"{shown}.{name.Text}" : $"{subject}.{name.Text}");
            field.Read(name, value, ref target, this);
            (_whole, _fieldShown) = (outerWhole, outerShown);
            // Decision 306: a value left out (or new) isn't written, so its chain's value applies;
            // a refused one is, said once with no "needs" after it. A required field naming
            // something with no code yet has nothing to fall back on: an error saying so.
            if (field.IsSet(in target) || Diagnostics.ErrorCount != errors)
            {
                written |= 1UL << at;
            }
            else if (field.Required && lineNoun is not null)
            {
                kept = false; // a line naming what doesn't bind or has no code yet: left out, said (decision 306)
            }
            else if (field.Required && Diagnostics.NewCount != news)
            {
                Diagnostics.Error(
                    name.Range,
                    $"`{shown}.{name.Text}` names something with no code yet: a required field has nothing to fall back on."
                );
                written |= 1UL << at;
            }
            _atEntry = outer;
        }
        for (var f = 0; f < fields.Count && required && kept; f++)
        {
            if (fields[f].Required && (written & (1UL << f)) == 0)
            {
                Diagnostics.Error(
                    lineNoun is null ? key.Range : map.Range,
                    lineNoun is null
                        ? $"`{shown}` needs {fields[f].Wanted}."
                        : $"A {lineNoun} needs {fields[f].Wanted}."
                );
            }
        }
        if (lineNoun is not null && Diagnostics.ErrorCount != refused)
            kept = false;

        return target;
    }

    /// <summary>
    /// A block's fields (decision 501), read where its field is: the fields it writes, a bit each in
    /// <paramref name="fields"/>' order. Its required fields are checked here where the struct holding it has its own
    /// checked as read (an entry's, a line's, an effect's); in a trait, once the entry's traits are merged, as the
    /// trait's own are (decision 292).
    /// </summary>
    internal TBlock ReadBlockData<TBlock>(
        DataValue key,
        DataNode node,
        IReadOnlyList<FieldShape<TBlock>> fields,
        out ulong written
    )
        where TBlock : struct
    {
        var (subject, shown) = (Subject, _fieldShown);
        var block = Read(key, node, fields, subject, shown, entry: false, _whole, null, out written, out _);
        Subject = subject;
        return block;
    }

    // The place in `fields` of the field read from the key `name` (a choice from any of its keys), or -1.
    private static int Find<T>(IReadOnlyList<FieldShape<T>> fields, string name)
        where T : struct
    {
        for (var f = 0; f < fields.Count; f++)
        {
            if (fields[f].Names.AsValueEnumerable().Contains(name))
                return f;
        }

        return -1;
    }

    /// <summary>Reports each key of <paramref name="map"/> not in <paramref name="known"/> as new, under <paramref name="subject"/>.</summary>
    public void ReportUnknown(DataMap map, IReadOnlyList<string> known, string subject)
    {
        foreach (var (name, _) in map.Pairs)
        {
            if (!known.AsValueEnumerable().Contains(name.Text))
                Diagnostics.NotImplemented(name.Range, $"{subject}.{name.Text}", name.Text, known);
        }
    }

    /// <summary>Reads the traits under an entry's <c>traits:</c> (decision 95: each only in its sections).</summary>
    public void ReadTraits(DataNode node, TraitsData traits)
    {
        if (node is DataValue { IsNull: true })
            return;
        if (node is not DataMap map)
        {
            Diagnostics.Error(node.Range, "`traits` is a map of traits: `traits: { needs: { ... } }`.");
            return;
        }
        var section = Table(_entry.Section).Shape;
        if (_entry.Index >= 0) // a section's own block (decision 285) is no entry's
            EntryTraits[_entry] = traits;
        foreach (var pair in map.Pairs)
        {
            if (pair.Key.Text == Include)
            {
                ReadIncludes(pair.Value, traits, "This `include`");
                continue;
            }
            if (pair.Key.Text.StartsWith(Hook.Prefix, StringComparison.Ordinal))
            {
                ReadHook(pair, traits);
                continue;
            }
            if (pair.Key.Text == While)
            {
                var read = traits.Whiles.Count;
                ReadWhiles(pair.Value, traits);
                // Decision 108: read and checked, and the developer's to-do until the sim evaluates
                // it: a threshold at another scope, a grant to another receiver (decision 242).
                foreach (var rule in traits.Whiles.AsValueEnumerable().Skip(read))
                {
                    if (!WhileRule.Evaluated(rule))
                    {
                        Diagnostics.NotImplemented(
                            rule.At,
                            "while granting to another receiver (no evaluation yet: read and checked, not in the sim)",
                            "This `while` grants to another receiver (decision 242): read and checked, and not evaluated by the sim yet"
                        );
                    }
                }
                continue;
            }
            if (section.Type == typeof(TraitEntry) && pair.Key.Text is "traits" or "is")
            {
                Diagnostics.Error(
                    pair.Key.Range,
                    $"A named trait is written flat (decision 167): put its traits directly under `{_shown}`, without `{pair.Key.Text}`."
                );
                continue;
            }
            if (!_traitShapes.TryGetValue(pair.Key.Text, out var trait))
            {
                var named = Table(typeof(TraitEntry));
                if (named.TryIndex(pair.Key.Text, out var tuned))
                {
                    ReadTune(pair, tuned, traits);
                }
                else if (MovedIntoStats(pair.Key) is { } moved)
                {
                    Diagnostics.Error(pair.Key.Range, moved);
                }
                else // a typo of a trait or of a named trait to tune: the hint names either
                {
                    Diagnostics.NotImplemented(
                        pair.Key.Range,
                        pair.Key.Text,
                        pair.Key.Text,
                        [.. _traitKeys, .. named.Keys]
                    );
                }
                continue;
            }
            if (trait.Type == typeof(StatData))
            {
                if (_entry.Section == typeof(TraitEntry) && _entry.Index >= 0)
                {
                    ReadStats(pair, Table(typeof(TraitEntry)).Keys[_entry.Index], definition: true, traits);
                }
                else
                {
                    Diagnostics.NotImplemented(
                        pair.Key.Range,
                        $"{trait.Key} (an entry's own stats, decision 296)",
                        $"`{trait.Key}` isn't implemented yet here: a named trait declares stats (decision 304), and a level tunes one by the trait's name, `hunger: {{ {trait.Key}: {{ value: {{ ... }} }} }}`"
                    );
                }
                continue;
            }
            // A named trait may hold any trait: the entry including it is where a trait's sections are checked.
            if (section.Type != typeof(TraitEntry) && !trait.IsOn(section.Type))
            {
                var on = trait.On.AsValueEnumerable().Select(type => $"`{Table(type).Shape.Key}`").JoinToString(", ");
                Diagnostics.NotImplemented(
                    pair.Key.Range,
                    $"{trait.Key} on {section.Key}",
                    $"`{trait.Key}` on `{section.Key}` isn't implemented yet (it's on {on})"
                );
                continue;
            }
            trait.Read(pair, traits, this);
            NotInSim(trait, pair.Key);
            Track(trait, traits);
        }
    }

    // Every block holding a trait, its keys numbered with every other's (TraitShape.NumberKeys).
    private void Track(TraitShape trait, TraitsData traits)
    {
        if (!_traits.TryGetValue(trait, out var all))
            _traits.Add(trait, all = []);
        if (all.Count == 0 || !ReferenceEquals(all[^1], traits))
            all.Add(traits);
    }

    /// <summary>
    /// Reads a type's own block (decisions 271 and 327), an entry's or its section's <c>shared:</c>.
    /// e1-0b reads its averages (decision 328); the rest of what decision 274 lets it hold is the
    /// developer's to-do until its step, and a trait acting on each unit doesn't bind there
    /// (decisions 289 and 316).
    /// </summary>
    public void ReadShared(DataNode node, TraitsData traits)
    {
        if (node is DataValue { IsNull: true })
            return;
        if (node is not DataMap map)
        {
            Diagnostics.Error(node.Range, "`shared` is a map of traits: `shared: { average: [ happiness.value ] }`.");
            return;
        }
        if (_entry.Index >= 0) // a section's own shared block is no entry's
            EntryShared[_entry] = traits;
        foreach (var pair in map.Pairs)
        {
            var key = pair.Key;
            if (key.Text == Include)
            {
                // Decisions 272 and 333: held by the type's companion, every unit below pointing to it.
                ReadIncludes(pair.Value, traits, "This `include`");
                continue;
            }
            if (key.Text == While)
            {
                // Decision 287: evaluated once, on the type, granting to it.
                var read = traits.Whiles.Count;
                ReadWhiles(pair.Value, traits);
                foreach (var rule in traits.Whiles.AsValueEnumerable().Skip(read))
                {
                    if (!WhileRule.EvaluatedOnType(rule))
                    {
                        Diagnostics.NotImplemented(
                            rule.At,
                            "while on a type granting to another receiver (no evaluation yet)",
                            "This `while` grants to another receiver (decision 242): read and checked, and not evaluated by the sim yet"
                        );
                    }
                }
                continue;
            }
            if (key.Text.StartsWith(Hook.Prefix, StringComparison.Ordinal))
            {
                ReadHook(pair, traits); // fires once on the type (decision 271)
                continue;
            }
            if (!_traitShapes.TryGetValue(key.Text, out var trait))
            {
                // Decisions 283 and 288: a named trait's stats tuned, the type's own.
                if (Table(typeof(TraitEntry)).TryIndex(key.Text, out var tuned))
                    ReadTune(pair, tuned, traits);
                else
                    Diagnostics.NotImplemented(key.Range, $"{key.Text} in shared", key.Text, _sharedKeys);
                continue;
            }
            switch (trait.Sharing)
            {
                case Sharing.Never:
                    Diagnostics.Warning(
                        key.Range,
                        $"`{key.Text}` acts on each unit, never on a type as one (decision 289): write it in `traits`. It's left out (decision 281)."
                    );
                    break;
                case Sharing.Yes:
                    trait.Read(pair, traits, this);
                    Track(trait, traits); // a keyed one's keys numbered with the rest (decision 289)
                    break;
                default:
                    Diagnostics.NotImplemented(
                        key.Range,
                        $"{trait.Key} in shared",
                        $"`{trait.Key}` in `shared` isn't implemented yet: its trait doesn't say yet whether a type can hold it as one (decision 289)"
                    );
                    break;
            }
        }
    }

    // Decision 108: read and checked, and the developer's to-do until it bakes or the sim reads it.
    private void NotInSim(TraitShape trait, DataValue key)
    {
        if (!trait.Bakes)
        {
            Diagnostics.NotImplemented(
                key.Range,
                $"{trait.Key} (no Bake: read and checked, not in the sim)",
                $"`{trait.Key}` has no Bake yet: it's read and checked, and not in the sim"
            );
        }
    }

    // Decision 304: what a named trait wrote beside its own stat before every stat was named; said
    // where nothing else takes the key (a trait declared in C#, a named trait to tune). Null for any other key.
    private static string? MovedIntoStats(DataValue key)
    {
        var stats = StatData.Trait.Key;
        if (key.Text == "stat")
            return $"`stat:` went (decision 304): a named trait names each of its stats under `{stats}:`, `{stats}: {{ value: {{ start: 100 }} }}`, and a level tunes one the same way.";
        var zones = StatData.FieldName(nameof(StatData.Zones));
        var margin = StatData.FieldName(nameof(StatData.Margin));
        return key.Text == zones || key.Text == margin
            ? $"`{key.Text}` is a stat's (decision 304): write it in the stat it splits, `{stats}: {{ value: {{ {margin}: 2, {zones}: {{ ... }} }} }}`."
            : null;
    }

    // `stats: { value: { start: 100, max: 100 } }` (decision 304): each stat named, keyed by its
    // trait's name and its own, `hunger.value`. In a named trait's definition (`definition`), or a
    // level tuning the trait, `hunger: { stats: { value: {...} } }` (decision 283).
    private void ReadStats(DataPair pair, string trait, bool definition, TraitsData traits)
    {
        var stats = StatData.Trait.Key;
        if (pair.Value is DataValue { IsNull: true })
            return;
        if (pair.Value is not DataMap map)
        {
            Diagnostics.Error(
                pair.Value.Range,
                $"`{stats}` is a map of stats, each by its name: `{stats}: {{ value: {{ start: 100 }} }}`."
            );
            return;
        }
        var zones = StatData.FieldName(nameof(StatData.Zones));
        var margin = StatData.FieldName(nameof(StatData.Margin));
        foreach (var (name, node) in map.Pairs)
        {
            DataKeys.Check(name, Diagnostics); // decision 131: still read, so what names it isn't also an error
            var fields = node;
            if (!definition && node is DataMap written)
            {
                // Decision 304: a stat's zones and margin are its definition's; a tune writes its other fields.
                foreach (var (field, _) in written.Pairs)
                {
                    if (field.Text == zones || field.Text == margin)
                    {
                        Diagnostics.Error(
                            field.Range,
                            $"`{field.Text}` is `{trait}.{name.Text}`'s, written where `{trait}` declares it: a tune writes its other fields (decisions 278 and 304)."
                        );
                    }
                }
                fields = new DataMap(
                    written.Range,
                    [.. written.Pairs.AsValueEnumerable().Where(p => p.Key.Text != zones && p.Key.Text != margin)]
                );
            }
            ReadStat(name, $"{trait}.{name.Text}", fields, traits);
        }
    }

    // `hunger: { stats: { value: { decay: ... } } }` (decisions 283 and 304): a level tuning a named
    // trait's stats, each the value of `stats` under the stat's key, merged over the trait's field by
    // field (decision 278). The load checks it binds (decision 281); a stat's zones and margin are
    // its definition's (decision 304).
    private void ReadTune(DataPair pair, int trait, TraitsData traits)
    {
        var stats = StatData.Trait.Key;
        if (pair.Value is DataValue { IsNull: true })
            return;
        if (pair.Value is not DataMap map)
        {
            Diagnostics.Error(
                pair.Value.Range,
                $"`{pair.Key.Text}` tunes the named trait: `{pair.Key.Text}: {{ {stats}: {{ value: {{ decay: ... }} }} }}`."
            );
            return;
        }
        if (_entry == (typeof(TraitEntry), trait))
        {
            Diagnostics.Error(
                pair.Key.Range,
                $"`{pair.Key.Text}` is this trait: write its `{stats}:` directly, not under its own name."
            );
            return;
        }
        foreach (var inner in map.Pairs)
        {
            if (inner.Key.Text == stats)
            {
                ReadStats(inner, pair.Key.Text, definition: false, traits);
                continue;
            }
            if (MovedIntoStats(inner.Key) is { } moved)
            {
                Diagnostics.Error(inner.Key.Range, moved);
                continue;
            }
            Diagnostics.NotImplemented(
                inner.Key.Range,
                $"{inner.Key.Text} in a tune (a named trait's block tuned, decision 283)",
                inner.Key.Text,
                [stats],
                $"{pair.Key.Text}.{inner.Key.Text}"
            );
        }
    }

    // A stat's fields (decision 284) as the value of `stats` under `key`, merged with the other
    // stats the block writes; its keys numbered with every other trait's.
    private void ReadStat(DataValue at, string key, DataNode node, TraitsData traits)
    {
        var shape = ShapeOf<StatData>();
        if (traits.Find<StatData>() is not { } values)
        {
            traits.Add(values = new TraitValues<StatData>(keyed: true) { At = at.Range });
            if (!_traits.TryGetValue(shape, out var all))
                _traits.Add(shape, all = []);
            all.Add(traits);
        }
        var data = ReadTraitFields(at, node, shape.TypedFields, shape.Key, shape.KeyPath(key), out var written);
        values.AddPending(key, data, written, at.Range);
    }

    private static TraitShape<T> ShapeOf<T>()
        where T : struct, ITraitData<T> => T.Shape;

    /// <summary>
    /// Reads a section's own block of traits (decision 285): its traits as an entry of the section
    /// writes them (decision 95: each only where it's declared), recorded as no entry's.
    /// </summary>
    /// <param name="shown">Where the block is written, as messages name it: <c>units.traits</c>.</param>
    public TraitsData ReadBlock(Type section, DataNode node, string shown)
    {
        BeginEntry(section, -1, shown);
        var traits = new TraitsData();
        ReadTraits(node, traits);
        BeginEntry(typeof(void), -1);
        return traits;
    }

    /// <summary>The key that lists the named traits a block of traits includes (decision 165): never a trait's.</summary>
    public const string Include = "include";

    /// <summary>The key that lists a block of traits' conditional traits (decision 196): never a trait's.</summary>
    public const string While = "while";

    /// <summary>A quota's count of units of any entry (decision 502): never the key of an entry of a section a quota names.</summary>
    public const string Any = "any";

    /// <summary>
    /// A stat as the data names it (decisions 276 and 304), <c>hunger.value</c> or
    /// <c>hunger.value.decay</c>: always its trait and its name, then its part if any, so the reader
    /// never guesses which is which. The stat is kept to resolve once every key is known; null when
    /// it's reported. A path past a trait declared in C# is an error (it declares no stat, decision
    /// 301), one past a name nothing declares is new.
    /// </summary>
    /// <param name="path">The path as written.</param>
    /// <param name="leftOut">What's left out when it names no stat its trait declares (decision 306); null for a required field, an error then.</param>
    public (Stat, StatPart)? StatPath(DataValue path, string? leftOut)
    {
        var parts = path.Text.Split('.');
        if (parts.Length > 3 || !parts.AsValueEnumerable().All(DataKeys.IsSnakeCase))
        {
            Diagnostics.Error(
                path.Range,
                $"`{path.Text}` isn't a stat: write its trait and its name, as `hunger.value`, then `.decay`, `.min` or `.max` for a part."
            );
            return null;
        }
        var part = parts.Length == 3 ? Part(parts[2]) : StatPart.Value;
        if (part is null)
        {
            Diagnostics.Error(
                path.Range,
                $"`{parts[2]}` isn't part of a stat: write `.decay`, `.min` or `.max`, or nothing for its value."
            );
            return null;
        }
        if (!Table(typeof(TraitEntry)).TryIndex(parts[0], out _))
        {
            if (_traitShapes.ContainsKey(parts[0]))
            {
                Diagnostics.Error(
                    path.Range,
                    $"`{parts[0]}` is a trait declared in C#, and declares no stat: a stat is a named trait's, `trait.stat` (decisions 301 and 304)."
                );
            }
            else // a typo of a named trait, or a stat no trait declares yet: the hint names either
            {
                Diagnostics.NotImplemented(
                    path.Range,
                    parts[0],
                    parts[0],
                    [.. _traitKeys, .. Table(typeof(TraitEntry)).Keys],
                    path.Text
                );
            }
            return null;
        }
        // A name the trait doesn't declare, `hunger` alone or `hunger.decay`, is said once every key is known, with the closest.
        var stat = new Stat(parts.Length == 1 ? parts[0] : $"{parts[0]}.{parts[1]}");
        Pending(stat, path.Range, leftOut);
        return (stat, part.Value);
    }

    // A stat's part as the data writes it, after its name: null for anything else.
    private static StatPart? Part(string text) =>
        text switch
        {
            "decay" => StatPart.Decay,
            "min" => StatPart.Min,
            "max" => StatPart.Max,
            _ => null,
        };

    // `while: [ { when: Condition, grants: { scope: faction, include: [berserk] } } ]` (decisions 196 and 212).
    private void ReadWhiles(DataNode node, TraitsData traits)
    {
        if (node is not DataList list)
        {
            Diagnostics.Error(
                node.Range,
                "`while` is a list: `while: [ { when: { has: furious }, grants: { include: [berserk] } } ]`."
            );
            return;
        }
        foreach (var item in list.Items)
        {
            if (item is not DataMap map)
            {
                Diagnostics.Error(
                    item.Range,
                    "A `while` is `{ when, grants }`, each grants block with an optional `scope`."
                );
                continue;
            }
            foreach (var (name, _) in map.Pairs)
            {
                if (name.Text == "scope")
                {
                    Diagnostics.Error(
                        name.Range,
                        "A receiver is written in its grants (decision 212): `grants: { scope: faction, modifiers: [...] }`."
                    );
                }
                else if (name.Text is not ("when" or "grants"))
                {
                    Diagnostics.Error(name.Range, $"A `while` has `when` and `grants`, not `{name.Text}`.");
                }
            }
            if (map.Get("when") is not { } when || map.Get("grants") is not { } grants)
            {
                Diagnostics.Error(item.Range, "A `while` needs its `when` and its `grants`.");
                continue;
            }
            var ops = new List<ConditionOp>();
            var read = ReadCondition(when, WhileScope.Self, ops);
            var blocks = ReadGrants(grants);
            if (read && blocks is not null)
                traits.Whiles.Add(new WhileRule(ops, blocks, item.Range));
        }
    }

    // A condition into its operations, in postfix order (decision 204): a map holds one condition
    // and an optional `scope`, inherited below it; a list holds several, all true. False when
    // something in it was refused (reported) or isn't implemented yet: the rule is then left out.
    private bool ReadCondition(DataNode node, WhileScope scope, List<ConditionOp> ops)
    {
        if (node is DataList list)
        {
            if (list.Items.Count == 0)
            {
                Diagnostics.Error(list.Range, "An empty list of conditions: write at least one.");
                return false;
            }
            var all = true;
            foreach (var item in list.Items)
                all &= ReadCondition(item, scope, ops);
            ops.Add(new ConditionOp(ConditionCode.All, null) { Count = list.Items.Count, At = list.Range });
            return all;
        }
        if (node is not DataMap map)
        {
            Diagnostics.Error(node.Range, "A condition is a map, `{ has: furious }`, or a list of them, all true.");
            return false;
        }
        if (map.Get("scope") is { } written)
        {
            if (ReadScope(written) is not { } read)
                return false;
            scope = read;
        }
        if (map.Get("stat") is not null)
            return ReadThreshold(map, scope, ops);
        if (map.Get("min") is not null || map.Get("max") is not null)
            return ReadZones(map, scope, ops);
        var keys = map.Pairs.AsValueEnumerable().Where(static p => p.Key.Text != "scope").ToArray();
        if (keys.Length != 1)
        {
            Diagnostics.Error(
                map.Range,
                "One condition a map, as `{ has: furious }`; several, all true, are a list: `[ { has: a }, { is: units.b } ]`."
            );
            return false;
        }
        var (key, value) = (keys[0].Key, keys[0].Value);
        switch (key.Text)
        {
            case "has":
                return Leaves(
                    value,
                    ops,
                    item =>
                        Resolve<TraitEntry>("has", item, LeftOutWhile) is { } trait
                            ? new ConditionOp(ConditionCode.Has, scope) { Trait = trait.Index, At = item.Range }
                            : null
                );
            case "is":
                return Leaves(
                    value,
                    ops,
                    item =>
                        Qualified("is", item, templates: false, LeftOutWhile) is var (section, index)
                            ? new ConditionOp(ConditionCode.Is, scope) { Entry = (section, index), At = item.Range }
                            : null
                );
            case "not":
                if (!ReadCondition(value, scope, ops))
                    return false;
                ops.Add(new ConditionOp(ConditionCode.Not, null) { At = key.Range });
                return true;
            case "any":
                if (value is not DataList { Items.Count: > 0 } any)
                {
                    Diagnostics.Error(
                        value.Range,
                        "`any` is a list of conditions, at least one: `any: [ { has: a }, { has: b } ]`."
                    );
                    return false;
                }
                var each = true;
                foreach (var item in any.Items)
                    each &= ReadCondition(item, scope, ops);
                ops.Add(new ConditionOp(ConditionCode.Any, null) { Count = any.Items.Count, At = key.Range });
                return each;
            case "held" or "recruited":
                // Planned in the data (items in slots, the camp's factions): the developer's to-do (decision 169).
                Diagnostics.NotImplemented(key.Range, $"while.when.{key.Text}", key.Text);
                return false;
            default:
                Diagnostics.Error(
                    key.Range,
                    $"`{key.Text}` isn't a condition: write `has`, `is`, `min`/`max`, `stat` with `at_least` or `below`, `not` or `any`."
                );
                return false;
        }
    }

    // An id or a list of ids, each one leaf; a list is true when any of them is.
    private bool Leaves(DataNode value, List<ConditionOp> ops, Func<DataNode, ConditionOp?> leaf)
    {
        IReadOnlyList<DataNode> items = value is DataList list ? list.Items : [value];
        if (items.Count == 0)
        {
            Diagnostics.Error(value.Range, "An empty list of ids: write at least one.");
            return false;
        }
        var all = true;
        foreach (var item in items)
        {
            if (leaf(item) is { } op)
                ops.Add(op);
            else
                all = false;
        }
        if (items.Count > 1)
            ops.Add(new ConditionOp(ConditionCode.Any, null) { Count = items.Count, At = value.Range });
        return all;
    }

    // `{ stat: hunger.value, below: 20, margin: 2 }` (decisions 202 and 207): the value as read, in the stat's unit.
    private bool ReadThreshold(DataMap map, WhileScope scope, List<ConditionOp> ops)
    {
        foreach (var (name, _) in map.Pairs)
        {
            if (name.Text is not ("stat" or "at_least" or "below" or "margin" or "scope"))
            {
                Diagnostics.Error(
                    name.Range,
                    $"A threshold has `stat`, `at_least` or `below`, and `margin`, not `{name.Text}`."
                );
                return false;
            }
        }
        var atLeast = map.Get("at_least");
        var below = map.Get("below");
        if ((atLeast is null) == (below is null))
        {
            Diagnostics.Error(
                map.Range,
                "A threshold has `at_least` or `below`, one of them: `{ stat: hunger.value, below: 20 }`."
            );
            return false;
        }
        if (map.Get("stat") is not DataValue { IsNull: false, Quoted: false } path)
        {
            Diagnostics.Error(map.Range, "A threshold names its `stat`: `{ stat: hunger.value, below: 20 }`.");
            return false;
        }
        if (StatPath(path, LeftOutWhile) is not var (stat, part))
            return false;
        if (part != StatPart.Value)
        {
            Diagnostics.Error(
                path.Range,
                "A threshold reads a stat's value: write its name, as `hunger`, with no `.decay`, `.min` or `.max`."
            );
            return false;
        }
        var bounds = new Bounds(-StatData.BoundWritten, StatData.BoundWritten, Exclusive: false);
        var code = atLeast is null ? ConditionCode.Below : ConditionCode.AtLeast;
        var bound = Number(atLeast is null ? "below" : "at_least", atLeast ?? below!, UnitKind.Decimal, bounds); // !: one is set
        long? margin = map.Get("margin") is { } m
            ? Number("margin", m, UnitKind.Decimal, new Bounds(0, StatData.BoundWritten, Exclusive: false))
            : 0;
        if (bound is not { } b || margin is not { } g)
            return false;
        ops.Add(new ConditionOp(code, scope) { Threshold = (stat, b, g), At = map.Range });
        return true;
    }

    // `{ min: satisfied, max: happy }`: a range of one gauge's zones, each bound optional; which
    // gauge they're of is checked once zones are linked to their gauges.
    private bool ReadZones(DataMap map, WhileScope scope, List<ConditionOp> ops)
    {
        foreach (var (name, _) in map.Pairs)
        {
            if (name.Text is not ("min" or "max" or "scope"))
            {
                Diagnostics.Error(name.Range, $"A range of zones has `min` and `max`, not `{name.Text}`.");
                return false;
            }
        }
        var min = map.Get("min") is { } low ? Resolve<TraitEntry>("min", low, LeftOutWhile) : null;
        var max = map.Get("max") is { } high ? Resolve<TraitEntry>("max", high, LeftOutWhile) : null;
        if ((map.Get("min") is not null && min is null) || (map.Get("max") is not null && max is null))
            return false;
        ops.Add(
            new ConditionOp(ConditionCode.Zones, scope) { Range = (min?.Index ?? -1, max?.Index ?? -1), At = map.Range }
        );
        return true;
    }

    // `self`, `type`, a section's scope word (`faction`), or a template with its section (`factions.goblin`).
    // Decisions 248, 270, 271 and 341: `on_<event>: [ effects ]`, each a one-key map of its verb and
    // fields. A zone's event is resolved once every zone is known (GameData.BindEvents); a game's
    // event names a declared one, else it's new and its effects aren't read.
    private void ReadHook(DataPair pair, TraitsData traits)
    {
        var name = pair.Key.Text[Hook.Prefix.Length..];
        if (!DataKeys.IsSnakeCase(name))
        {
            Diagnostics.Error(
                pair.Key.Range,
                $"`{pair.Key.Text}` names an event after `on_`, in snake_case: `on_enter_starving`."
            );
            return;
        }
        if (_inGrant)
        {
            Diagnostics.NotImplemented(
                pair.Key.Range,
                "a hook in a `while`'s grant",
                $"`{pair.Key.Text}` in a grant isn't implemented yet: a hook belongs to a trait, a block's or a named one (decision 270)"
            );
            return;
        }
        if (Hook.ZoneEvent(name) is null && !_events.AsValueEnumerable().Any(e => e.Name == name))
        {
            string[] known = [.. _events.AsValueEnumerable().Select(static e => $"{Hook.Prefix}{e.Name}")];
            var closest = Suggestions.Closest(pair.Key.Text, known);
            Diagnostics.NotImplemented(
                pair.Key.Range,
                pair.Key.Text,
                $"`{pair.Key.Text}` isn't implemented yet: no event `{name}` is declared (decision 342), so its effects aren't read{(closest is null ? "" : $"; did you mean `{closest}`?")}"
            );
            return;
        }
        var hook = new Hook(name, pair.Key.Range);
        traits.Hooks.Add(hook);
        if (pair.Value is DataValue { IsNull: true })
            return; // `on_enter_happy:` with nothing: a hook with no effect
        if (pair.Value is not DataList list)
        {
            Diagnostics.Error(
                pair.Value.Range,
                $"`{pair.Key.Text}` is a list of effects, run in order: `{pair.Key.Text}: [ add: {{ stat: happiness.value, amount: 5 }} ]`."
            );
            return;
        }
        foreach (var item in list.Items)
        {
            if (item is not DataMap { Pairs.Count: 1 } effect)
            {
                Diagnostics.Error(
                    item.Range,
                    "An effect is a map of one key, its verb: `add: { stat: happiness.value, amount: 5 }`."
                );
                continue;
            }
            var (verb, body) = effect.Pairs[0];
            if (ReadEffect(verb, body, verb.Range) is { } read) // its verb's place: a flow item has none of its own
                hook.Effects.Add(read);
        }
    }

    // Decision 341: the verb's form whose fields are written, `scope` and `chance` every effect's.
    private Effect? ReadEffect(DataValue verb, DataNode body, SourceRange at)
    {
        EffectShape[] forms = [.. _effects.AsValueEnumerable().Where(e => e.Verb == verb.Text)];
        if (forms.Length == 0)
        {
            string[] verbs = [.. _effects.AsValueEnumerable().Select(static e => e.Verb).Distinct()];
            var closest = Suggestions.Closest(verb.Text, verbs);
            Diagnostics.NotImplemented(
                verb.Range,
                verb.Text,
                $"`{verb.Text}` isn't implemented yet: no effect has that verb (decision 341){(closest is null ? "" : $"; did you mean `{closest}`?")}"
            );
            return null;
        }
        var map = body switch
        {
            DataMap written => written,
            DataValue { IsNull: true } => new DataMap(body.Range, []),
            _ => null,
        };
        if (map is null)
        {
            Diagnostics.Error(body.Range, $"`{verb.Text}` is a map of its fields: `{verb.Text}: {{ ... }}`.");
            return null;
        }
        var scope = WhileScope.Self;
        long chance = 100;
        var fields = new List<DataPair>();
        foreach (var pair in map.Pairs)
        {
            if (pair.Key.Text == EffectShape.Scope)
            {
                if (ReadScope(pair.Value) is not { } read)
                    return null; // said
                scope = read;
            }
            else if (pair.Key.Text == EffectShape.Chance)
            {
                if (
                    Number(EffectShape.Chance, pair.Value, UnitKind.Integer, new Bounds(0, 100, false))
                    is not { } percent
                )
                {
                    return null; // said
                }
                chance = percent;
            }
            else
            {
                fields.Add(pair);
            }
        }
        string[] keys = [.. fields.AsValueEnumerable().Select(static p => p.Key.Text)];
        EffectShape[] matching = [.. forms.AsValueEnumerable().Where(f => f.Matches(keys))];
        if (matching.Length != 1)
        {
            var listed = forms.AsValueEnumerable().Select(static f => f.Form).JoinToString(", ");
            Diagnostics.Error(
                map.Range,
                matching.Length == 0
                    ? $"`{verb.Text}: {{ {string.Join(", ", keys)} }}` is none of `{verb.Text}`'s forms (decision 341): {listed}."
                    : $"`{verb.Text}: {{ {string.Join(", ", keys)} }}` is more than one of `{verb.Text}`'s forms: {listed}."
            );
            return null;
        }
        return matching[0].Read(verb, new DataMap(map.Range, fields), this, scope, chance, at);
    }

    private WhileScope? ReadScope(DataNode node)
    {
        if (node is not DataValue { IsNull: false, Quoted: false } value)
        {
            Diagnostics.Error(
                node.Range,
                "A scope is a word: `self`, `type`, `faction`, or a template as `factions.goblin`."
            );
            return null;
        }
        switch (value.Text)
        {
            case "self":
                return WhileScope.Self;
            case "type":
                return WhileScope.Type;
            case "camp":
                Diagnostics.Error(value.Range, "There's no camp yet: `scope: camp` comes with it (decision 205).");
                return null;
        }
        foreach (var table in _ordered)
        {
            if (table.Shape.Scope == value.Text)
                return WhileScope.Relative(table.Shape.Type);
        }
        if (value.Text.Contains('.', StringComparison.Ordinal))
        {
            return Qualified("scope", value, templates: true, LeftOutWhile) is var (section, index)
                ? WhileScope.Named(section, index)
                : null;
        }
        var scopes = _ordered
            .AsValueEnumerable()
            .Select(static t => t.Shape.Scope)
            .Where(static w => w is not null)
            .Select(static w => w!) // !: the nulls are left out above
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] all = ["self", "type", .. scopes];
        var message =
            $"`{value.Text}` isn't a scope: write {string.Join(", ", all.AsValueEnumerable().Select(static w => $"`{w}`").ToArray())}, or a template as `factions.goblin` (decision 205).";
        if (Suggestions.Closest(value.Text, all) is { } closest)
            message = $"`{value.Text}` isn't a scope: did you mean `{closest}`?";
        Diagnostics.Error(value.Range, message);
        return null;
    }

    // `factions.goblin`: an entry named with its section (decisions 205 and 206). A template is an
    // entry of a chain: not a named trait, nor a gauge, nor a one-block section.
    private (Type Section, int Index)? Qualified(string name, DataNode node, bool templates, string leftOut)
    {
        if (
            node is not DataValue { IsNull: false, Quoted: false } value
            || value.Text.IndexOf('.', StringComparison.Ordinal) is not (> 0 and var dot)
        )
        {
            Diagnostics.Error(
                node.Range,
                $"`{name}` names an entry with its section: `factions.goblin` (decision 206)."
            );
            return null;
        }
        var (key, id) = (value.Text[..dot], value.Text[(dot + 1)..]);
        var table = _ordered.AsValueEnumerable().FirstOrDefault(t => t.Shape.Key == key && t.Shape.OfTemplates);
        if (table is null)
        {
            Diagnostics.Error(
                value.Range,
                $"`{key}` isn't a section of {(templates ? "templates" : "entries")} a chain holds: write `factions.goblin`, `units.grunt`."
            );
            return null;
        }
        if (table.TryIndex(id, out var index))
            return (table.Shape.Type, index);
        var message = $"`{id}` isn't in `{key}`";
        if (Suggestions.Closest(id, table.Keys) is { } closest)
            message += $": did you mean `{key}.{closest}`?";
        Unbound(value.Range, message + (message.EndsWith('?', StringComparison.Ordinal) ? "" : "."), leftOut); // decision 306: the section is code's, the entry data
        return null;
    }

    // `grants: { include: [berserk] }`, or a list of such blocks each with its receiver (decision
    // 212): `[ { scope: faction, modifiers: [...] }, { include: [busy] } ]`. Null when a receiver
    // was refused (reported): the rule is then left out.
    private List<WhileGrant>? ReadGrants(DataNode node)
    {
        IReadOnlyList<DataNode> items = node is DataList list ? list.Items : [node];
        if (items.Count == 0)
        {
            Diagnostics.Error(node.Range, "An empty list of grants: write at least one block.");
            return null;
        }
        var blocks = new List<WhileGrant>();
        var all = true;
        foreach (var item in items)
        {
            if (item is not DataMap map)
            {
                Diagnostics.Error(
                    item.Range,
                    "`grants` is a block, `{ include: [berserk] }`, or a list of them, each with an optional `scope`."
                );
                all = false;
                continue;
            }
            var receiver = map.Get("scope") is { } scope ? ReadScope(scope) : WhileScope.Self;
            var granted = new TraitsData();
            if (!ReadGrantBlock(map, granted) || receiver is null)
                all = false;
            else
                blocks.Add(new WhileGrant(receiver, granted));
        }
        return all ? blocks : null;
    }

    // One block: what can be gained in play (decision 154), beside its `scope`. False when an
    // include names no trait: the whole `while` doesn't bind (decision 306).
    private bool ReadGrantBlock(DataMap map, TraitsData granted)
    {
        var bound = true;
        foreach (var pair in map.Pairs)
        {
            switch (pair.Key.Text)
            {
                case "scope":
                    break;
                case "stacks":
                    // Decision 211: decided, read with templates in c1d.
                    Diagnostics.NotImplemented(
                        pair.Key.Range,
                        "while.grants.stacks",
                        "`stacks` is decided (decision 211) and not read yet"
                    );
                    break;
                case Include:
                    bound &= ReadIncludes(pair.Value, granted, LeftOutWhile);
                    break;
                case While:
                    Diagnostics.Error(
                        pair.Key.Range,
                        "A `while` in `grants`: write it in a named trait, and include that trait."
                    );
                    break;
                default:
                    // Decisions 154 and 318: a line trait's lines come and go with the grant.
                    if (_traitShapes.TryGetValue(pair.Key.Text, out var shape) && shape.Lines)
                    {
                        _inGrant = true;
                        bound &= shape.Read(pair, granted, this);
                        _inGrant = false;
                        NotInSim(shape, pair.Key); // a game's line trait: nothing applies it in play yet
                        break;
                    }
                    Diagnostics.Error(
                        pair.Key.Range,
                        $"`{pair.Key.Text}` can't be gained in play yet (decision 154): `grants` holds line traits (`modifiers`) and named traits (`include`)."
                    );
                    break;
            }
        }
        return bound;
    }

    // `include: [glutton, big_appetite]`: each a named trait, resolved now (the traits' keys are known).
    // One naming none doesn't bind (decision 306): `leftOut`, the entry alone in a block, the whole
    // `while` in a grant; false when one was.
    private bool ReadIncludes(DataNode node, TraitsData traits, string leftOut)
    {
        if (node is not DataList list)
        {
            Diagnostics.Error(node.Range, "`include` is a list of traits: `include: [ glutton ]`.");
            return true;
        }
        var bound = true;
        foreach (var item in list.Items)
        {
            if (Resolve<TraitEntry>(Include, item, leftOut) is not { } id)
            {
                bound &= item is not DataValue { IsNull: false }; // a wrong shape is an error, said
                continue;
            }
            if (traits.Includes.AsValueEnumerable().Any(included => included.Trait == id.Index))
            {
                Diagnostics.Error(item.Range, $"`{((DataValue)item).Text}` is included twice: once is enough.");
                continue;
            }
            traits.Includes.Add((id.Index, item.Range));
        }
        return bound;
    }

    /// <summary>A whole number of sim units in <paramref name="kind"/>, within <paramref name="bounds"/>; null when it isn't.</summary>
    public long? Number(string name, DataNode node, UnitKind kind, Bounds bounds)
    {
        if (Decimal(name, node) is not { } value)
            return null;
        if (!bounds.Holds(value))
        {
            Diagnostics.Error(node.Range, $"`{name}` is {Text(value)}: it's {bounds.Describe()}.");
            return null;
        }
        if (kind == UnitKind.TilesPerSecond && TicksPerSecond is null)
            return null; // `sim:` wrong and reported, or not read (the names-only load, which needs no duration)
        if (!DesignUnits.TryConvert(value, kind, TicksPerSecond ?? 1, out var sim))
        {
            Diagnostics.Error(
                node.Range,
                DesignUnits.Fits(value, kind, TicksPerSecond ?? 1)
                    ? $"`{name}` is {Text(value)}: write {DesignUnits.Describe(kind)}."
                    : $"`{name}` is {Text(value)}: that's past what the sim holds, {DesignUnits.Format(long.MaxValue, kind, TicksPerSecond ?? 1)} either way."
            );
            return null;
        }
        return sim;
    }

    /// <summary>A duration (<c>500ms</c>, <c>30s</c>, <c>5m</c>) as a whole number of ticks, at least one.</summary>
    public long? Duration(string name, DataNode node)
    {
        if (
            node is not DataValue { IsNull: false, Quoted: false } value
            || !DesignUnits.TryParseDuration(value.Text, out var seconds)
        )
        {
            Diagnostics.Error(node.Range, $"`{name}` is a duration: `500ms`, `30s`, `5m`.");
            return null;
        }
        if (TicksPerSecond is not { } tps)
            return null; // `sim:` wrong and reported, or not read (the names-only load, which needs no duration)
        if (!DesignUnits.TryToTicks(seconds, tps, out var ticks))
        {
            Diagnostics.Error(
                node.Range,
                DesignUnits.FitsInTicks(seconds, tps)
                    ? $"`{name}` is {value.Text}: at {tps} ticks per second that isn't a whole number of ticks."
                    : $"`{name}` is {value.Text}: that's past what the sim holds, {DesignUnits.Duration(long.MaxValue, tps)}."
            );
            return null;
        }
        if (ticks < 1)
        {
            Diagnostics.Error(node.Range, $"`{name}` is {value.Text}: a period is at least one tick (1/{tps}s).");
            return null;
        }
        return ticks;
    }

    /// <summary>True when <paramref name="text"/> reads as a number, <c>-1.5</c>, as every number field reads it.</summary>
    public static bool TryNumber(string text, out decimal number) =>
        decimal.TryParse(
            text,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out number
        );

    private decimal? Decimal(string name, DataNode node)
    {
        if (node is DataValue { IsNull: false, Quoted: false } value && TryNumber(value.Text, out var number))
            return number;

        Diagnostics.Error(
            node.Range,
            node is DataValue { Quoted: true }
                ? $"`{name}` is a number, not text: remove the quotes."
                : $"`{name}` is a number."
        );
        return null;
    }

    private static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The entry of <typeparamref name="TTarget"/>'s section an id names; reports one that isn't
    /// there: an error, or with <paramref name="leftOut"/> a warning that the item it's in is left
    /// out (decision 306).
    /// </summary>
    public Id<TTarget>? Resolve<TTarget>(string name, DataNode node, string? leftOut = null)
        where TTarget : struct, ISectionData<TTarget>
    {
        var table = (SectionTable<TTarget>)Table(typeof(TTarget));
        if (node is not DataValue { IsNull: false } value)
        {
            Diagnostics.Error(node.Range, $"`{name}` is an id in `{table.Shape.Key}`.");
            return null;
        }
        if (table.TryIndex(value.Text, out var index))
            return table.Ids[index];
        var message = $"`{value.Text}` isn't in `{table.Shape.Key}`";
        if (Suggestions.Closest(value.Text, table.Keys) is { } closest)
            message += $": did you mean `{closest}`?";
        message += message.EndsWith('?', StringComparison.Ordinal) ? "" : ".";
        if (leftOut is null)
            Diagnostics.Error(value.Range, message);
        else
            Unbound(value.Range, message, leftOut);
        return null;
    }

    /// <summary>
    /// The stats read so far with where each is written, and what's left out when one names none
    /// (decisions 281 and 306): resolved once every key is known (decision 304).
    /// </summary>
    public List<(Stat Stat, SourceRange At, string? LeftOut)> Stats { get; } = [];

    /// <summary>Keeps <paramref name="stat"/> to resolve once every trait's keys are numbered.</summary>
    /// <param name="leftOut">What's left out when it names no stat: <see cref="LeftOutWhile"/>, <c>This modifier</c>; null for an error.</param>
    public void Pending(Stat stat, SourceRange at, string? leftOut) => Stats.Add((stat, at, leftOut));

    /// <summary>What a condition's or a grant's name leading nowhere leaves out: the whole <c>while</c> (decision 306).</summary>
    public const string LeftOutWhile = "This `while`";

    /// <summary>
    /// Says that a name the data doesn't declare doesn't bind (decisions 281 and 306): a warning at
    /// it, the item it's in left out. <paramref name="message"/> ends with its period or question mark.
    /// </summary>
    public void Unbound(SourceRange at, string message, string leftOut) =>
        Diagnostics.Warning(at, $"{message} {leftOut} is left out (decision 281).");

    /// <summary>Records the current entry's <c>is</c>.</summary>
    public void Link(Type section, int index, SourceRange at)
    {
        if (_atEntry && _entry.Index >= 0)
            Links[_entry] = (section, index, at);
    }

    /// <summary>Records where a field of the current entry, or an id in it (<paramref name="key"/> ≥ 0), is written.</summary>
    public void Record(string member, int key, SourceRange at)
    {
        if (_atEntry && _entry.Index >= 0)
            Ranges[(_entry.Section, _entry.Index, member, key)] = at;
    }
}
