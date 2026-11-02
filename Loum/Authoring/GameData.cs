namespace Loum.Authoring;

/// <summary>
/// The game data, read and checked: every section's entries in their structs, by id, and the
/// looks kept apart for presenters (decision 72). Built once by <see cref="LoadFolder"/>, never
/// changed; data with errors never makes one (decision 69).
/// </summary>
public sealed class GameData
{
    private readonly IReadOnlyList<SectionTable> _ordered; // by key: what's reported comes in that order
    private readonly Dictionary<Type, SectionTable> _tables;
    private readonly Dictionary<Type, WordKeys> _wordKeys;
    private readonly Dictionary<(Type Section, int Index), (Type Section, int Index, SourceRange At)> _links;
    private readonly Dictionary<(Type Section, int Index), TraitsData> _traits;

    /// <summary>Loaded or baked data, whole: for the loader and <see cref="GameDataBuilder"/>.</summary>
    internal GameData(
        GameDefinition game,
        DataShapes shapes,
        IReadOnlyList<SectionTable> tables,
        Dictionary<Type, WordKeys> wordKeys,
        Dictionary<(Type, int), (Type, int, SourceRange)> links,
        Dictionary<(Type, int), TraitsData> traits,
        Looks looks,
        int ticksPerSecond
    )
    {
        Game = game;
        Words = shapes.Words;
        _ordered = tables;
        _tables = tables.AsValueEnumerable().ToDictionary(static table => table.Shape.Type);
        _wordKeys = wordKeys;
        _links = links;
        _traits = traits;
        Looks = looks;
        TicksPerSecond = ticksPerSecond;
    }

    /// <summary><c>sim.ticks_per_second</c> (decision 80): every duration and rate was converted with it.</summary>
    public int TicksPerSecond { get; }

    /// <summary>The game the data was loaded with: its components are registered in the sims made from it (decision 111).</summary>
    internal GameDefinition Game { get; }

    /// <summary>Every word, Loum's and the game's, in order of their keys.</summary>
    internal IReadOnlyList<WordShape> Words { get; }

    /// <summary>Every section, in order of their keys: what's reported, and what's baked, comes in that order.</summary>
    internal IReadOnlyList<SectionTable> Tables => _ordered;

    internal Looks Looks { get; }

    /// <summary>Where each entry's key is written, by section, in the order of the ids: for the handles' summaries (decision 129). Empty for baked data.</summary>
    internal IReadOnlyDictionary<Type, SourceRange[]> Places { get; private init; } =
        new Dictionary<Type, SourceRange[]>();

    /// <summary>
    /// Reads every <c>*.yaml</c> under <paramref name="folder"/> (decision 70) with the game's
    /// declarations, checks it, and returns the data, or null with the errors.
    /// </summary>
    /// <param name="game">The game's <c>LoumGame.Definition</c> (decision 111): its declarations, Loum adding its own, and its components.</param>
    /// <param name="assets">Our content's assets root (decision 102): an asset path is a file under it.</param>
    public static DataLoad LoadFolder(string folder, GameDefinition game, string assets)
    {
        var diagnostics = new Diagnostics();
        var all = Combined(game);
        return Read(DataSet.LoadFolder(folder, Layouts(all), diagnostics), game, all, assets, diagnostics);
    }

    /// <summary>Reads files given as text, as <see cref="LoadFolder"/> reads a folder.</summary>
    internal static DataLoad Load(IReadOnlyList<(string File, string Text)> files, GameDefinition game, string assets)
    {
        var diagnostics = new Diagnostics();
        var all = Combined(game);
        return Read(DataSet.Load(files, Layouts(all), diagnostics), game, all, assets, diagnostics);
    }

    /// <summary>The game's declarations with Loum's own: what the data is read, and built, with.</summary>
    internal static DataShapes Combined(GameDefinition game)
    {
        ArgumentNullException.ThrowIfNull(game);
        return DataShapes.Combine(LoumData.Shapes, game.Shapes);
    }

    private static SectionLayout[] Layouts(DataShapes shapes) =>
        [.. shapes.Sections.AsValueEnumerable().Select(static s => new SectionLayout(s.Key, s.Single))];

    private static DataLoad Read(
        DataSet set,
        GameDefinition game,
        DataShapes shapes,
        string assets,
        Diagnostics diagnostics
    )
    {
        var tables = new List<SectionTable>();
        foreach (var shape in shapes.Sections)
        {
            tables.Add(
                shape.CreateTable(
                    shape.Single
                        ? [shape.Key]
                        : [.. set.Entries(shape.Key).AsValueEnumerable().Select(static entry => entry.Id)]
                )
            );
        }

        var reader = new DataReader(diagnostics, tables, shapes.Words);
        var looks = new Looks(diagnostics, assets);

        // `sim:` first: every duration and rate converts through it (decision 80).
        var sim = (SectionTable<SimSettings>)reader.Table(typeof(SimSettings));
        var errors = diagnostics.Errors.Length;
        ReadSingle(sim, set, reader);
        if (diagnostics.Errors.Length == errors && set.Single(sim.Shape.Key) is not null)
            reader.TicksPerSecond = (int)sim.Entries[0].TicksPerSecond;

        foreach (var table in tables)
        {
            if (table == sim)
                continue;
            if (table.Shape.Single)
            {
                ReadSingle(table, set, reader);
                continue;
            }
            if (set.LookSchema(table.Shape.Key) is { } schema)
                looks.ReadSchema(table.Shape.Key, schema);
            var entries = set.Entries(table.Shape.Key);
            for (var i = 0; i < entries.Count; i++)
            {
                reader.BeginEntry(table.Shape.Type, i);
                looks.ReadEntry(table.Shape.Key, i, entries[i].Key, entries[i].Fields);
                table.Read(i, entries[i].Key, entries[i].Fields, reader);
            }
        }
        reader.BeginEntry(typeof(void), -1);

        var wordKeys = new Dictionary<Type, WordKeys>();
        foreach (var word in shapes.Words)
            wordKeys.Add(word.Type, word.NumberKeys(reader.TraitsOf(word)));
        foreach (var (stat, at) in reader.Stats)
            ResolveStat(stat, at, shapes, wordKeys, diagnostics);

        var data = new GameData(
            game,
            shapes,
            tables,
            wordKeys,
            reader.Links,
            reader.EntryTraits,
            looks,
            reader.TicksPerSecond ?? 0
        )
        {
            Places = tables
                .AsValueEnumerable()
                .Where(static table => !table.Shape.Single)
                .ToDictionary(
                    static table => table.Shape.Type,
                    table =>
                        set.Entries(table.Shape.Key)
                            .AsValueEnumerable()
                            .Select(static entry => entry.Key.Range)
                            .ToArray()
                ),
        };
        data.ReportCycles(diagnostics);
        // Decision 131: an entry whose handle can't be named is an error at its key, for `check` as for the bake.
        foreach (var table in tables)
        {
            if (!table.Shape.Single)
            {
                for (var i = 0; i < table.Keys.Count; i++)
                {
                    if (
                        DataKeys.IsSnakeCase(table.Keys[i])
                        && DataKeys.HandleRefusal(table.Shape.Key, table.Keys[i]) is { } refusal
                    )
                    {
                        diagnostics.Error(set.Entries(table.Shape.Key)[i].Key.Range, refusal);
                    }
                }
            }
        }
        // Decision 94: a game's checks see data whose every field and id was read; on data with
        // errors a required field may be missing, and a check would only add noise.
        if (!diagnostics.HasErrors)
        {
            foreach (var table in tables)
            {
                for (var i = 0; i < table.Keys.Count && !table.Shape.Single; i++)
                {
                    table.RunCheck(
                        i,
                        new DataCheck(
                            data,
                            reader.Ranges,
                            table,
                            i,
                            set.Entries(table.Shape.Key)[i].Key.Range,
                            diagnostics
                        )
                    );
                }
            }
        }

        return new DataLoad(diagnostics.HasErrors ? null : data, diagnostics);
    }

    // Decision 160: a stat's path names a key of a word of stats; anything else is an error at its line.
    private static void ResolveStat(
        Stat stat,
        SourceRange at,
        DataShapes shapes,
        Dictionary<Type, WordKeys> wordKeys,
        Diagnostics diagnostics
    )
    {
        var words = shapes.Words.AsValueEnumerable().Where(static w => w.Stats).ToArray();
        if (words.AsValueEnumerable().FirstOrDefault(w => w.Key == stat.Word) is not { } word)
        {
            var known = shapes.Words.AsValueEnumerable().Any(w => w.Key == stat.Word);
            var closest = Suggestions.Closest(stat.Word, words.AsValueEnumerable().Select(static w => w.Key).ToArray());
            diagnostics.Error(
                at,
                known
                    ? $"`{stat.Word}`'s keys aren't stats: `{stat}` names no stat."
                    : $"`{stat.Word}` isn't a word of stats{(closest is null ? "." : $": did you mean `{closest}`?")}"
            );
            return;
        }
        var names = wordKeys[word.Type].Names;
        for (var i = 0; i < names.Count; i++)
        {
            if (names[i] == stat.Key)
            {
                stat.Resolve(word, i);
                return;
            }
        }
        var suggestion = Suggestions.Closest(stat.Key, names);
        diagnostics.Error(
            at,
            $"`{stat}` isn't a {word.KeyedBy}{(suggestion is null ? $": no entry writes `{stat.Key}` under `{word.Key}`." : $": did you mean `{suggestion}`?")}"
        );
    }

    private static void ReadSingle(SectionTable table, DataSet set, DataReader reader)
    {
        reader.BeginEntry(typeof(void), -1); // a one-block section isn't an entry: nothing of it is recorded
        if (set.Single(table.Shape.Key) is { } block)
        {
            table.Read(0, new DataValue(block.Range, table.Shape.Key, quoted: false), block, reader);
            return;
        }
        var fields = table.Shape.Fields;
        var required = fields
            .AsValueEnumerable()
            .Where(static field => field.Required)
            .Select(static field => $"`{field.Name}`")
            .ToList();
        if (required.Count > 0)
        {
            reader.Diagnostics.Error(
                new SourceRange(set.FirstFile, 1, 1, 1, 1),
                $"No file writes `{table.Shape.Key}:`, which needs {string.Join(", ", required)}."
            );
        }
    }

    // An `is` chain that comes back to an entry would never end: each entry on it is an error.
    private void ReportCycles(Diagnostics diagnostics)
    {
        foreach (var table in _ordered)
        {
            for (var i = 0; i < table.Keys.Count; i++)
            {
                var path = new List<string> { table.Keys[i] };
                var at = (Section: table.Shape.Type, Index: i);
                for (var steps = 0; _links.TryGetValue(at, out var next) && steps <= _links.Count; steps++)
                {
                    at = (next.Section, next.Index);
                    path.Add(_tables[next.Section].Keys[next.Index]);
                    if (at != (table.Shape.Type, i))
                        continue;
                    diagnostics.Error(
                        _links[(table.Shape.Type, i)].At,
                        $"`{table.Keys[i]}` is in its own `is` chain: {string.Join(" → ", path)}."
                    );
                    break;
                }
            }
        }
    }

    /// <summary>The entries of <typeparamref name="T"/>'s section, in the order of their ids.</summary>
    public ReadOnlySpan<T> Entries<T>()
        where T : struct, ISectionData<T> => Table<T>().Entries;

    /// <summary>The ids of <typeparamref name="T"/>'s section, in the order of their entries: to list them (a menu), or go over a set in a fixed order.</summary>
    public ReadOnlySpan<Id<T>> Ids<T>()
        where T : struct, ISectionData<T> => Table<T>().Ids;

    /// <summary>An entry, by its id.</summary>
    /// <exception cref="InvalidOperationException">The id comes from another load of the data.</exception>
    public ref readonly T Entry<T>(Id<T> id)
        where T : struct, ISectionData<T> => ref Table<T>().Entries[Own(id)];

    /// <summary>The id of a handle's entry (decision 117): <c>data.Id(Factions.Goblin)</c>, in the baked content or a YAML load alike.</summary>
    /// <exception cref="InvalidOperationException">The data has no such entry: a hot reload removed it.</exception>
    public Id<T> Id<T>(EntryKey<T> key)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(key);
        return TryFind<T>(key.Key, out var id)
            ? id
            : throw new InvalidOperationException($"`{key.Handle}` expects `{key}`, which the data no longer has.");
    }

    /// <summary>The id of the entry keyed <paramref name="key"/>, where a person typed the key: a test, a benchmark (decision 105).</summary>
    /// <exception cref="InvalidOperationException">No entry of the section is keyed <paramref name="key"/>.</exception>
    public Id<T> Find<T>(string key)
        where T : struct, ISectionData<T> =>
        TryFind<T>(key, out var id)
            ? id
            : throw new InvalidOperationException($"No `{T.Shape.Key}` entry is keyed `{key}`.");

    /// <summary>The id of the entry keyed <paramref name="key"/>, for a choice made outside the data (a start, decision 105).</summary>
    public bool TryFind<T>(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Id<T>? id)
        where T : struct, ISectionData<T>
    {
        var table = Table<T>();
        id = table.TryIndex(key, out var index) ? table.Ids[index] : null;
        return id is not null;
    }

    /// <summary>An entry's id as the data writes it, for messages and presenters.</summary>
    /// <exception cref="InvalidOperationException">The id comes from another load of the data.</exception>
    public string Key<T>(Id<T> id)
        where T : struct, ISectionData<T> => Table<T>().Keys[Own(id)];

    /// <summary>A key of a keyed word as the data writes it (<c>hunger</c>).</summary>
    /// <exception cref="InvalidOperationException">The key comes from another load of the data.</exception>
    public string Key<T>(WordKey<T> key)
        where T : struct, IWordData<T> => WordKeysOf<T>().Names[Own(key)];

    /// <summary>Every key of a keyed word across the data, in ordinal order: <see cref="WordKey{T}"/> numbers them.</summary>
    public IReadOnlyList<string> Keys<T>()
        where T : struct, IWordData<T> => WordKeysOf<T>().Names;

    /// <summary>How many keys a keyed word has across the data: one entity each in a sim.</summary>
    internal int KeyCount(WordShape word) => _wordKeys[word.Type].Names.Count;

    /// <summary>A keyed word's keys, in ordinal order.</summary>
    internal IReadOnlyList<string> KeyNames(WordShape word) => _wordKeys[word.Type].Names;

    /// <summary>
    /// The canonical dump (decision 119): one line per value, ids as their keys, so two loads of
    /// the same content give the same text. The bake's check compares the dumps; it also shows,
    /// as plain text, everything the data holds once read.
    /// </summary>
    public string Dump()
    {
        var dump = new DataDump(this);
        foreach (var word in Words)
        {
            if (word.KeyedBy is not null)
            {
                dump.Line(
                    $"keys.{word.Key}",
                    KeyNames(word).AsValueEnumerable().Select(DataDump.Key).JoinToString(", ")
                );
            }
        }

        foreach (var table in _ordered)
        {
            for (var i = 0; i < table.Keys.Count; i++)
            {
                var path = table.Shape.Single ? table.Shape.Key : $"{table.Shape.Key}.{DataDump.Key(table.Keys[i])}";
                dump.Entry(path);
                table.Dump(i, path, dump);
                // By field, not as written: reordering a `look:` map changes nothing.
                var looks = Looks
                    .Of(table.Shape.Key, i)
                    .AsValueEnumerable()
                    .OrderBy(static look => look.Field, StringComparer.Ordinal);
                foreach (var look in looks)
                {
                    dump.Line(
                        $"{path}.look.{DataDump.Key(look.Field)}",
                        $"{Looks.Name(look.Type)} {ContentCode.Text(look.Value)}"
                    );
                }
            }
        }

        return dump.ToString();
    }

    // Keys are one object per key of one load (decision 106), as ids are.
    internal int Own<T>(WordKey<T> key)
        where T : struct, IWordData<T>
    {
        ArgumentNullException.ThrowIfNull(key);
        var keys = (WordKey<T>[])WordKeysOf<T>().Objects;
        return key.Index < keys.Length && ReferenceEquals(keys[key.Index], key)
            ? key.Index
            : throw new InvalidOperationException(
                $"This key of `{T.Shape.Key}` comes from another load of the data: take keys from the data you read."
            );
    }

    private WordKeys WordKeysOf<T>()
        where T : struct, IWordData<T> =>
        _wordKeys.TryGetValue(typeof(T), out var keys)
            ? keys
            : throw new InvalidOperationException(
                $"{typeof(T).Name} isn't among the words the data was loaded with: load with the LoumGame.Definition of its assembly."
            );

    /// <summary>A one-block section (<c>sim:</c>).</summary>
    public T Settings<T>()
        where T : struct, ISectionData<T> =>
        T.Shape.Single
            ? Table<T>().Entries[0]
            : throw new InvalidOperationException(
                $"`{T.Shape.Key}` has entries: read them with Entries<{typeof(T).Name}>()."
            );

    /// <summary>An entry and everything its <c>is</c> leads to, all the way up.</summary>
    public EntryChain Chain<T>(Id<T> id)
        where T : struct, ISectionData<T> => new(this, typeof(T), Own(id));

    // Ids are one object per entry of one load (decision 103): one kept from another load would
    // silently name another entry.
    internal int Own<T>(Id<T> id)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(id);
        var ids = Table<T>().Ids;
        return id.Index < ids.Length && ReferenceEquals(ids[id.Index], id)
            ? id.Index
            : throw new InvalidOperationException(
                $"This id of `{T.Shape.Key}` comes from another load of the data: take ids from the data you read."
            );
    }

    internal bool ChainContains(Type section, int index, Type target, int targetIndex)
    {
        var at = (section, index);
        for (var steps = 0; steps <= _links.Count; steps++)
        {
            if (at == (target, targetIndex))
                return true;
            if (!_links.TryGetValue(at, out var next))
                return false;
            at = (next.Section, next.Index);
        }
        return false; // a cycle, reported as an error
    }

    private SectionTable<T> Table<T>()
        where T : struct, ISectionData<T> =>
        _tables.TryGetValue(typeof(T), out var table)
            ? (SectionTable<T>)table
            : throw new InvalidOperationException(
                $"{typeof(T).Name} isn't among the sections the data was loaded with: load with the LoumGame.Definition of its assembly."
            );

    /// <summary>The entry an entry's <c>is</c> names, if it has one: its prefab's base.</summary>
    internal bool TryBase(Type section, int index, out (Type Section, int Index) @base)
    {
        var found = _links.TryGetValue((section, index), out var link);
        @base = (link.Section, link.Index);
        return found;
    }

    /// <summary>The words an entry writes under <c>traits:</c>, or null when it has none.</summary>
    internal TraitsData? TraitsOf(Type section, int index) => _traits.GetValueOrDefault((section, index));

    /// <summary>True when <paramref name="id"/> is this load's id of the entry at <paramref name="index"/> in <paramref name="section"/>.</summary>
    internal bool Owns(Type section, int index, object id) =>
        _tables.TryGetValue(section, out var table) && table.Owns(index, id);
}

/// <summary>An entry and the entries its <c>is</c> leads to, all the way up: what the entry "is".</summary>
public readonly struct EntryChain
{
    private readonly GameData _data;
    private readonly Type _section;
    private readonly int _index;

    internal EntryChain(GameData data, Type section, int index)
    {
        _data = data;
        _section = section;
        _index = index;
    }

    /// <summary>True when <paramref name="id"/> is the entry or on its chain (<c>goblin</c> is a <c>goblin</c> faction).</summary>
    public bool Contains<T>(Id<T> id)
        where T : struct, ISectionData<T> => _data.ChainContains(_section, _index, typeof(T), _data.Own(id));
}

/// <summary>What loading the data gave: the data, or null when there are errors; and every diagnostic.</summary>
public sealed class DataLoad
{
    internal DataLoad(GameData? data, Diagnostics diagnostics)
    {
        Data = data;
        Found = diagnostics;
        Diagnostics = diagnostics.Items;
    }

    /// <summary>The data; null when any error was reported.</summary>
    public GameData? Data { get; }

    /// <summary>Every error, warning and new, by file, line and column.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    internal Diagnostics Found { get; }
}

/// <summary>
/// What a game's <c>Check</c> reports with (decision 94): errors at the place of one of the entry's
/// fields, or of one id in an id map.
/// </summary>
public sealed class DataCheck
{
    private readonly IReadOnlyDictionary<(Type Section, int Index, string Member, int Key), SourceRange> _ranges;
    private readonly SectionTable _table;
    private readonly int _index;
    private readonly SourceRange _entry;
    private readonly Diagnostics _diagnostics;

    internal DataCheck(
        GameData data,
        IReadOnlyDictionary<(Type, int, string, int), SourceRange> ranges,
        SectionTable table,
        int index,
        SourceRange entry,
        Diagnostics diagnostics
    )
    {
        Data = data;
        _ranges = ranges;
        _table = table;
        _index = index;
        _entry = entry;
        _diagnostics = diagnostics;
    }

    /// <summary>Everything loaded, to check against.</summary>
    public GameData Data { get; }

    /// <summary>An error at a field of the entry: <c>check.Error(nameof(Recruits), "...")</c>.</summary>
    /// <exception cref="ArgumentException"><paramref name="member"/> isn't one of the entry's fields.</exception>
    public void Error(string member, string message) => _diagnostics.Error(At(member, -1), message);

    /// <summary>An error at one id of an id map field: <c>check.Error(nameof(Recruits), unit, "...")</c>.</summary>
    /// <exception cref="ArgumentException"><paramref name="member"/> isn't one of the entry's fields.</exception>
    /// <exception cref="ArgumentException">The field doesn't hold ids of <typeparamref name="T"/>.</exception>
    public void Error<T>(string member, Id<T> key, string message)
        where T : struct, ISectionData<T>
    {
        var field = Field(member);
        if (field.Target != typeof(T))
        {
            throw new ArgumentException(
                $"{_table.Shape.Type.Name}.{member} doesn't hold ids of {typeof(T).Name}: name the id it holds.",
                nameof(key)
            );
        }

        _diagnostics.Error(At(member, Data.Own(key)), message);
    }

    private FieldShape Field(string member) =>
        _table.Shape.Fields.AsValueEnumerable().FirstOrDefault(field => field.Member == member)
        ?? throw new ArgumentException(
            $"{_table.Shape.Type.Name} has no data field `{member}`: name one with nameof.",
            nameof(member)
        );

    private SourceRange At(string member, int key)
    {
        Field(member);
        return _ranges.TryGetValue((_table.Shape.Type, _index, member, key), out var at) ? at
            : _ranges.TryGetValue((_table.Shape.Type, _index, member, -1), out var field) ? field
            : _entry;
    }
}
