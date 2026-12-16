using System.Globalization;

namespace Loum.Authoring;

/// <summary>
/// The game data, read and checked: every section's entries in their structs, by id, and the
/// looks kept apart for presenters (decision 72). Built once by <see cref="LoadFolder"/>, never
/// changed; data with errors never makes one (decision 69).
/// </summary>
public sealed partial class GameData
{
    private readonly IReadOnlyList<SectionTable> _ordered; // by key: what's reported comes in that order
    private readonly Dictionary<Type, SectionTable> _tables;
    private readonly Dictionary<Type, TraitKeys> _traitKeys;
    private readonly Dictionary<(Type Section, int Index), (Type Section, int Index, SourceRange At)> _links;
    private readonly Dictionary<(Type Section, int Index), TraitsData> _traits;
    private readonly Dictionary<Type, TraitsData> _blocks; // each section's own block of traits (decision 285); looked up only (D2)
    private readonly Dictionary<(Type Section, int Index), TraitsData> _shared; // each entry's own shared block (decision 327); looked up only (D2)
    private readonly Dictionary<Type, TraitsData> _sharedBlocks; // each section's own shared block (decisions 285 and 327); looked up only (D2)
    private GaugeDef[] _gauges = []; // each stat split into zones, in the stats' order (decisions 286 and 304)
    private TraitKey<StatData>[] _gaugeKeys = []; // the same, as keys
    private readonly Dictionary<int, (int Gauge, int Zone)> _zoneOf = []; // each zone's trait's zone; looked up only (D2)

    // Decisions 310, 313 to 315 and 328: each template's averages, by its stat's key, with their
    // sources; looked up only (D2). Taken at load, once the lines are checked.
    private readonly Dictionary<(Type Section, int Index), List<AverageEntry>> _averages = [];

    // Decisions 272 and 331: what each type holds through `shared`; looked up only (D2). Taken at
    // load as the checks leave things out.
    private readonly Dictionary<(Type Section, int Index), TypeShared> _typeShared = [];

    /// <summary>Loaded or baked data, whole: for the loader and <see cref="GameDataBuilder"/>.</summary>
    internal GameData(
        GameDefinition game,
        DataShapes shapes,
        IReadOnlyList<SectionTable> tables,
        Dictionary<Type, TraitKeys> traitKeys,
        Dictionary<(Type, int), (Type, int, SourceRange)> links,
        Dictionary<(Type, int), TraitsData> traits,
        Dictionary<Type, TraitsData> blocks,
        Dictionary<(Type, int), TraitsData> shared,
        Dictionary<Type, TraitsData> sharedBlocks,
        Looks looks,
        int ticksPerSecond
    )
    {
        Game = game;
        TraitShapes = shapes.TraitShapes;
        Effects = shapes.Effects;
        Events = shapes.Events;
        _ordered = tables;
        _tables = tables.AsValueEnumerable().ToDictionary(static table => table.Shape.Type);
        _traitKeys = traitKeys;
        _links = links;
        _traits = traits;
        _blocks = blocks;
        _shared = shared;
        _sharedBlocks = sharedBlocks;
        Looks = looks;
        TicksPerSecond = ticksPerSecond;
        // Decision 502: a quota walks a unit's chain up its section, loaded or baked alike, once every link is known.
        foreach (var table in tables)
            table.LinkParents(links);
    }

    /// <summary><c>sim.ticks_per_second</c> (decision 80): every duration and rate was converted with it.</summary>
    public int TicksPerSecond { get; }

    /// <summary>The game the data was loaded with: its components are registered in the sims made from it (decision 111).</summary>
    internal GameDefinition Game { get; }

    /// <summary>Every trait, Loum's and the game's, in order of their keys.</summary>
    internal IReadOnlyList<TraitShape> TraitShapes { get; }

    /// <summary>Every effect's form, Loum's and the game's, by verb (decision 341).</summary>
    internal IReadOnlyList<EffectShape> Effects { get; }

    /// <summary>Every declared event, by name (decision 342): a hook's <see cref="HookKind.Declared"/> index is its place here.</summary>
    internal IReadOnlyList<HookEventShape> Events { get; }

    /// <summary>Every section, in order of their keys: what's reported, and what's baked, comes in that order.</summary>
    internal IReadOnlyList<SectionTable> Tables => _ordered;

    internal Looks Looks { get; }

    /// <summary>
    /// What a game's code names in Loum's sections, as this load read them: what the bake checks the game's committed
    /// trait components with (decision 511). Null for baked data.
    /// </summary>
    internal DataNames? Names { get; private init; }

    /// <summary>Where each entry's key is written, by section, in the order of the ids: for the handles' summaries (decision 129). Empty for baked data.</summary>
    internal IReadOnlyDictionary<Type, SourceRange[]> Places { get; private init; } =
        new Dictionary<Type, SourceRange[]>();

    /// <summary>
    /// The job layers (decision 513), <c>jobs.layers</c>, top first: a unit holds at most one job on each, the highest
    /// it holds active. Empty when the data declares none.
    /// </summary>
    public IReadOnlyList<string> JobLayers { get; internal init; } = [];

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

    /// <summary>
    /// The names a game's code takes from Loum's own sections (decision 511, amended by #327), read from
    /// <paramref name="folder"/> with no game: Loum's declarations alone, so a game's sections and traits are new and
    /// never read, <c>sim:</c> too (a stat's rates, unconverted, change no name); of each named trait's traits its
    /// <c>stats:</c> alone, so nothing else it writes (a scope, a template, an effect's verb, which may be the game's)
    /// is read either, its own keys, Loum's, read as a full load reads them. The one reader, every file merged and
    /// every zone split as a full load does them: an error it reports, a full load reports too.
    /// <see cref="NamesLoad.Names"/> is null when it reported one.
    /// </summary>
    internal static NamesLoad LoadNames(string folder)
    {
        var diagnostics = new Diagnostics();
        var shapes = DataShapes.Combine(LoumData.Shapes);
        var set = DataSet.LoadFolder(folder, Layouts(shapes), diagnostics);
        var tables = CreateTables(shapes, set);
        var reader = new DataReader(diagnostics, tables, shapes.TraitShapes, shapes.Effects, shapes.Events)
        {
            NamesOnly = true,
        };
        // No `sim:`: a stat's rates, unconverted, change no name.
        var traits = reader.Table(typeof(TraitEntry));
        var entries = set.Entries(traits.Shape.Key);
        for (var i = 0; i < entries.Count; i++)
        {
            reader.BeginEntry(traits.Shape.Type, i, entries[i].Shown);
            traits.Read(i, entries[i].Key, entries[i].Fields, entries[i].Shown, reader);
        }
        reader.BeginEntry(typeof(void), -1);
        var layers = set.SectionLayers(JobEntry.Section.Key) is { } written
            ? JobLayerKeys.Read(written.Key, written.Layers, diagnostics)
            : [];
        var stats = StatData.Trait.NumberKeys(reader.TraitsOf(StatData.Trait));
        return new NamesLoad(
            diagnostics.HasErrors ? null : DataNames.Read(tables, reader, stats, layers, JobLayerKeys.OfKinds(set)),
            diagnostics
        );
    }

    /// <summary>The game's declarations with Loum's own: what the data is read, and built, with.</summary>
    internal static DataShapes Combined(GameDefinition game)
    {
        ArgumentNullException.ThrowIfNull(game);
        return DataShapes.Combine(LoumData.Shapes, game.Shapes);
    }

    /// <summary>Each section's layout, as the files are merged with it (decision 70).</summary>
    internal static SectionLayout[] Layouts(DataShapes shapes) =>
        [.. shapes.Sections.AsValueEnumerable().Select(static s => new SectionLayout(s.Key, s.Single))];

    private static DataLoad Read(
        DataSet set,
        GameDefinition game,
        DataShapes shapes,
        string assets,
        Diagnostics diagnostics
    )
    {
        var tables = CreateTables(shapes, set);
        var reader = new DataReader(diagnostics, tables, shapes.TraitShapes, shapes.Effects, shapes.Events);
        var looks = new Looks(diagnostics, assets);
        var blocks = new Dictionary<Type, TraitsData>();
        var sharedBlocks = new Dictionary<Type, TraitsData>();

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
                reader.BeginEntry(table.Shape.Type, i, entries[i].Shown);
                looks.ReadEntry(table.Shape.Key, i, entries[i].Shown, entries[i].Key, entries[i].Fields);
                table.Read(i, entries[i].Key, entries[i].Fields, entries[i].Shown, reader);
            }
            if (set.SectionBlock(table.Shape.Key) is { } block)
                ReadBlock(table.Shape, block.Key, block.Traits, reader, blocks);
            if (set.SectionShared(table.Shape.Key) is { } shared)
                ReadSharedBlock(table.Shape, shared.Key, shared.Traits, reader, sharedBlocks);
        }
        var layers = set.SectionLayers(JobEntry.Section.Key) is { } written
            ? JobLayerKeys.Read(written.Key, written.Layers, diagnostics)
            : [];
        reader.BeginEntry(typeof(void), -1);

        var traitKeys = new Dictionary<Type, TraitKeys>();
        foreach (var trait in shapes.TraitShapes)
            traitKeys.Add(trait.Type, trait.NumberKeys(reader.TraitsOf(trait)));
        var names = DataNames.Read(tables, reader, traitKeys[typeof(StatData)], layers, JobLayerKeys.OfKinds(set));
        var declared = names.Declared();
        foreach (var (stat, at, leftOut) in reader.Stats)
            ResolveStat(stat, at, leftOut, traitKeys, declared, diagnostics);

        var data = new GameData(
            game,
            shapes,
            tables,
            traitKeys,
            reader.Links,
            reader.EntryTraits,
            blocks,
            reader.EntryShared,
            sharedBlocks,
            looks,
            reader.TicksPerSecond ?? 0
        )
        {
            Names = names,
            JobLayers = layers,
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
        data.Unbind();
        data.ReportCycles(diagnostics);
        data.CheckTraitNames(diagnostics);
        data.BindTunes(diagnostics);
        data.GuardLinkedReads(diagnostics);
        data.LinkZones(diagnostics.Error);
        data.BindEvents(diagnostics);
        data.ExpandIncludes(diagnostics.Error, diagnostics.Warning, diagnostics.NotImplemented);
        data.BindHooks(diagnostics);
        data.SettleStorages(diagnostics.Error); // decision 511: each named trait's storage, once its zones, includes and hooks are known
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
        // Decision 502: `any` is a quota's own key, so no entry of a section a quota names is keyed so.
        var quotas = shapes.QuotaSections();
        foreach (var table in tables)
        {
            if (quotas.Contains(table.Shape.Type) && table.TryIndex(DataReader.Any, out var entry))
            {
                diagnostics.Error(
                    set.Entries(table.Shape.Key)[entry].Key.Range,
                    $"`{DataReader.Any}` is a key of its own in a quota of `{table.Shape.Key}`, units of any entry on top of the named ones (decision 502): name the entry otherwise."
                );
            }
        }
        // Decision 304: a stat's handle nests by its trait, `Stats.Hunger.Value`; one that can't be named is an error at the stat.
        data.CheckStatHandles(diagnostics);
        // Decision 94: a game's checks see data whose every field and id was read; on data with
        // errors a required field may be missing, and a check would only add noise.
        if (!diagnostics.HasErrors)
            data.CheckZones(diagnostics.Error);
        if (!diagnostics.HasErrors)
        {
            foreach (var table in tables)
            {
                // A one-block section's check runs once, at its key, when a file writes it (#156): its fields'
                // places aren't kept, so what it says lands on the key.
                if (table.Shape.Single)
                {
                    if (set.SingleKey(table.Shape.Key) is { } at)
                        table.RunCheck(0, new DataCheck(data, reader.Ranges, table, 0, at.Range, diagnostics));
                    continue;
                }
                for (var i = 0; i < table.Keys.Count; i++)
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

    // Decisions 276 and 304: a stat is named by its trait and its own name, a key of `stats`;
    // anything else doesn't bind (decisions 281 and 306), a warning at its line with the stats its
    // trait declares, `leftOut` what it was in.
    private static void ResolveStat(
        Stat stat,
        SourceRange at,
        string? leftOut,
        Dictionary<Type, TraitKeys> traitKeys,
        HashSet<string> declaredStats,
        Diagnostics diagnostics
    )
    {
        var names = traitKeys[typeof(StatData)].Names;
        for (var i = 0; i < names.Count; i++)
        {
            if (names[i] == stat.Key && declaredStats.Contains(names[i]))
            {
                stat.Resolve(StatData.Trait, i);
                return;
            }
        }
        var dot = stat.Key.IndexOf('.', StringComparison.Ordinal);
        var trait = dot < 0 ? stat.Key : stat.Key[..dot];
        var declared = names
            .AsValueEnumerable()
            .Where(n => declaredStats.Contains(n) && n.StartsWith($"{trait}.", StringComparison.Ordinal))
            .ToArray();
        var listed = declared.AsValueEnumerable().Select(static n => $"`{n}`").JoinToString(", ");
        var rest = dot < 0 ? null : stat.Key[(dot + 1)..];
        var why =
            declared.Length == 0 ? $"`{trait}` declares no stat, under `{StatData.Trait.Key}:` (decision 304)."
            : rest is null ? $"a stat is named with its trait (decision 304): {listed}."
            : rest is "decay" or "min" or "max"
                ? $"a stat's part comes after its name (decision 304), `{declared[0]}.{rest}`."
            : Suggestions.Closest(stat.Key, declared) is { } suggestion ? $"did you mean `{suggestion}`?"
            : $"`{trait}` declares {listed}.";
        if (leftOut is null)
            diagnostics.Error(at, $"`{stat}` isn't a stat: {why}"); // a required field: nothing to fall back on (decision 306)
        else
            diagnostics.Warning(at, $"`{stat}` isn't a stat: {why} {leftOut} is left out (decision 281).");
    }

    // Each section's table, its entries' keys as the files write them; a one-block section's one key its own.
    private static List<SectionTable> CreateTables(DataShapes shapes, DataSet set)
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
        return tables;
    }

    // Decision 285: a section's own block, read as its entries' traits are. Decision 291: named traits
    // have none; nor has a section whose entries hold no traits, which nothing could hold.
    private static void ReadBlock(
        SectionShape section,
        DataValue key,
        DataNode traits,
        DataReader reader,
        Dictionary<Type, TraitsData> blocks
    )
    {
        if (!section.HoldsBlock)
        {
            reader.Diagnostics.Error(
                key.Range,
                section.Type == typeof(TraitEntry)
                    ? "A named trait has no section block (decision 291): write its traits in each one, or in a named trait they include."
                    : $"`{section.Key}`'s entries hold no traits, so `{section.Key}.{key.Text}` has nothing to give them (decision 285)."
            );
            return;
        }
        blocks.Add(section.Type, reader.ReadBlock(section.Type, traits, $"{section.Key}.{key.Text}"));
    }

    // Decisions 285 and 327: a section's own shared block, read as its entries' are, only where they
    // have a shared side.
    private static void ReadSharedBlock(
        SectionShape section,
        DataValue key,
        DataNode traits,
        DataReader reader,
        Dictionary<Type, TraitsData> blocks
    )
    {
        if (!section.HoldsShared)
        {
            reader.Diagnostics.Error(
                key.Range,
                $"`{section.Key}`'s entries have no shared side, so `{section.Key}.{key.Text}` has nothing to give them: their struct declares no `Shared` field (decision 327)."
            );
            return;
        }
        reader.BeginEntry(section.Type, -1, $"{section.Key}.{key.Text}");
        var block = new TraitsData();
        reader.ReadShared(traits, block);
        reader.BeginEntry(typeof(void), -1);
        blocks.Add(section.Type, block);
    }

    private static void ReadSingle(SectionTable table, DataSet set, DataReader reader)
    {
        reader.BeginEntry(typeof(void), -1); // a one-block section isn't an entry: nothing of it is recorded
        if (set.Single(table.Shape.Key) is { } block)
        {
            table.Read(0, new DataValue(block.Range, table.Shape.Key, quoted: false), block, table.Shape.Key, reader);
            return;
        }
        var fields = table.Shape.Fields;
        var required = fields
            .AsValueEnumerable()
            .Where(static field => field.Required)
            .Select(static field => $"`{field.Name}`")
            .ToList();
        // A file that can't be read may write it; one that writes it with the wrong shape has its error.
        if (required.Count > 0 && !set.Unreadable && !set.Writes(table.Shape.Key))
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

    // Decisions 283 and 297: a named trait's name is a key of every block (a tune), so it's never
    // a trait's, nor a key a block or a named trait reserves.
    private void CheckTraitNames(Diagnostics diagnostics)
    {
        var traits = _tables[typeof(TraitEntry)];
        var places = Places.GetValueOrDefault(typeof(TraitEntry));
        for (var t = 0; t < traits.Keys.Count; t++)
        {
            var name = traits.Keys[t];
            var at = places?[t] ?? default;
            if (TraitShape.Reserved(name) || name is "traits" or "is")
            {
                diagnostics.Error(
                    at,
                    $"`{name}` is a key of its own in a block of traits or a named trait: name the named trait otherwise (a level tunes a named trait by its name, decision 283)."
                );
            }
            else if (name.StartsWith(Hook.Prefix, StringComparison.Ordinal))
            {
                diagnostics.Error(
                    at,
                    $"`{name}` reads as a hook in a block of traits, `{Hook.Prefix}<event>` (decision 342): a level tunes a named trait by its name (decision 283), so name it otherwise."
                );
            }
            else if (TraitShapes.AsValueEnumerable().Any(w => w.Key == name))
            {
                diagnostics.Error(
                    at,
                    $"`{name}` is a trait declared in C#: a level tunes a named trait by its name (decision 283), so a named trait isn't named like one; name it otherwise."
                );
            }
        }
    }

    /// <summary>
    /// Binds each tune (decisions 283 and 304): a value of <c>stats</c> a level writes under a named
    /// trait's name other than its own tunes one of that trait's stats. The trait declares it, or the
    /// tune is an error; the level has the trait, through <c>include</c>, its own or a level above's, or
    /// the tune doesn't bind: left out, with a warning (decision 281), so a tune never adds a trait.
    /// Once every key is numbered, before the includes are expanded.
    /// </summary>
    internal void BindTunes(Diagnostics diagnostics)
    {
        var traitTable = _tables[typeof(TraitEntry)];
        var names = KeyNames(StatData.Trait);
        // A `shared` block tunes what it holds through its own includes, its section's block's too
        // (decision 288: the type's own stats); a block written for units, what its chain includes.
        IEnumerable<(Type Section, int Index, TraitsData Own, bool Shared)> blocks =
        [
            .. WrittenBlocks().AsValueEnumerable().Select(static b => (b.Section, b.Index, b.Own, false)),
            .. SharedBlocks().AsValueEnumerable().Select(static b => (b.Section, b.Index, b.Shared, true)),
        ];
        foreach (var (section, index, own, shared) in blocks)
        {
            if (own.Find<StatData>() is not { } stats)
                continue;
            var unbound = new List<int>();
            for (var k = 0; k < stats.Items.Length; k++)
            {
                var name = names[stats.Items[k].Key.Index];
                var traitName = TraitOfStat(name);
                if (section == typeof(TraitEntry) && traitTable.Keys[index] == traitName)
                    continue; // the trait's own stats
                var at = stats.ItemsWritten[k].At;
                // The reader keys a tune by a named trait it found: only the stat may be missing.
                if (
                    !traitTable.TryIndex(traitName, out var trait)
                    || Declared(trait, stats.Items[k].Key.Index) is not { } declared
                )
                {
                    var listed = names
                        .AsValueEnumerable()
                        .Where((n, key) => traitTable.TryIndex(traitName, out var t) && Declared(t, key) is not null)
                        .Select(static n => $"`{n}`")
                        .JoinToString(", ");
                    diagnostics.Warning(
                        at,
                        $"`{name}` has no stat to tune: `traits.{traitName}` declares {(listed.Length == 0 ? "none" : listed)}, under `{StatData.Trait.Key}:` (decision 304). This tune is left out (decision 281)."
                    );
                    unbound.Add(stats.Items[k].Key.Index); // decision 306: it names nothing
                    continue;
                }
                // Decision 286: a stat's zones are set on its bounds, so a tune leaves them be.
                var bounds = StatData.Bit(nameof(StatData.Min)) | StatData.Bit(nameof(StatData.Max));
                if (declared.Zones is not null && (stats.ItemsWritten[k].Written & bounds) != 0)
                {
                    diagnostics.Error(
                        at,
                        $"`{name}`'s zones are set on its bounds: a tune writes no `min` or `max` (decision 286)."
                    );
                    continue;
                }
                if (shared ? SharedIncludes(section, index).Contains(trait) : Has(section, index, trait))
                    continue;
                diagnostics.Warning(
                    at,
                    shared
                        ? $"`{traitName}` isn't included in this `shared` block: this tune of `{name}` doesn't bind (decision 283) and is left out (decision 281). Include `{traitName}` there: it's the type's own stat (decision 288)."
                        : $"`{traitName}` isn't included here, nor above: this tune of `{name}` doesn't bind (decision 283) and is left out (decision 281). Include `{traitName}` here, or tune it where it's included."
                );
                unbound.Add(stats.Items[k].Key.Index);
            }
            foreach (var key in unbound)
                stats.RemoveKey(key);
            if (unbound.Count > 0 && stats.Items.Length == 0)
                own.Remove<StatData>(); // nothing left: the level writes no stat
        }
    }

    // Decisions 131 and 304: each stat a named trait declares has a handle, nested by its trait:
    // one named like its trait (`Stats.Hunger.Hunger`, CS0542) or like a member every class has is an error at it.
    private void CheckStatHandles(Diagnostics diagnostics)
    {
        var traits = _tables[typeof(TraitEntry)];
        var names = KeyNames(StatData.Trait);
        for (var t = 0; t < traits.Keys.Count; t++)
        {
            if (OwnTraitsOf(typeof(TraitEntry), t)?.Find<StatData>() is not { } stats)
                continue;
            for (var k = 0; k < stats.Items.Length; k++)
            {
                var name = names[stats.Items[k].Key.Index];
                if (
                    TraitOfStat(name) == traits.Keys[t]
                    && name.Split('.').AsValueEnumerable().All(DataKeys.IsSnakeCase)
                    && DataKeys.HandleRefusal(StatData.Trait.Key, name, "stat") is { } refusal
                )
                {
                    diagnostics.Error(stats.ItemsWritten[k].At, refusal);
                }
            }
        }
    }

    /// <summary>
    /// Decision 280: a threshold on a linked stat, one a trait a <c>while</c> grants declares
    /// (decision 305), reads it only where that trait is proven held: in the trait's own block or
    /// one including it, under <c>has:</c> it (or a trait including it) as an item of the same
    /// condition's <c>all</c>, or in a block whose level includes it from the data. Elsewhere the
    /// <c>while</c> doesn't bind: left out, with a warning at the threshold (decision 281). Once
    /// every key is numbered, before the includes are expanded.
    /// </summary>
    internal void GuardLinkedReads(Diagnostics diagnostics)
    {
        var linked = LinkedTraits();
        if (linked.Count == 0)
            return;
        var traitTable = _tables[typeof(TraitEntry)];
        foreach (var (section, index, own) in WrittenBlocks())
        {
            own.Whiles.RemoveAll(rule =>
            {
                var guards = Guards(rule.When);
                foreach (var op in rule.When)
                {
                    if (op.Code is not (ConditionCode.AtLeast or ConditionCode.Below))
                        continue;
                    // A stat naming none, said already; another scope's, not evaluated yet (decision 242).
                    if (
                        op.Threshold.Stat is not { Shape: not null } stat
                        || op.Scope is { Kind: not WhileScope.ScopeKind.Self }
                    )
                    {
                        continue;
                    }
                    if (!traitTable.TryIndex(TraitOfStat(stat.Key), out var trait) || !linked.Contains(trait))
                        continue;
                    if (Proven(section, index, trait, guards))
                        continue;
                    var name = traitTable.Keys[trait];
                    diagnostics.Warning(
                        op.At,
                        $"`{stat}` is read where `{name}`, which a `while` grants, isn't proven held (decision 280): read it under `has: {name}` in the same condition, in `{name}`'s own block, or where the level includes it. This `while` is left out (decision 281)."
                    );
                    return true;
                }
                return false;
            });
        }
    }

    /// <summary>
    /// The named traits whose stats are linked (decision 305): those a <c>while</c> grants its
    /// subject, through what they include, that declare stats; in the traits' order.
    /// </summary>
    internal SortedSet<int> LinkedTraits()
    {
        var granted = new SortedSet<int>(); // D2: in the traits' order
        foreach (var block in OrderedBlocks())
        {
            foreach (var rule in block.Whiles)
            {
                foreach (var grant in rule.Grants)
                {
                    if (grant.Receiver.Kind != WhileScope.ScopeKind.Self)
                        continue;
                    foreach (var (trait, _) in grant.Traits.Includes)
                        Reach(trait, granted);
                }
            }
            AddedTo(block, granted);
        }
        granted.RemoveWhere(t => DeclaredStats(t).Count == 0);
        return granted;
    }

    /// <summary>A named trait's <c>stacks</c> cap (decision 264); null when it has none.</summary>
    internal long? TraitCap(int trait) => ((SectionTable<TraitEntry>)_tables[typeof(TraitEntry)]).Entries[trait].Stacks;

    /// <summary>The named traits effects can give a unit (decision 348), each with what it includes, in the traits' order.</summary>
    internal SortedSet<int> AddedInPlay()
    {
        var added = new SortedSet<int>();
        foreach (var block in OrderedBlocks())
            AddedTo(block, added);
        return added;
    }

    // Decision 348: the named traits a block's hooks add to their subject (`add: { traits }`,
    // unscoped), each with what it includes, as a `while`'s grants to its subject are: what the
    // block's holders can gain in play.
    private void AddedTo(TraitsData block, SortedSet<int> into)
    {
        foreach (var hook in block.Hooks)
        {
            foreach (var effect in hook.Effects)
            {
                if (effect is not { TraitsAdded: { } traits, Scope.Kind: WhileScope.ScopeKind.Self })
                    continue;
                foreach (var id in traits)
                    Reach(id.Index, into);
            }
        }
    }

    /// <summary>
    /// True when a named trait declares the stat keyed <paramref name="key"/> (decision 304): not a
    /// tune's key alone, which a tune of a stat no trait declares leaves among the keys (decision 306).
    /// </summary>
    internal bool Declares(int key) =>
        _tables[typeof(TraitEntry)].TryIndex(TraitOfStat(KeyNames(StatData.Trait)[key]), out var trait)
        && Declared(trait, key) is not null;

    /// <summary>The keys of the stats a named trait declares (decision 304), in the keys' order.</summary>
    internal List<int> DeclaredStats(int trait)
    {
        var keys = new List<int>();
        var name = _tables[typeof(TraitEntry)].Keys[trait];
        var names = KeyNames(StatData.Trait);
        foreach (var (key, _) in OwnTraitsOf(typeof(TraitEntry), trait)?.Find<StatData>()?.Items ?? [])
        {
            if (TraitOfStat(names[key.Index]) == name)
                keys.Add(key.Index);
        }
        return keys;
    }

    // Decision 280's proofs that a block's condition holds `trait`: the trait's own block or one
    // including it, a guard of the condition, or a level including it from the data.
    private bool Proven(Type section, int index, int trait, List<int> guards)
    {
        if (section == typeof(TraitEntry) && (index == trait || Has(section, index, trait)))
            return true;
        foreach (var guard in guards)
        {
            var reached = new SortedSet<int>();
            Reach(guard, reached);
            if (reached.Contains(trait))
                return true;
        }
        return section != typeof(TraitEntry) && Has(section, index, trait);
    }

    // The traits a condition's top level needs its subject to have: each `has:` on the subject that
    // is the condition, or an item of its `all`s, read from the postfix operations (decision 204).
    private static List<int> Guards(IReadOnlyList<ConditionOp> ops)
    {
        var children = new List<int>[ops.Count];
        var roots = new Stack<int>();
        for (var i = 0; i < ops.Count; i++)
        {
            children[i] = [];
            var take = ops[i].Code switch
            {
                ConditionCode.Not => 1,
                ConditionCode.All or ConditionCode.Any => ops[i].Count,
                _ => 0,
            };
            for (var c = 0; c < take && roots.Count > 0; c++)
                children[i].Insert(0, roots.Pop());
            roots.Push(i);
        }
        var guards = new List<int>();
        var todo = new Stack<int>(roots); // one root for a whole condition
        while (todo.Count > 0)
        {
            var at = todo.Pop();
            var op = ops[at];
            if (op.Code == ConditionCode.All)
            {
                foreach (var child in children[at])
                    todo.Push(child);
            }
            else if (
                op.Code == ConditionCode.Has
                && op.Trait >= 0
                && op.Scope is null or { Kind: WhileScope.ScopeKind.Self }
            )
            {
                guards.Add(op.Trait);
            }
        }
        return guards;
    }

    // Decisions 281 and 306: what names a stat that didn't resolve (said where it's written) is
    // left out: a section's or a trait's stat field left unset (a trait's no longer written, so its
    // chain's value applies), a block's modifier, a `while` whose threshold or grant names one, whole.
    private void Unbind()
    {
        foreach (var table in _ordered)
            table.Unbind();
        foreach (
            var block in OrderedBlocks()
                .AsValueEnumerable()
                .Concat(SharedBlocks().AsValueEnumerable().Select(static b => b.Shared))
        )
        {
            foreach (var shape in TraitShapes)
                shape.Unbind(block);
            block.Whiles.RemoveAll(rule =>
                rule.When.AsValueEnumerable().Any(static op => op.Threshold.Stat is { Shape: null })
                || rule.Grants.AsValueEnumerable()
                    .Any(g => TraitShapes.AsValueEnumerable().Any(shape => shape.HasUnbound(g.Traits)))
            );
            // A kept `while`'s grants: an optional stat field naming none left unset, as in a block.
            foreach (var rule in block.Whiles)
            {
                foreach (var grant in rule.Grants)
                {
                    foreach (var shape in TraitShapes)
                        shape.Unbind(grant.Traits);
                }
            }
            // Decision 306 for effects: one whose required stat names nothing goes, said where it's written.
            foreach (var hook in block.Hooks)
                hook.Effects.RemoveAll(static effect => effect.Unbind());
        }
    }

    /// <summary>
    /// Binds each hook's event once every zone is known (decisions 339 and 342): <c>enter_&lt;zone&gt;</c>
    /// and <c>exit_&lt;zone&gt;</c> a zone of the data, else a declared event. A hook naming no zone is
    /// new, left out; so is each effect of a form not run yet (decision 337). Before
    /// <see cref="ExpandIncludes"/>: what a hook left out would add is no source of a trait (its
    /// <see cref="CheckHolders"/>), as for the builder, which is given the hooks that are left.
    /// </summary>
    private void BindEvents(Diagnostics diagnostics)
    {
        var traits = _tables[typeof(TraitEntry)];
        string[] zones =
        [
            .. _gauges
                .AsValueEnumerable()
                .SelectMany(static g => g.ZoneTraits)
                .Select(z => traits.Keys[z])
                .Order(StringComparer.Ordinal),
        ];
        foreach (var (_, _, block, _) in HookBlocks())
        {
            block.Hooks.RemoveAll(hook => !Bind(hook));
            // Decision 337: what doesn't run is left out of every block, held or not.
            foreach (var hook in block.Hooks)
                hook.Effects.RemoveAll(effect => !Runs(effect));
        }

        bool Bind(Hook hook)
        {
            if (Hook.ZoneEvent(hook.Event) is var (enters, zone))
            {
                if (traits.TryIndex(zone, out var trait) && ZoneOf(trait, out _))
                {
                    hook.Key = new HookKey(enters ? HookKind.Enter : HookKind.Exit, trait);
                    return true;
                }
                var closest = Suggestions.Closest(zone, zones);
                diagnostics.NotImplemented(
                    hook.At,
                    $"{Hook.Prefix}{hook.Event}",
                    $"`{Hook.Prefix}{hook.Event}` isn't implemented yet: `{zone}` is no zone of the data (decision 339){(closest is null ? "" : $"; did you mean `{Hook.Prefix}{(enters ? Hook.Enter : Hook.Exit)}{closest}`?")}"
                );
                return false;
            }
            for (var e = 0; e < Events.Count; e++)
            {
                if (Events[e].Name == hook.Event)
                {
                    hook.Key = new HookKey(HookKind.Declared, e);
                    return true;
                }
            }
            return false; // the reader kept only declared events and zones' (DataReader.ReadHook)
        }

        bool Runs(Effect effect)
        {
            if (effect.Shape.Runs)
                return true;
            diagnostics.NotImplemented(
                effect.At,
                $"{effect.Shape.Form} ({EffectShape.Later})",
                $"{effect.Shape.Form} isn't implemented yet: it comes with {EffectShape.Later} (decision 337). This effect is left out"
            );
            return false;
        }
    }

    /// <summary>
    /// Judges each hook <see cref="CheckHolders"/> kept once every holder is known: a one-shot whose
    /// stat nothing it applies to can hold doesn't bind (decisions 281 and 338); what an <c>add</c>
    /// gives is checked as a grant's.
    /// </summary>
    private void BindHooks(Diagnostics diagnostics)
    {
        var anywhere = Gainable();
        var gains = Gains(anywhere);
        foreach (var (section, index, block, shared) in HookBlocks())
        {
            if (block.Hooks.Count == 0)
                continue;
            var holders = HooksHolders(section, index, shared, anywhere);
            if (holders.Count == 0)
                continue; // a named trait nothing holds yet: unused, not wrong, judged once something does
            var who = shared
                ? $"`{(index < 0 ? AllOf(section) : $"{KeyAt(section, index)} ({Shape(section).Key})")}`"
                : HoldersText(section, index);
            foreach (var hook in block.Hooks)
                hook.Effects.RemoveAll(effect => !Keep(effect, holders, who));
        }
        // Decisions 154, 250 and 346: what an `add` gives can be gained in play, as a grant's; a
        // `remove` takes what an effect's `add` gives or a type's `shared` includes.
        var added = new SortedSet<int>();
        foreach (var (_, _, block, _) in HookBlocks())
        {
            foreach (var hook in block.Hooks)
            {
                foreach (var effect in hook.Effects)
                {
                    if (effect.TraitsAdded is not { } gives)
                        continue;
                    foreach (var id in gives)
                    {
                        added.Add(id.Index);
                        CheckGranted(id.Index, effect.At, self: true, diagnostics.Error, effect: true);
                    }
                }
            }
        }
        foreach (var (_, _, block, _) in HookBlocks())
        {
            foreach (var hook in block.Hooks)
                hook.Effects.RemoveAll(effect => !Takes(effect));
        }

        // A `remove` of a zone's trait is refused: only its zone gives it (decision 180). One of a
        // trait nothing gives that a `remove` can take can never apply: said, and the effect left
        // out when none of its traits can be.
        bool Takes(Effect effect)
        {
            if (effect.TraitsRemoved is not { } takes)
                return true;
            var never = new List<string>();
            foreach (var id in takes)
            {
                var key = KeyAt(typeof(TraitEntry), id.Index);
                if (ZoneOf(id.Index, out var zone))
                {
                    diagnostics.Error(
                        effect.At,
                        $"`{key}` is a zone of `{GaugeKey(zone.Gauge)}`: a unit has its trait only while in that zone (decision 180), so an effect can't remove it."
                    );
                }
                else if (!added.Contains(id.Index) && !IncludedInShared(id.Index))
                {
                    never.Add($"`{key}`");
                }
            }
            if (never.Count == 0)
                return true;
            var all = never.Count == takes.Count;
            diagnostics.Warning(
                effect.At,
                $"`{effect.Text(this)}`: nothing gives {string.Join(", ", never)} that a `remove` can take, an effect's `add` or a type's `shared` include (decisions 250 and 346): {(never.Count == 1 ? "it" : "they")} can never apply. {(all ? "This effect is left out (decision 281)." : "The rest is kept.")}"
            );
            return !all;
        }

        bool Keep(Effect effect, List<Holder> holders, string who)
        {
            if (
                effect.StatNamed is not { } stat
                || holders.AsValueEnumerable().Any(h => CanWrite(h, effect.Scope, stat, gains, anywhere))
            )
            {
                return true;
            }
            diagnostics.Warning(
                effect.At,
                $"`{effect.Text(this)}`: `{stat}` is on nothing it applies to {who}: it can never apply (decisions 307 and 338). This effect is left out (decision 281)."
            );
            return false;
        }
    }

    // Decisions 343 and 345: a named trait's hooks that can never fire, left out: a zone's own when
    // no unit can hold its stat, and one on entering a zone its trait comes with only through
    // `while`s needing the zone, granted after the zone's hooks ran. Judged in each of
    // CheckHolders' turns, since what such a hook would add is gained no more: true when one that
    // adds traits went, so what can be gained is taken again.
    private bool LeaveOutDeafHooks(
        SortedSet<int> anywhere,
        Dictionary<int, HashSet<(Type Section, int Index)>> gains,
        Action<SourceRange, string> unbound
    )
    {
        var adds = false;
        foreach (var (section, index, block, shared) in HookBlocks())
        {
            if (shared || section != typeof(TraitEntry) || block.Hooks.Count == 0)
                continue;
            if (OnlyTypesHold(index, anywhere, gains) is { Count: > 0 } types)
            {
                foreach (var hook in block.Hooks)
                {
                    unbound(
                        hook.At,
                        $"`{Hook.Prefix}{hook.Event}`: no unit holds `{GaugeStat(_zoneOf[index].Gauge).Key}`, and a zone's own hooks fire on units only (decision 343): it can never fire. Write it in the `shared` block of {string.Join(" or ", types)}. This hook is left out (decision 281)."
                    );
                    adds |= Adds(hook);
                }
                block.Hooks.Clear();
                continue;
            }
            block.Hooks.RemoveAll(hook => !Hears(hook, index));
        }
        return adds;

        bool Hears(Hook hook, int trait)
        {
            if (
                hook.Key is not { Kind: HookKind.Enter } key
                || OnlyGrantedIn(trait, key.Index) is not { Count: > 0 } where
            )
            {
                return true;
            }
            var zone = KeyAt(typeof(TraitEntry), key.Index);
            unbound(
                hook.At,
                $"`{Hook.Prefix}{hook.Event}`: `{KeyAt(typeof(TraitEntry), trait)}` comes only from `while`s needing `{zone}`, granted after the zone's hooks (decision 345): it can never fire. Write it beside the `while`, in {string.Join(" or ", where)}, or in the zone `{zone}`. This hook is left out (decision 281)."
            );
            adds |= Adds(hook);
            return false;
        }

        static bool Adds(Hook hook) =>
            hook
                .Effects.AsValueEnumerable()
                .Any(static effect => effect.TraitsAdded is not null || effect is Effect<AddModifier>);
    }

    /// <summary>For built data: each zone hook names a zone (decision 339), as the loader's resolving makes sure.</summary>
    /// <exception cref="InvalidOperationException">One names a trait that is no zone.</exception>
    internal void CheckBuiltHooks()
    {
        foreach (var (_, _, block, _) in HookBlocks())
        {
            foreach (var hook in block.Hooks)
            {
                if (hook.Key is { Kind: HookKind.Enter or HookKind.Exit } key && !ZoneOf(key.Index, out _))
                {
                    throw new InvalidOperationException(
                        $"`{Hook.Prefix}{hook.Event}`: `{KeyAt(typeof(TraitEntry), key.Index)}` is no zone (decision 339)."
                    );
                }
            }
        }
    }

    // Every block that may hold hooks, with whether it's a type's `shared` one: the blocks written
    // for units and named traits, then the `shared` ones (decision 271).
    internal List<(Type Section, int Index, TraitsData Block, bool Shared)> HookBlocks() =>
        [
            .. WrittenBlocks().AsValueEnumerable().Select(static b => (b.Section, b.Index, b.Own, false)),
            .. SharedBlocks().AsValueEnumerable().Select(static b => (b.Section, b.Index, b.Shared, true)),
        ];

    // Decision 345: the blocks whose `while`s give the named trait to a unit, as a message names
    // them, when each of those needs the zone and nothing else gives it (a chain's include, a
    // zone's, a type's `shared`, another block's hook adding it): its hooks on entering the zone can
    // never fire, the grant coming after them. Empty otherwise.
    private List<string> OnlyGrantedIn(int trait, int zone)
    {
        if (TypeHeld(trait) || Holders(typeof(TraitEntry), trait, []).Count > 0 || AddedElsewhere(trait))
            return [];
        foreach (var gauge in _gauges)
        {
            foreach (var each in gauge.ZoneTraits)
            {
                var reach = new SortedSet<int>();
                Reach(each, reach);
                if (reach.Contains(trait))
                    return []; // a zone's include follows its zone (decision 339)
            }
        }
        var where = new List<string>();
        foreach (var (section, index, own) in WrittenBlocks())
        {
            foreach (var rule in own.Whiles)
            {
                var gives = new SortedSet<int>();
                foreach (var granted in GrantedTraits(rule))
                    Reach(granted, gives);
                if (!gives.Contains(trait))
                    continue;
                if (!WhileRule.Evaluated(rule) || !Needs(rule.When, zone))
                    return [];
                var name = $"`{(index < 0 ? AllOf(section) : $"{KeyAt(section, index)} ({Shape(section).Key})")}`";
                if (!where.Contains(name))
                    where.Add(name);
            }
        }
        return where;
    }

    // Decision 348: a hook's `add` gives the trait until an effect takes it, so a unit may hold it
    // before it enters a zone. Any block's but the trait's own, whose hooks need it held already.
    private bool AddedElsewhere(int trait)
    {
        foreach (var (section, index, block, _) in HookBlocks())
        {
            if (section == typeof(TraitEntry) && index == trait)
                continue;
            foreach (var hook in block.Hooks)
            {
                foreach (var effect in hook.Effects)
                {
                    if (effect.TraitsAdded is not { } gives)
                        continue;
                    var reach = new SortedSet<int>();
                    foreach (var id in gives)
                        Reach(id.Index, reach);
                    if (reach.Contains(trait))
                        return true;
                }
            }
        }
        return false;
    }

    // True when the condition holds only while its subject is in the zone: `has: <zone>` on
    // itself, alone or in an `all` (each of an `any`'s needing it), never through `not`.
    private static bool Needs(IReadOnlyList<ConditionOp> when, int zone)
    {
        var needs = new Stack<bool>();
        foreach (var op in when)
        {
            if (op.IsLeaf)
            {
                needs.Push(
                    op is { Code: ConditionCode.Has, Scope.Kind: WhileScope.ScopeKind.Self } && op.Trait == zone
                );
                continue;
            }
            var count = op.Code == ConditionCode.Not ? 1 : op.Count;
            bool every = true,
                some = false;
            for (var i = 0; i < count; i++)
            {
                var one = needs.Pop();
                every &= one;
                some |= one;
            }
            needs.Push(op.Code == ConditionCode.All ? some : op.Code == ConditionCode.Any && every);
        }
        return needs.Count == 1 && needs.Pop();
    }

    // Decision 343: a zone's own hooks fire on units only. The types owning the zone's stat, as a
    // message names them, when no unit can hold it, so its hooks can never fire; empty when a unit
    // can, when nothing holds the stat (a trait nothing includes: unused, not wrong), or for no zone.
    private List<string> OnlyTypesHold(
        int zone,
        SortedSet<int> anywhere,
        Dictionary<int, HashSet<(Type Section, int Index)>> gains
    )
    {
        if (!ZoneOf(zone, out var at))
            return [];
        var stat = GaugeStat(at.Gauge);
        if (Holders(typeof(TraitEntry), zone, anywhere).AsValueEnumerable().Any(h => HoldsStat(h, stat, gains)))
            return [];
        var types = new List<string>();
        foreach (var table in _ordered) // D2: the data's order
        {
            for (var i = 0; i < table.Keys.Count; i++)
            {
                if (OwnsStat((table.Shape.Type, i), stat.Index))
                    types.Add($"`{table.Keys[i]} ({table.Shape.Key})`");
            }
        }
        return types;
    }

    // Whose a block's hooks fire on (decision 271): a `shared` block's, its type (each of its
    // section's for a section's own); another's, each unit holding it, and for a named trait each
    // type holding it through `shared` too (decision 331).
    private List<Holder> HooksHolders(Type section, int index, bool shared, SortedSet<int> anywhere)
    {
        if (shared)
        {
            return index >= 0
                ? [new Holder((section, index), [], Type: true)]
                :
                [
                    .. ValueEnumerable
                        .Range(0, _tables[section].Keys.Count)
                        .Select(i => new Holder((section, i), [], Type: true)),
                ];
        }
        List<Holder> holders = [.. Holders(section, index, anywhere)];
        if (section == typeof(TraitEntry))
            holders.AddRange(TypeHolders(index));
        return holders;
    }

    // Decision 338: a one-shot reaches its stat: a unit's own, unscoped; else at the template its
    // scope names, the template's own stat or a unit below holding it.
    private bool CanWrite(
        Holder holder,
        WhileScope scope,
        Stat stat,
        Dictionary<int, HashSet<(Type Section, int Index)>> gains,
        SortedSet<int> anywhere
    ) =>
        scope.Kind == WhileScope.ScopeKind.Self && !holder.Type
            ? HoldsStat(holder, stat, gains)
            : TemplateAt(holder, scope) is { } template
                && Reaches(new Holder(template, [], Type: true), stat, gains, anywhere);

    // Every block holding `while`s: those written for units, then the `shared` ones (decision 287).
    private List<TraitsData> WhileBlocks() =>
        [.. OrderedBlocks(), .. SharedBlocks().AsValueEnumerable().Select(static b => b.Shared)];

    /// <summary>A stat's trait, by the stat's key (decision 304): <c>hunger</c> for <c>hunger.value</c>.</summary>
    internal static string TraitOfStat(string key)
    {
        var dot = key.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? key : key[..dot];
    }

    // A stat a named trait declares in its own block (decision 304), as written there; null when it doesn't.
    private StatData? Declared(int trait, int key)
    {
        if (_traits.GetValueOrDefault((typeof(TraitEntry), trait))?.Find<StatData>() is not { } stats)
            return null;
        var name = _tables[typeof(TraitEntry)].Keys[trait];
        foreach (var (k, stat) in stats.Items)
        {
            if (k.Index == key && TraitOfStat(KeyNames(StatData.Trait)[key]) == name)
                return stat;
        }
        return null;
    }

    // Decision 283: a level has a named trait through `include`, its own or a level above's. Above
    // an entry: its `is` chain, with each level's section's block (decision 285), which sits above
    // its entries. A section's block: its own includes, or above every entry holding it. A named
    // trait: its own includes.
    private bool Has(Type section, int index, int trait)
    {
        if (section == typeof(TraitEntry))
            return Reaches(OwnTraitsOf(section, index)?.Includes ?? [], trait);
        if (index >= 0)
            return Above(section, index, trait);
        if (Reaches(BlockOf(section)?.Includes ?? [], trait))
            return true;
        var table = _tables[section];
        for (var i = 0; i < table.Keys.Count; i++)
        {
            if (
                HoldsBlockItself(section, i)
                && !(_links.TryGetValue((section, i), out var link) && Above(link.Section, link.Index, trait))
            )
            {
                return false;
            }
        }
        return table.Keys.Count > 0;
    }

    // An entry or a level above it includes the trait, or its section's block does.
    private bool Above(Type section, int index, int trait)
    {
        (Type Section, int Index)? at = (section, index);
        for (var steps = 0; at is { } level && steps <= _links.Count; steps++) // an `is` cycle, reported, ends
        {
            if (
                Reaches(OwnTraitsOf(level.Section, level.Index)?.Includes ?? [], trait)
                || Reaches(BlockOf(level.Section)?.Includes ?? [], trait)
            )
            {
                return true;
            }
            at = _links.TryGetValue(level, out var link) ? (link.Section, link.Index) : null;
        }
        return false;
    }

    // True when these includes reach the trait, through theirs.
    private bool Reaches(List<(int Trait, SourceRange At)> includes, int trait)
    {
        var reached = new SortedSet<int>();
        foreach (var (included, _) in includes)
            Reach(included, reached);
        return reached.Contains(trait);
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

    /// <summary>The id of the entry a value points at (decision 394).</summary>
    /// <exception cref="ArgumentException">It points at nothing, or at a place this data's section doesn't have.</exception>
    public Id<T> IdOf<T>(Ref<T> entry)
        where T : struct, ISectionData<T>
    {
        var ids = Table<T>().Ids;
        return (uint)entry.Index < (uint)ids.Length
            ? ids[entry.Index]
            : throw new ArgumentException(
                entry.IsNone
                    ? $"This Ref<{typeof(T).Name}> points at nothing: test IsNone first."
                    : $"This Ref<{typeof(T).Name}> points past `{T.Shape.Key}`'s {ids.Length} entries: it comes from other data.",
                nameof(entry)
            );
    }

    /// <summary>The key of a keyed trait a value points at (decision 394).</summary>
    /// <exception cref="ArgumentException">It points at nothing, or at a place this data's keys don't have.</exception>
    public TraitKey<T> KeyOf<T>(Ref<T> key)
        where T : struct, ITraitData<T>
    {
        var keys = (TraitKey<T>[])TraitKeysOf<T>().Objects;
        return (uint)key.Index < (uint)keys.Length
            ? keys[key.Index]
            : throw new ArgumentException(
                key.IsNone
                    ? $"This Ref<{typeof(T).Name}> points at nothing: test IsNone first."
                    : $"This Ref<{typeof(T).Name}> points past `{T.Shape.Key}`'s {keys.Length} keys: it comes from other data.",
                nameof(key)
            );
    }

    /// <summary>The gauge of a stat with zones, as a value holds it (decision 398).</summary>
    /// <exception cref="ArgumentException">The stat has no zones: it's no gauge.</exception>
    public GaugeRef GaugeRefOf(TraitKey<StatData> stat)
    {
        ArgumentNullException.ThrowIfNull(stat);
        var gauge = GaugeOf(stat);
        return gauge >= 0
            ? new GaugeRef(gauge)
            : throw new ArgumentException($"`{Key(stat)}` has no zones: it's no gauge.", nameof(stat));
    }

    /// <summary>A zone of a stat, by its trait, as a value holds it (decision 398): <c>data.ZoneRefOf(hunger, data.Id(NamedTraits.Starving))</c>.</summary>
    /// <exception cref="ArgumentException">The stat has no zones, or <paramref name="zone"/> isn't one of them.</exception>
    public ZoneRef ZoneRefOf(TraitKey<StatData> stat, Id<TraitEntry> zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var zones = GaugeZones(GaugeRefOf(stat).Index);
        var name = Key(zone);
        for (var z = 0; z < zones.Length; z++)
        {
            if (zones[z].Name == name)
                return new ZoneRef(z);
        }
        throw new ArgumentException($"`{Key(stat)}` has no zone `{name}`.", nameof(zone));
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

    /// <summary>A key of a keyed trait as the data writes it (<c>hunger</c>).</summary>
    /// <exception cref="InvalidOperationException">The key comes from another load of the data.</exception>
    public string Key<T>(TraitKey<T> key)
        where T : struct, ITraitData<T> => TraitKeysOf<T>().Names[Own(key)];

    /// <summary>Every key of a keyed trait across the data, in ordinal order: <see cref="TraitKey{T}"/> numbers them.</summary>
    public IReadOnlyList<string> Keys<T>()
        where T : struct, ITraitData<T> => TraitKeysOf<T>().Names;

    /// <summary>How many keys a keyed trait has across the data: one entity each in a sim.</summary>
    internal int KeyCount(TraitShape trait) => _traitKeys[trait.Type].Names.Count;

    /// <summary>A keyed trait's keys, in ordinal order.</summary>
    internal IReadOnlyList<string> KeyNames(TraitShape trait) => _traitKeys[trait.Type].Names;

    /// <summary>
    /// The canonical dump (decision 119): one line per value, ids as their keys, so two loads of
    /// the same content give the same text. The bake's check compares the dumps; it also shows,
    /// as plain text, everything the data holds once read.
    /// </summary>
    public string Dump()
    {
        var dump = new DataDump(this, design: false); // decision 116: the bake compares exact integers
        foreach (var shape in TraitShapes)
        {
            if (shape.KeyedBy is not null)
            {
                dump.Line(
                    $"keys.{shape.Key}",
                    KeyNames(shape).AsValueEnumerable().Select(DataDump.Key).JoinToString(", ")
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
                        $"{path}.look.{look.Field.Split('.').AsValueEnumerable().Select(DataDump.Key).JoinToString('.')}", // a block's path (decision 518)
                        $"{Looks.Name(look.Type)} {ContentCode.Text(look.Value)}"
                    );
                }
            }
            // Decision 285: the section's own block, marked so no entry's key can be it.
            if (BlockOf(table.Shape.Type) is { } block)
            {
                var path = $"{table.Shape.Key}[{DataSet.Block}]";
                dump.Entry(path);
                dump.Traits(block, path);
            }
            // Decision 327: its own shared block, marked the same way.
            if (SharedBlockOf(table.Shape.Type) is { } shared)
            {
                var path = $"{table.Shape.Key}[{DataSet.Shared}]";
                dump.Entry(path);
                dump.Traits(shared, path);
            }
        }

        return dump.ToString();
    }

    // Keys are one object per key of one load (decision 106), as ids are.
    internal int Own<T>(TraitKey<T> key)
        where T : struct, ITraitData<T>
    {
        ArgumentNullException.ThrowIfNull(key);
        var keys = (TraitKey<T>[])TraitKeysOf<T>().Objects;
        return key.Index < keys.Length && ReferenceEquals(keys[key.Index], key)
            ? key.Index
            : throw new InvalidOperationException(
                $"This key of `{T.Shape.Key}` comes from another load of the data: take keys from the data you read."
            );
    }

    private TraitKeys TraitKeysOf<T>()
        where T : struct, ITraitData<T> =>
        _traitKeys.TryGetValue(typeof(T), out var keys)
            ? keys
            : throw new InvalidOperationException(
                $"{typeof(T).Name} isn't among the traits the data was loaded with: load with the LoumGame.Definition of its assembly."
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

    /// <summary>The shape of the section read into <paramref name="section"/>.</summary>
    internal SectionShape Shape(Type section) => _tables[section].Shape;

    /// <summary>The key of the entry at <paramref name="index"/> in <paramref name="section"/>.</summary>
    internal string KeyAt(Type section, int index) => _tables[section].Keys[index];

    /// <summary>
    /// What an entry's own level gives (its traits, its modifiers, its <c>while</c>s): what it
    /// writes under <c>traits:</c> with what it includes, then its section's block (decision 285)
    /// unless an entry of its own section up its chain holds it, merged field by field; null when
    /// it gives none. The prefab bakes these modifiers, and these traits whole (<see cref="HeldOf"/>).
    /// </summary>
    internal TraitsData? TraitsOf(Type section, int index) => _traits.GetValueOrDefault((section, index))?.Baked;

    /// <summary>
    /// What an entry holds (decision 294): its level's traits over its chain's, merged field by
    /// field, every value whole; null for an entry of a section whose entries hold no traits.
    /// </summary>
    internal TraitsData? HeldOf(Type section, int index) => _traits.GetValueOrDefault((section, index))?.Held;

    /// <summary>The traits an entry writes itself, its includes not expanded: what its trait tree shows (decision 166).</summary>
    internal TraitsData? OwnTraitsOf(Type section, int index) => _traits.GetValueOrDefault((section, index));

    /// <summary>
    /// The game's trait <typeparamref name="T"/> as the named trait <paramref name="trait"/> gives it to what holds it
    /// (decision 513's thresholds: a zone's <c>interrupts</c>, a quirk's <c>interrupts_at</c>), what it includes merged
    /// in: one value, or none when it gives none. What a game's code reads of a named trait, which is no template and
    /// has no bake of its own.
    /// </summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> is keyed (<see cref="NamedTraitItems{T}"/>), or <paramref name="trait"/> comes from another load.</exception>
    public T? NamedTrait<T>(Id<TraitEntry> trait)
        where T : struct, ITraitData<T>
    {
        if (T.Shape.KeyedBy is not null)
            throw new InvalidOperationException($"`{T.Shape.Key}` is keyed: read it with NamedTraitItems.");
        return TraitsOf(typeof(TraitEntry), Own(trait))?.Find<T>() is { } values ? values.Value : null;
    }

    /// <summary>
    /// The keyed trait <typeparamref name="T"/> as the named trait <paramref name="trait"/> gives it, each key's value,
    /// what it includes merged in; empty when it gives none.
    /// </summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't keyed (<see cref="NamedTrait{T}"/>), or <paramref name="trait"/> comes from another load.</exception>
    public ReadOnlySpan<(TraitKey<T> Key, T Data)> NamedTraitItems<T>(Id<TraitEntry> trait)
        where T : struct, ITraitData<T>
    {
        if (T.Shape.KeyedBy is null)
            throw new InvalidOperationException($"`{T.Shape.Key}` holds one value: read it with NamedTrait.");
        return TraitsOf(typeof(TraitEntry), Own(trait))?.Find<T>() is { } values ? values.Items : default;
    }

    /// <summary>
    /// A section's own block of traits as written (decision 285), its includes not expanded; null
    /// when it has none. Every entry of the section holds it, just above the entry in its chain,
    /// unless an entry of its own section up its chain holds it.
    /// </summary>
    internal TraitsData? BlockOf(Type section) => _blocks.GetValueOrDefault(section);

    /// <summary>An entry's own shared block as written (decision 327); null when it writes none.</summary>
    internal TraitsData? SharedOf(Type section, int index) => _shared.GetValueOrDefault((section, index));

    /// <summary>A section's own shared block as written (decisions 285 and 327); null when it has none.</summary>
    internal TraitsData? SharedBlockOf(Type section) => _sharedBlocks.GetValueOrDefault(section);

    // Decision 285: the block sits once in a chain, just above the section's last entry up it; an
    // entry with another entry of its own section up its chain (a template may) holds it through
    // that one. The walk ends: an `is` cycle is an error, reported first.
    private bool HoldsBlockItself(Type section, int index)
    {
        var at = (section, index);
        for (var steps = 0; steps <= _links.Count && _links.TryGetValue(at, out var link); steps++)
        {
            if (link.Section == section)
                return false;
            at = (link.Section, link.Index);
        }
        return true;
    }

    /// <summary>
    /// The gauges (decisions 180, 286 and 304): the stats split into zones, in the stats' order. A
    /// unit holding a gauge's stat is in one of its zones at a time; a gauge's place here is the one
    /// the sim's zone events name.
    /// </summary>
    public ReadOnlySpan<TraitKey<StatData>> Gauges => _gaugeKeys;

    /// <summary>A stat's zones (decision 304), each by its name with its lower bound, lowest first; null for a stat with none.</summary>
    /// <exception cref="InvalidOperationException">The key comes from another load of the data.</exception>
    public NameMap? Zones(TraitKey<StatData> stat)
    {
        var gauge = GaugeOf(stat);
        return gauge < 0 ? null : _gauges[gauge].Zones;
    }

    /// <summary>The key of a stat's handle (decision 304), <c>data.Stat(Stats.Hunger.Value)</c>, in the baked content or a YAML load alike.</summary>
    /// <exception cref="InvalidOperationException">The data has no such stat: a hot reload removed it.</exception>
    public TraitKey<StatData> Stat(StatKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var keys = TraitKeysOf<StatData>();
        for (var i = 0; i < keys.Names.Count; i++)
        {
            if (keys.Names[i] == key.Key)
                return ((TraitKey<StatData>[])keys.Objects)[i];
        }
        throw new InvalidOperationException($"`{key.Handle}` expects `{key}`, which the data no longer has.");
    }

    /// <summary>A gauge's place among <see cref="Gauges"/>, by its stat; -1 for a stat with no zones.</summary>
    /// <exception cref="InvalidOperationException">The key comes from another load of the data.</exception>
    internal int GaugeOf(TraitKey<StatData> stat)
    {
        var key = Own(stat);
        for (var g = 0; g < _gauges.Length; g++)
        {
            if (_gauges[g].Key == key)
                return g;
        }
        return -1;
    }

    /// <summary>A gauge's name, its stat's: <c>hunger.value</c>.</summary>
    internal string GaugeKey(int gauge) => KeyNames(StatData.Trait)[_gauges[gauge].Key];

    /// <summary>A gauge's stat (decision 304), resolved.</summary>
    internal Stat GaugeStat(int gauge) => _gauges[gauge].Stat;

    /// <summary>A gauge's zones, each by its name with its lower bound, lowest first.</summary>
    internal ReadOnlySpan<(string Name, long Value)> GaugeZones(int gauge) => _gauges[gauge].Zones.Items;

    /// <summary>A gauge's margin (decision 286): 0 without one.</summary>
    internal long GaugeMargin(int gauge) => _gauges[gauge].Margin;

    /// <summary>The trait of a gauge's zone (decision 180), the zone by its place among the gauge's zones.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The gauge has no such zone.</exception>
    internal Id<TraitEntry> ZoneTrait(int gauge, int zone)
    {
        var traits = _gauges[gauge].ZoneTraits;
        ArgumentOutOfRangeException.ThrowIfNegative(zone);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(zone, traits.Length);
        return Ids<TraitEntry>()[traits[zone]];
    }

    /// <summary>The gauge and zone a trait is the trait of (decision 180); false for a named trait.</summary>
    internal bool ZoneOf(int trait, out (int Gauge, int Zone) zone) => _zoneOf.TryGetValue(trait, out zone);

    // A stat split into zones (decisions 286 and 304): its key, the named trait declaring it, the
    // stat resolved, its zones as written with its margin, and each zone's trait by index in `traits`.
    private sealed record GaugeDef(
        int Key,
        int Trait,
        Stat Stat,
        NameMap Zones,
        long Margin,
        int[] ZoneTraits,
        SourceRange At
    );

    /// <summary>
    /// Decisions 180, 286 and 304: each stat a named trait declares with zones is a gauge, each zone's
    /// trait found by its name, once, before <see cref="ExpandIncludes"/>. The loader writes them
    /// together, so only data built by hand can miss one, or give two zones one.
    /// </summary>
    /// <param name="error">Where an error goes: the loader's diagnostics, or the builder's throw.</param>
    internal void LinkZones(Action<SourceRange, string> error)
    {
        var traits = _tables[typeof(TraitEntry)];
        var names = KeyNames(StatData.Trait);
        var gauges = new List<GaugeDef>();
        for (var t = 0; t < traits.Keys.Count; t++)
        {
            if (_traits.GetValueOrDefault((typeof(TraitEntry), t))?.Find<StatData>() is not { } stats)
                continue;
            for (var k = 0; k < stats.Items.Length; k++)
            {
                var (key, stat) = stats.Items[k];
                if (stat.Zones is not { } zones || TraitOfStat(names[key.Index]) != traits.Keys[t])
                    continue; // no zones, or a tune of another trait's stat
                var resolved = new Stat(names[key.Index]);
                resolved.Resolve(StatData.Trait, key.Index);
                gauges.Add(
                    new GaugeDef(
                        key.Index,
                        t,
                        resolved,
                        zones,
                        stat.Margin ?? 0,
                        new int[zones.Count],
                        stats.ItemsWritten[k].At
                    )
                );
            }
        }
        gauges.Sort(static (a, b) => a.Key.CompareTo(b.Key));
        _gauges = [.. gauges];
        var keys = (TraitKey<StatData>[])TraitKeysOf<StatData>().Objects;
        _gaugeKeys = [.. gauges.AsValueEnumerable().Select(g => keys[g.Key])];
        for (var g = 0; g < _gauges.Length; g++)
        {
            var zones = _gauges[g].Zones.Items;
            for (var z = 0; z < zones.Length; z++)
            {
                if (!traits.TryIndex(zones[z].Name, out var trait))
                {
                    // Loaded data too: a stat with zones in a zone's own block, refused there
                    // (decision 154), its zones never written as traits.
                    error(
                        _gauges[g].At,
                        $"`{GaugeKey(g)}`'s zone `{zones[z].Name}` has no trait: a zone is written with its trait (decision 180)."
                    );
                    continue;
                }
                if (!_zoneOf.TryAdd(trait, (g, z)))
                {
                    error(
                        _gauges[g].At,
                        $"`{zones[z].Name}` is a zone of two gauges: each zone is a trait of its own (decision 180)."
                    );
                }
                _gauges[g].ZoneTraits[z] = trait;
            }
        }
    }

    /// <summary>
    /// Expands every block of traits, its zones linked first (<see cref="LinkZones"/>), with the
    /// named traits it includes (decision 165): its own fields win (decision 292); two included
    /// traits writing the same field, an include coming back to its trait, a trait an include brings onto a section it
    /// isn't on (decision 95), or a zone's trait included anywhere are each an error at the
    /// include; a zone's trait holding a trait a unit can't gain in play (decision 154) is one at
    /// its zone. A <c>while</c> on a stat naming none is left out first (said when its stat was
    /// resolved), then what no holder can ever have (<see cref="CheckHolders"/>, decision 307);
    /// each <c>while</c>'s grants are expanded as a
    /// block, and <see cref="CheckWhiles"/> checks ranges of zones, grants and cycles through
    /// <c>while</c>s. A section's own block (decision 285) is expanded as an entry's, then folded
    /// into each entry of the section below the entry's own level, once in a chain. Then each
    /// entry's held traits are merged over its chain (decision 294), a required field no level
    /// writes being an error once at its place. Once every trait's keys are numbered.
    /// </summary>
    /// <param name="error">Where an error goes: the loader's diagnostics, or the builder's throw.</param>
    /// <param name="unbound">Where what doesn't bind goes (decision 281): the loader's warnings; the error's when null.</param>
    /// <param name="news">Where what has no code yet goes (decision 76): the loader's to-do; the error's when null.</param>
    internal void ExpandIncludes(
        Action<SourceRange, string> error,
        Action<SourceRange, string>? unbound = null,
        Action<SourceRange, string, string>? news = null
    )
    {
        // A threshold whose stat names none was said and left out at load (Unbind); data with
        // errors, which never loads, may still hold one: left out, so what follows reads only
        // resolved stats.
        foreach (var block in WhileBlocks())
        {
            block.Whiles.RemoveAll(static rule =>
                rule.When.AsValueEnumerable().Any(static op => op.Threshold.Stat is { Shape: null })
            );
        }
        // What has no code yet and is left out is the builder's error too (its data never had it);
        // what has no code yet and is kept was said by the loader already: the builder has nothing to add.
        CheckHolders(
            unbound ?? error,
            news ?? ((at, _, message) => error(at, message)),
            news ?? (static (_, _, _) => { })
        );
        var traitTable = _tables[typeof(TraitEntry)];
        // A zone's trait is held only through its zone: included, a unit would have it in any zone.
        foreach (var own in WhileBlocks())
        {
            foreach (var (trait, at) in own.Includes)
            {
                if (ZoneOf(trait, out var zone))
                {
                    error(
                        at,
                        $"`{traitTable.Keys[trait]}` is a zone of `{GaugeKey(zone.Gauge)}`: a unit has its trait only while in that zone (decision 180), so it can't be included."
                    );
                }
            }
        }

        var done = new (TraitsData Traits, Dictionary<(TraitShape, int, int), int> Origins)?[traitTable.Keys.Count];
        var path = new List<int>(); // the traits being expanded, outermost first: a cycle's path
        var reached = new SortedSet<int>?[traitTable.Keys.Count]; // each trait's includes, all the way down

        // A named trait's block expanded, with the named trait whose own block wrote each field (its origin), so
        // two includes sharing a base trait aren't a collision: the same field from the same place.
        (TraitsData Traits, Dictionary<(TraitShape, int, int), int> Origins) Trait(int index, SourceRange at)
        {
            if (done[index] is { } expanded)
                return expanded;
            if (path.Contains(index))
            {
                var cycle = path[path.IndexOf(index)..].AsValueEnumerable().Select(t => traitTable.Keys[t]).ToList();
                cycle.Add(traitTable.Keys[index]);
                error(at, $"`{traitTable.Keys[index]}` comes back to itself: {string.Join(" → ", cycle)}.");
                return (new TraitsData(), []);
            }
            path.Add(index);
            var own = _traits.GetValueOrDefault((typeof(TraitEntry), index)) ?? new TraitsData();
            var result = Expand(own, index);
            reached[index] = Reached(own);
            path.RemoveAt(path.Count - 1);
            done[index] = result;
            return result;
        }

        // Every trait a block reaches through its includes, each once, in the traits' order.
        SortedSet<int> Reached(TraitsData own)
        {
            var all = new SortedSet<int>();
            foreach (var (trait, _) in own.Includes)
            {
                all.Add(trait);
                if (reached[trait] is { } below)
                    all.UnionWith(below);
            }
            return all;
        }

        // Own traits first, then each include's: what the block writes itself settles any collision.
        // `writer` names what settles a collision by writing the key itself: the entry, or a section's block.
        (TraitsData Traits, Dictionary<(TraitShape, int, int), int> Origins) Expand(
            TraitsData own,
            int origin,
            string writer = "the entry"
        )
        {
            // Decision 292: by field, a value's mere presence (field -1) settling nothing.
            var origins = new Dictionary<(TraitShape, int, int), int>();
            foreach (var shape in TraitShapes)
            {
                foreach (var (key, field) in shape.Writes(own))
                {
                    if (field >= 0)
                        origins[(shape, key, field)] = origin;
                }
            }
            if (own.Includes.Count == 0)
                return (own, origins);
            var result = new TraitsData();
            foreach (var shape in TraitShapes)
                shape.Fill(result, own);
            var written = own
                .Includes.AsValueEnumerable()
                .Select(include => (include, Expanded: Trait(include.Trait, include.At)))
                .ToArray();
            var parts = MergeOrder(written);
            own.MergeOrder = [.. parts.AsValueEnumerable().Select(static p => p.include)];
            for (var b = 0; b < parts.Length; b++)
            {
                foreach (var shape in TraitShapes)
                {
                    foreach (var (key, field) in shape.Writes(parts[b].Expanded.Traits))
                    {
                        if (field < 0)
                            continue;
                        var from = parts[b].Expanded.Origins[(shape, key, field)];
                        if (!origins.TryGetValue((shape, key, field), out var kept))
                        {
                            origins[(shape, key, field)] = from;
                            continue;
                        }
                        // The block's own field, or the same field from the same shape through two paths: no collision.
                        if (kept == origin || kept == from)
                            continue;
                        // Decision 298: the value from a shape reaching the other's (a tune over the
                        // shape it tunes) wins; merged first, it's the one kept.
                        if (reached[kept]?.Contains(from) == true)
                            continue;
                        var earlier = parts[..b]
                            .AsValueEnumerable()
                            .First(p => p.Expanded.Origins.GetValueOrDefault((shape, key, field), -2) == kept);
                        error(
                            parts[b].include.At,
                            $"`{traitTable.Keys[earlier.include.Trait]}` and `{traitTable.Keys[parts[b].include.Trait]}` both write `{Written(shape, key, field)}`: write it in {writer} itself, which wins over its includes."
                        );
                    }
                }
            }
            foreach (var part in parts)
            {
                foreach (var shape in TraitShapes)
                    shape.Fill(result, part.Expanded.Traits);
            }
            // Lines add up (decisions 153 and 318), each trait's once, however many paths reach it; so do `while`s.
            AddLines(result, own);
            result.Whiles.AddRange(own.Whiles);
            foreach (var trait in Reached(own))
            {
                if (_traits.GetValueOrDefault((typeof(TraitEntry), trait)) is not { } traits)
                    continue;
                AddLines(result, traits);
                result.Whiles.AddRange(traits.Whiles);
            }
            own.Expanded = result;
            return (result, origins);
        }

        // Decision 298: a level's includes in the order they merge, the first kept field by field.
        // Of two writing one field, the one whose value comes from a trait reaching the other's (a
        // tune over the trait it tunes, carried in a bundle or not) goes first; otherwise the order
        // written. Ties that loop (each tuning what the other brings) keep the order written: the
        // field is then reported as written twice.
        (
            (int Trait, SourceRange At) include,
            (TraitsData Traits, Dictionary<(TraitShape, int, int), int> Origins) Expanded
        )[] MergeOrder(
            (
                (int Trait, SourceRange At) include,
                (TraitsData Traits, Dictionary<(TraitShape, int, int), int> Origins) Expanded
            )[] written
        )
        {
            var before = new HashSet<(int, int)>(); // (first, then): looked up only (D2)
            for (var i = 0; i < written.Length; i++)
            {
                for (var j = i + 1; j < written.Length; j++)
                {
                    foreach (var shape in TraitShapes)
                    {
                        foreach (var (key, field) in shape.Writes(written[i].Expanded.Traits))
                        {
                            if (field < 0 || !written[j].Expanded.Origins.TryGetValue((shape, key, field), out var oj))
                                continue;
                            var oi = written[i].Expanded.Origins[(shape, key, field)];
                            if (oi != oj && reached[oi]?.Contains(oj) == true)
                                before.Add((i, j));
                            else if (oi != oj && reached[oj]?.Contains(oi) == true)
                                before.Add((j, i));
                        }
                    }
                }
            }
            // Each in the order written, what it waits for placed just before it; a loop, as written.
            var ordered = new List<((int, SourceRange), (TraitsData, Dictionary<(TraitShape, int, int), int>))>(
                written.Length
            );
            var placed = new bool[written.Length];
            void Place(int part)
            {
                if (placed[part])
                    return;
                placed[part] = true; // set first: what waits for it isn't placed again on the way
                for (var other = 0; other < written.Length; other++)
                {
                    // One it waits for, unless that one also waits for it (a loop: as written).
                    if (before.Contains((other, part)) && !Precedes(part, other, new bool[written.Length]))
                        Place(other);
                }
                ordered.Add(written[part]);
            }
            // True when `first` comes before `then` through the waits, directly or not.
            bool Precedes(int first, int then, bool[] seen)
            {
                if (before.Contains((first, then)))
                    return true;
                seen[first] = true;
                for (var next = 0; next < written.Length; next++)
                {
                    if (!seen[next] && before.Contains((first, next)) && Precedes(next, then, seen))
                        return true;
                }
                return false;
            }
            for (var part = 0; part < written.Length; part++)
                Place(part);
            return [.. ordered];
        }

        foreach (var table in _ordered)
        {
            for (var i = 0; i < table.Keys.Count && !table.Shape.Single; i++)
            {
                if (table.Shape.Type == typeof(TraitEntry))
                {
                    Trait(i, default);
                    continue;
                }
                if (_traits.GetValueOrDefault((table.Shape.Type, i)) is { Includes.Count: > 0 } own)
                    ExpandOn(table.Shape, own);
            }
        }

        // Decision 95 through includes: only what they bring; the block's own traits were checked as read.
        TraitsData ExpandOn(SectionShape section, TraitsData own, string writer = "the entry")
        {
            var expanded = Expand(own, -1, writer).Traits;
            foreach (var shape in TraitShapes)
            {
                // A line trait's lines too (decision 318): a named trait's marks on a faction.
                if (shape.IsOn(section.Type) || shape.Has(own) || !shape.Has(expanded))
                    continue;
                var from = own
                    .Includes.AsValueEnumerable()
                    .FirstOrDefault(include => shape.Has(Trait(include.Trait, include.At).Traits));
                error(from.At, $"`{traitTable.Keys[from.Trait]}` gives `{shape.Key}`, which isn't on `{section.Key}`.");
            }
            return expanded;
        }

        // Decision 285: each entry of a section with its own block holds it, a level just above the
        // entry, unless an entry of its own section up its chain holds it: what the entry's level
        // writes (its own traits, then its includes') wins, and the block's modifiers stack with the
        // entry's. An entry writing no traits gets an empty block of its own, so what reads its traits
        // (the bake, the game's code) reads the section's too.
        foreach (var table in _ordered)
        {
            if (table.Shape.Single || BlockOf(table.Shape.Type) is not { } block)
                continue;
            var level =
                block.Includes.Count > 0 ? ExpandOn(table.Shape, block, $"`{table.Shape.Key}.{DataSet.Block}`") : block;
            for (var i = 0; i < table.Keys.Count; i++)
            {
                if (!HoldsBlockItself(table.Shape.Type, i))
                    continue; // it holds the block through its `is`, the block once in its chain
                var own = table.TraitsOf(i)!; // !: a block is read, and built, only for a section whose entries hold traits
                _traits[(table.Shape.Type, i)] = own;
                var entry = own.Baked;
                var held = new TraitsData();
                foreach (var shape in TraitShapes)
                {
                    shape.Fill(held, entry);
                    shape.Fill(held, level);
                }
                AddLines(held, entry);
                AddLines(held, level);
                held.Whiles.AddRange(entry.Whiles);
                held.Whiles.AddRange(level.Whiles);
                own.Expanded = held;
            }
        }

        // Decision 294: what each entry holds, its level's traits over its `is` chain's, field by
        // field, every value whole: a required field no level writes is an error at the nearest
        // place writing the value (decision 292). Traits declared in C# only: modifiers stay each level's own.
        var holds = new Dictionary<(Type, int), TraitsData>(); // looked up only (D2)
        var holding = new HashSet<(Type, int)>(); // the chain being walked: an `is` cycle, reported, ends it
        TraitsData HeldBy(Type section, int index)
        {
            if (holds.TryGetValue((section, index), out var done))
                return done;
            var result = new TraitsData();
            if (_traits.GetValueOrDefault((section, index)) is { } own)
            {
                foreach (var shape in TraitShapes)
                    shape.Fill(result, own.Baked);
            }
            if (_links.TryGetValue((section, index), out var link) && holding.Add((section, index)))
            {
                var above = HeldBy(link.Section, link.Index);
                foreach (var shape in TraitShapes)
                    shape.Fill(result, above);
                holding.Remove((section, index));
            }
            holds[(section, index)] = result;
            return result;
        }
        foreach (var table in _ordered)
        {
            if (!table.Shape.HoldsBlock)
                continue; // no prefab entries writing traits: one block, gauges, named traits (bundles their holders hold)
            for (var i = 0; i < table.Keys.Count; i++)
            {
                var own = table.TraitsOf(i)!; // !: its entries hold traits
                _traits[(table.Shape.Type, i)] = own;
                own.Held = HeldBy(table.Shape.Type, i);
            }
        }
        // A field missing at one place, said once, by the topmost entry holding it: each entry is
        // checked after those up its chain, so it's the one that wrote the value (or the topmost
        // holding a named trait's or a block's), whatever the sections' order or the entries below.
        var said = new HashSet<(SourceRange, string, string)>(); // looked up only (D2)
        var checkedEntries = new HashSet<(Type, int)>(); // looked up only (D2); also ends an `is` cycle, reported
        void CheckDown(Type section, int index)
        {
            if (!checkedEntries.Add((section, index)))
                return;
            if (_links.TryGetValue((section, index), out var link))
                CheckDown(link.Section, link.Index);
            if (_traits.GetValueOrDefault((section, index))?.Held is not { } held)
                return; // an entry of a section holding no traits: those up its chain checked all the same
            var shown = $"{Shape(section).Key}.{KeyAt(section, index)}";
            foreach (var shape in TraitShapes)
            {
                shape.CheckWhole(
                    held,
                    KeyNames(shape),
                    (at, path, field) =>
                    {
                        if (said.Add((at, path, field)))
                        {
                            error(
                                at,
                                $"`{shown}`'s `{path}` needs {field}: no level of its chain writes it (decision 292)."
                            );
                        }
                    }
                );
            }
        }
        foreach (var table in _ordered)
        {
            for (var i = 0; i < table.Keys.Count && table.Shape.HoldsBlock; i++)
                CheckDown(table.Shape.Type, i);
        }
        CheckStats(error);

        // A `while`'s grants are a block of their own: expanded as one, so its includes' modifiers count.
        foreach (var block in OrderedBlocks())
        {
            foreach (var rule in block.Whiles)
            {
                foreach (var grant in rule.Grants)
                {
                    if (grant.Traits.Includes.Count > 0)
                        _ = Expand(grant.Traits, -1);
                }
            }
        }
        CheckWhiles(error);
        CheckFlicker(error);

        // Decision 154: a zone's trait comes and goes in play, and no trait declared in C# can yet (a
        // stat's columns appearing is a table move); a line trait can (decision 318), its lines
        // coming and going with the trait, so `Writes`, which skips lines, is what's checked. Through
        // its includes too.
        var places = Places.GetValueOrDefault(typeof(TraitEntry));
        for (var trait = 0; trait < traitTable.Keys.Count; trait++)
        {
            if (!ZoneOf(trait, out _) || TraitsOf(typeof(TraitEntry), trait) is not { } traits)
                continue;
            foreach (var shape in TraitShapes)
            {
                if (shape.ReadByGame)
                    continue; // decision 513: read from the data by the game's code, never baked, so nothing comes and goes
                if (shape.Writes(traits).AsValueEnumerable().Any())
                {
                    error(
                        places?[trait] ?? default,
                        $"`{traitTable.Keys[trait]}` holds `{shape.Key}`, which a unit can't gain or lose in play yet (decision 154): a zone's trait holds line traits (`modifiers`) for now."
                    );
                }
            }
        }
    }

    // Decision 284: a stat's bounds don't cross, and it starts within them: on what each entry holds
    // (its chain merged, decision 294), on each stat a named trait declares, so one nothing includes
    // yet is checked too, and on each type's own stat as its `shared` tunes leave it (decision 334);
    // said once, at the nearest place writing the value. A `start` no level writes is its own error
    // (decision 292), not one here, but for a type's own stat, whose levels no `CheckWhole` sees:
    // said by `CheckOwn`.
    private void CheckStats(Action<SourceRange, string> error)
    {
        var said = new HashSet<(SourceRange, string)>(); // looked up only (D2)
        var definitions = new HashSet<string>(StringComparer.Ordinal); // a trait's own stats': said at them alone; looked up only
        var names = KeyNames(StatData.Trait);
        string? Wrong(string name, in StatData stat, bool started)
        {
            var (min, max) = (stat.Min ?? 0, stat.Max ?? Ecs.Limits.Bound);
            return min > max
                    ? $"`{name}` runs from {DesignUnits.Stat(min)} to {DesignUnits.Stat(max)}: its `min` is above its `max`."
                : started && (stat.Start < min || stat.Start > max)
                    ? $"`{name}` starts at {DesignUnits.Stat(stat.Start)}, outside its bounds, {DesignUnits.Stat(min)} to {DesignUnits.Stat(max)}."
                : null;
        }
        void Say(SourceRange at, string? message, bool definition)
        {
            if (message is null || (!definition && definitions.Contains(message)))
                return; // fine, or the trait's own mistake, said where it's written
            if (definition)
                definitions.Add(message);
            if (said.Add((at, message)))
                error(at, message);
        }
        void Check(TraitValues<StatData>? stats, string? only)
        {
            for (var k = 0; k < (stats?.Items.Length ?? 0); k++)
            {
                var (key, stat) = stats!.Items[k]; // !: no items without it
                var name = names[key.Index];
                if (only is not null && TraitOfStat(name) != only)
                    continue; // a named trait's tune of another: checked where it's held
                var (written, at) = stats.ItemsWritten[k];
                Say(at, Wrong(name, stat, (written & StatData.Bit(nameof(StatData.Start))) != 0), only is not null);
            }
        }
        var traits = _tables[typeof(TraitEntry)];
        for (var t = 0; t < traits.Keys.Count; t++)
            Check(OwnTraitsOf(typeof(TraitEntry), t)?.Find<StatData>(), traits.Keys[t]);
        foreach (var table in _ordered)
        {
            for (var i = 0; i < table.Keys.Count && table.Shape.HoldsBlock; i++)
                Check(HeldOf(table.Shape.Type, i)?.Find<StatData>(), null);
            for (var i = 0; i < table.Keys.Count; i++)
            {
                foreach (var (stat, trait, _) in OwnStatsOf(table.Shape.Type, i))
                    CheckOwn(table.Shape.Type, i, stat, trait);
            }
        }

        // Said at the nearest block writing a field at fault; one only the declaration writes is
        // its trait's, said there. A start no level writes, at its tune or its include.
        void CheckOwn(Type section, int index, int stat, int trait)
        {
            var (own, written) = OwnStatWritten(section, index, stat, trait);
            if (OwnStatCollision(section, index, stat, trait) is var (first, second, field))
            {
                Say(
                    IncludeAt(section, index, trait),
                    $"`{KeyAt(typeof(TraitEntry), first)}` and `{KeyAt(typeof(TraitEntry), second)}` both write `{names[stat]}`'s `{field}`: write it in the `shared` block itself, which wins over its includes (decision 298).",
                    false
                );
                return;
            }
            var start = StatData.Bit(nameof(StatData.Start));
            var bounds = StatData.Bit(nameof(StatData.Min)) | StatData.Bit(nameof(StatData.Max));
            if ((written & start) == 0)
            {
                var shown = $"{Shape(section).Key}.{KeyAt(section, index)}";
                Say(
                    TuneAt(section, index, stat, trait, ulong.MaxValue) ?? IncludeAt(section, index, trait),
                    $"`{shown}`'s own `{names[stat]}` needs `start`: neither its `shared` blocks nor `traits.{KeyAt(typeof(TraitEntry), trait)}` write it (decisions 292 and 334).",
                    false
                );
                return;
            }
            var crossed = (own.Min ?? 0) > (own.Max ?? Ecs.Limits.Bound);
            if (TuneAt(section, index, stat, trait, crossed ? bounds : bounds | start) is { } at)
                Say(at, Wrong(names[stat], own, started: true), false);
        }
    }

    // Where a type's `shared` blocks tune one of its own stats writing one of `fields`, its entry's
    // before its section's, then the traits it holds; null for none.
    private SourceRange? TuneAt(Type section, int index, int stat, int trait, ulong fields)
    {
        foreach (var block in new[] { SharedOf(section, index), SharedBlockOf(section) })
        {
            if (block?.Find<StatData>() is not { } tunes)
                continue;
            for (var k = 0; k < tunes.Items.Length; k++)
            {
                if (tunes.Items[k].Key.Index == stat && (tunes.ItemsWritten[k].Written & fields) != 0)
                    return tunes.ItemsWritten[k].At;
            }
        }
        foreach (var tuner in OwnStatTuners(section, index, stat, trait))
        {
            if (TuneOf(tuner, stat) is { } tune && (tune.Written & fields) != 0)
                return tune.At;
        }
        return null;
    }

    // Where a type's `shared` blocks include the trait declaring one of its own stats, or one
    // reaching it through its own includes, its entry's before its section's; else the entry
    // itself (a trait gained in play, granted by a `while`).
    private SourceRange IncludeAt(Type section, int index, int trait)
    {
        foreach (var block in new[] { SharedOf(section, index), SharedBlockOf(section) })
        {
            foreach (var (included, at) in block?.Includes ?? [])
            {
                var reached = new SortedSet<int>();
                Reach(included, reached);
                if (reached.Contains(trait))
                    return at;
            }
        }
        return Places.GetValueOrDefault(section)?[index] ?? default;
    }

    /// <summary>
    /// Checks each stat a named trait declares (decisions 286 and 304): zones split it, the first at
    /// its minimum, each above the one before, the last within its maximum when its bounds are fixed,
    /// the margin narrower than every zone; a margin is its zones'. Said at the stat. Zone names are
    /// unique as trait ids are (decision 180): the data set says so. On data with no errors, as a
    /// game's checks are (decision 94): a refused zone already said its own.
    /// </summary>
    internal void CheckZones(Action<SourceRange, string> error)
    {
        var traits = _tables[typeof(TraitEntry)];
        var names = KeyNames(StatData.Trait);
        for (var t = 0; t < traits.Keys.Count; t++)
        {
            if (OwnTraitsOf(typeof(TraitEntry), t)?.Find<StatData>() is not { } stats)
                continue;
            for (var k = 0; k < stats.Items.Length; k++)
            {
                var (key, stat) = stats.Items[k];
                if (TraitOfStat(names[key.Index]) == traits.Keys[t])
                    CheckZones(names[key.Index], stat, stats.ItemsWritten[k].At, error);
            }
        }
    }

    private static void CheckZones(string name, StatData stat, SourceRange at, Action<SourceRange, string> error)
    {
        if (stat.Zones is not { } map)
        {
            if (stat.Margin is not null)
                error(at, $"`{name}`'s margin is its zones': write `zones` beside it, or no margin.");
            return;
        }
        var zones = map.Items;
        if (zones.Length == 0)
        {
            error(at, $"`{name}`'s zones are at least one.");
            return;
        }
        var min = stat.Min ?? 0;
        if (zones[0].Value != min)
        {
            error(
                at,
                $"`{name}`'s first zone, `{zones[0].Name}`, starts at its minimum: {DesignUnits.Stat(min)}, not {DesignUnits.Stat(zones[0].Value)}."
            );
        }
        // Decision 284: a stat whose bounds aren't fixed may have its max raised in play.
        var max = stat.Max ?? Ecs.Limits.Bound;
        if ((stat.Fixed ?? true) && zones[^1].Value > max)
        {
            error(
                at,
                $"`{zones[^1].Name}` starts at {DesignUnits.Stat(zones[^1].Value)}, above `{name}`'s maximum, {DesignUnits.Stat(max)}: no unit would reach it."
            );
        }
        for (var i = 1; i < zones.Length; i++)
        {
            if (zones[i].Value <= zones[i - 1].Value)
            {
                error(
                    at,
                    $"`{zones[i].Name}` starts at {DesignUnits.Stat(zones[i].Value)}, not above `{zones[i - 1].Name}`: each zone starts above the one before."
                );
            }
            // The margin keeps a unit from flickering inside a zone: as wide as a zone, it would
            // keep a unit from ever going back down into the one below.
            else if (stat.Margin is { } margin && margin >= zones[i].Value - zones[i - 1].Value)
            {
                error(
                    at,
                    $"A margin of {DesignUnits.Stat(margin)} is as wide as `{zones[i - 1].Name}`, {DesignUnits.Stat(zones[i].Value - zones[i - 1].Value)}: a unit that left it would never come back down; make `{name}`'s margin narrower than every zone."
                );
            }
        }
    }

    // Every written block of traits, entries', named traits' and sections' (decision 285), as
    // WrittenBlocks orders them (D2: never a dictionary's order, so what's reported comes the same
    // way every time).
    private List<TraitsData> OrderedBlocks() =>
        [.. WrittenBlocks().AsValueEnumerable().Select(static block => block.Own)];

    /// <summary>
    /// Every block of traits an entry or a named trait writes itself, its includes not expanded,
    /// with its section and index; a section's own block (decision 285) at index -1, after its
    /// entries'. In the sections' order, then the entries' (D2). Where the sim numbers the data's
    /// <c>while</c>s (decision 199).
    /// </summary>
    internal List<(Type Section, int Index, TraitsData Own)> WrittenBlocks()
    {
        var blocks = new List<(Type, int, TraitsData)>();
        foreach (var table in _ordered)
        {
            for (var i = 0; i < table.Keys.Count && !table.Shape.Single; i++)
            {
                if (_traits.GetValueOrDefault((table.Shape.Type, i)) is { } own)
                    blocks.Add((table.Shape.Type, i, own));
            }
            if (BlockOf(table.Shape.Type) is { } block)
                blocks.Add((table.Shape.Type, -1, block));
        }
        return blocks;
    }

    // What a `while` grants can be gained in play (decision 154): `modifiers`, and on its subject the
    // stats a trait declares (decision 305), which start when it's gained (decision 279); never a
    // zone's trait (held only through its zone, decision 180), nor a trait tuning another's stat
    // (a tune is the data's, decision 283), through every trait it includes.
    // An effect's `add: { traits }` follows the same rule (decision 348), said in its words.
    private void CheckGranted(
        int trait,
        SourceRange at,
        bool self,
        Action<SourceRange, string> error,
        bool effect = false
    )
    {
        var traitTable = _tables[typeof(TraitEntry)];
        if (ZoneOf(trait, out var zone))
        {
            error(
                at,
                $"`{traitTable.Keys[trait]}` is a zone of `{GaugeKey(zone.Gauge)}`: a unit has its trait only while in that zone (decision 180), so {(effect ? "an effect can't add it" : "a `while` can't grant it")}."
            );
            return;
        }
        if (TraitsOf(typeof(TraitEntry), trait) is not { } traits)
            return;
        foreach (var shape in TraitShapes)
        {
            if (shape.Type == typeof(StatData) && self)
                continue; // the stats its traits declare, checked below for tunes
            if (shape.Writes(traits).AsValueEnumerable().Any())
            {
                error(
                    at,
                    $"`{traitTable.Keys[trait]}` holds `{shape.Key}`, which can't be gained in play yet (decision 154): {(effect ? "an effect adds" : "a `while` grants")} traits holding line traits (`modifiers`), and stats to its subject (decision 305), for now."
                );
            }
        }
        if (!self)
            return;
        var names = KeyNames(StatData.Trait);
        var reached = new SortedSet<int>(); // D2: in the traits' order
        Reach(trait, reached);
        foreach (var r in reached)
        {
            foreach (var (key, _) in OwnTraitsOf(typeof(TraitEntry), r)?.Find<StatData>()?.Items ?? [])
            {
                if (TraitOfStat(names[key.Index]) == traitTable.Keys[r])
                    continue;
                error(
                    at,
                    $"`{traitTable.Keys[r]}` tunes `{names[key.Index]}`, which {(effect ? "an effect" : "a grant")} can't carry: tune it where its trait is included (decision 283)."
                );
            }
        }
    }

    // Decisions 196 and 201: what a `while` needs its data linked for. A range of zones is of one
    // gauge, lowest first; what it grants can be gained in play (decision 154) and isn't a zone's
    // trait (held only through its zone, decision 180); and no trait grants itself back through
    // `while`s (A grants B, whose `while` grants A), reported at the include closing the cycle.
    private void CheckWhiles(Action<SourceRange, string> error)
    {
        var traitTable = _tables[typeof(TraitEntry)];
        foreach (var block in WhileBlocks())
        {
            foreach (var rule in block.Whiles)
            {
                foreach (var op in rule.When)
                {
                    if (op.Code != ConditionCode.Zones)
                        continue;
                    var (min, max) = op.Range;
                    (int Gauge, int Zone)? low = null,
                        high = null;
                    foreach (var (trait, end) in new[] { (min, "min"), (max, "max") })
                    {
                        if (trait < 0)
                            continue;
                        if (!ZoneOf(trait, out var zone))
                        {
                            error(
                                op.At,
                                $"`{traitTable.Keys[trait]}` isn't a zone: `{end}` names a zone of a gauge (decision 176)."
                            );
                            continue;
                        }
                        if (end == "min")
                            low = zone;
                        else
                            high = zone;
                    }
                    if (low is { } l && high is { } h)
                    {
                        if (l.Gauge != h.Gauge)
                        {
                            error(
                                op.At,
                                $"`{traitTable.Keys[min]}` is a zone of `{GaugeKey(l.Gauge)}` and `{traitTable.Keys[max]}` of `{GaugeKey(h.Gauge)}`: a range is of one gauge."
                            );
                        }
                        else if (l.Zone > h.Zone)
                        {
                            error(
                                op.At,
                                $"`{traitTable.Keys[min]}` comes after `{traitTable.Keys[max]}` in `{GaugeKey(l.Gauge)}`: `min` is the lower zone."
                            );
                        }
                    }
                }
                foreach (var grant in rule.Grants)
                {
                    foreach (var (trait, at) in grant.Traits.Includes)
                        CheckGranted(trait, at, grant.Receiver.Kind == WhileScope.ScopeKind.Self, error);
                }
            }
        }

        // Decision 218: the graph of traits. A `while` links the named trait carrying it and each
        // trait it reads (`has`, at any scope) to each trait its grants give; a trait links to what it
        // includes (a grant's includes come with it). A cycle with a `while` in it is an error at the
        // edge closing it; a cycle of includes alone was reported as one above.
        // A `while` reading no trait a grant can give (`is`, a zone's trait: never granted) hangs from
        // a start of its own, the last node, so every `while` counts as a step (decision 223): the
        // sim needs a pass for each.
        var start = traitTable.Keys.Count;
        var edges = new List<(int Trait, SourceRange At, bool Rule)>[start + 1];
        for (var t = 0; t < edges.Length; t++)
        {
            edges[t] = [];
            if (t == start)
                continue;
            foreach (var (included, at) in OwnTraitsOf(typeof(TraitEntry), t)?.Includes ?? [])
                edges[t].Add((included, at, false));
        }
        foreach (var (section, index, own) in WrittenBlocks().AsValueEnumerable().Concat(SharedBlocks()))
        {
            foreach (var rule in own.Whiles)
            {
                var sources = new SortedSet<int>(); // D2: in the traits' order
                if (section == typeof(TraitEntry))
                    sources.Add(index);
                foreach (var op in rule.When)
                {
                    if (op.Code == ConditionCode.Has && op.Trait >= 0)
                        sources.Add(op.Trait);
                }
                if (sources.Count == 0)
                    sources.Add(start);
                foreach (var source in sources)
                {
                    foreach (var grant in rule.Grants)
                    {
                        foreach (var (granted, at) in grant.Traits.Includes)
                            edges[source].Add((granted, at, true));
                    }
                }
            }
        }
        var state = new int[edges.Length]; // 0: not seen, 1: on the path, 2: done
        var path = new List<(int Trait, bool Rule)>(); // each trait on the path, and whether a `while` led to it
        void Visit(int trait)
        {
            state[trait] = 1;
            foreach (var (next, at, rule) in edges[trait])
            {
                if (state[next] == 1)
                {
                    // The path from `next` to here, then this edge, none for an edge back to itself.
                    var from = next == trait ? path.Count : path.FindIndex(p => p.Trait == next);
                    var through = rule || path[from..].AsValueEnumerable().Any(static p => p.Rule);
                    if (!through)
                        continue; // includes alone: an include cycle, reported where includes are expanded
                    var cycle = path[from..].AsValueEnumerable().Select(p => traitTable.Keys[p.Trait]).ToList();
                    cycle.Add(traitTable.Keys[trait]);
                    cycle.Add(traitTable.Keys[next]);
                    Report(
                        at,
                        $"`{traitTable.Keys[next]}` grants itself back through `while`s: {string.Join(" → ", cycle)}."
                    );
                }
                else if (state[next] == 0)
                {
                    path.Add((trait, rule));
                    Visit(next);
                    path.RemoveAt(path.Count - 1);
                }
            }
            state[trait] = 2;
        }
        var cycles = false;
        void Report(SourceRange at, string message)
        {
            cycles = true;
            error(at, message);
        }
        for (var t = 0; t < state.Length; t++)
        {
            if (state[t] == 0)
                Visit(t);
        }
        if (!cycles)
            CheckChains(edges, traitTable.Keys, error);
    }

    /// <summary>
    /// The traits of a range of one gauge's zones, by trait index, lowest first (decision 176): an
    /// end of -1 is the gauge's first or last zone; nothing when neither end names a zone, or when
    /// the two ends are zones of two gauges (an error of <see cref="CheckWhiles"/>, which the flicker
    /// check still reads past).
    /// </summary>
    internal int[] ZoneRange((int Min, int Max) range)
    {
        var bound = range.Min >= 0 ? range.Min : range.Max;
        if (bound < 0 || !ZoneOf(bound, out var at))
            return [];
        var traits = _gauges[at.Gauge].ZoneTraits;
        var low = range.Min >= 0 && ZoneOf(range.Min, out var min) ? min.Zone : 0;
        var high = traits.Length - 1;
        if (range.Max >= 0 && ZoneOf(range.Max, out var max))
        {
            if (max.Gauge != at.Gauge)
                return []; // its zone number is of another gauge, maybe past this one's last
            high = max.Zone;
        }
        return high < low ? [] : traits[low..(high + 1)];
    }

    // Decision 221: a `while` whose own grants push the stat it reads back out of its condition by
    // more than the margin would switch every tick: an error at its line, with the numbers. Each
    // threshold, or bound of a range of zones, the condition's truth follows (`not` resolved over
    // the whole condition; under an `any`, another item may keep it holding) is simulated around
    // its bound, for each entry that can hold the `while`, with that entry's chain's own value
    // modifiers on the stat and what the grants add to them (a trait the chain has already adds
    // nothing, decision 219). What changes in play (zones', other grants') isn't known at load:
    // left out, as the stat's limits are. Decay modifiers aren't checked (a slow loop is a design).
    private void CheckFlicker(Action<SourceRange, string> error)
    {
        var anywhere = Gainable();
        foreach (var (section, index, own) in WrittenBlocks())
        {
            foreach (var rule in own.Whiles)
            {
                var leaves = Decisive(rule.When);
                if (leaves.Count == 0)
                    continue;
                foreach (var holder in Holders(section, index, anywhere))
                {
                    var message = leaves
                        .AsValueEnumerable()
                        .Select(leaf => Flicker(rule, leaf.Op, leaf.Negated, holder))
                        .FirstOrDefault(static m => m is not null);
                    if (message is not null)
                    {
                        error(rule.At, message);
                        break;
                    }
                }
            }
        }
    }

    // A condition as a tree, its postfix operations folded.
    private sealed record ConditionNode(ConditionOp Op, ConditionNode[] Items);

    // The leaves a condition's truth follows, each with whether an odd number of `not`s is above
    // it: through `not`, and through an `all` (an `any` under an odd number of `not`s); not
    // through an `any` of several (an `all` under an odd number), whose other items may decide.
    private static List<(ConditionOp Op, bool Negated)> Decisive(IReadOnlyList<ConditionOp> when)
    {
        var parts = new Stack<ConditionNode>();
        foreach (var op in when)
        {
            var count =
                op.IsLeaf ? 0
                : op.Code == ConditionCode.Not ? 1
                : op.Count;
            if (parts.Count < count)
                return [];
            var items = new ConditionNode[count];
            for (var i = count - 1; i >= 0; i--)
                items[i] = parts.Pop();
            parts.Push(new ConditionNode(op, items));
        }
        var leaves = new List<(ConditionOp Op, bool Negated)>();
        void Walk(ConditionNode node, bool negated)
        {
            if (node.Op.IsLeaf)
            {
                leaves.Add((node.Op, negated));
                return;
            }
            if (node.Op.Code == ConditionCode.Not)
            {
                Walk(node.Items[0], !negated);
                return;
            }
            if (node.Items.Length > 1 && (node.Op.Code == ConditionCode.Any) != negated)
                return; // an `any` in effect: another item may keep the condition true
            foreach (var item in node.Items)
                Walk(item, negated);
        }
        if (parts.Count == 1)
            Walk(parts.Pop(), false);
        return leaves;
    }

    // The traits a unit can gain in play wherever it is, so any entry may hold what they carry:
    // grants', effects' (decision 348) and zones', with what they include.
    private SortedSet<int> Gainable()
    {
        var traits = new SortedSet<int>();
        foreach (var block in OrderedBlocks())
        {
            foreach (var rule in block.Whiles)
            {
                foreach (var trait in GrantedTraits(rule))
                    Reach(trait, traits);
            }
            AddedTo(block, traits);
        }
        foreach (var gauge in _gauges)
        {
            foreach (var trait in gauge.ZoneTraits)
                Reach(trait, traits);
        }
        return traits;
    }

    /// <summary>A named trait and every trait it includes, through theirs, in the traits' order: what holding it gives.</summary>
    internal SortedSet<int> Reached(int trait)
    {
        var reached = new SortedSet<int>(); // D2: in the traits' order
        Reach(trait, reached);
        return reached;
    }

    // A named trait and every trait it includes, through theirs (the load refuses cycles).
    private void Reach(int trait, SortedSet<int> into)
    {
        if (!into.Add(trait))
            return;
        foreach (var (included, _) in OwnTraitsOf(typeof(TraitEntry), trait)?.Includes ?? [])
            Reach(included, into);
    }

    // An entry and those up its `is` chain, nearest first, each once: the checks after
    // ReportCycles still run on data with a cycle, reported there, and must end, without counting
    // a cycle's entries twice. At most as many steps as there are links, as ChainContains takes.
    private List<(Type Section, int Index)> Chain((Type Section, int Index) entry)
    {
        var chain = new List<(Type Section, int Index)> { entry };
        for (var at = entry; chain.Count <= _links.Count && _links.TryGetValue(at, out var link); )
        {
            at = (link.Section, link.Index);
            if (chain.Contains(at))
                break; // back on the chain: a cycle
            chain.Add(at);
        }
        return chain;
    }

    // True for a section whose entries are things in the world (decision 109): its struct is an ISpawnData.
    internal static bool Spawns(Type section) =>
        section
            .GetInterfaces()
            .AsValueEnumerable()
            .Any(static i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ISpawnData<>));

    // Decision 307: a threshold on a stat, a condition's scope and a modifier's stat are judged
    // over every unit the block holding them reaches (Holders): when none can ever hold the stat,
    // from its data or gaining its trait in play, nor have the level, the item doesn't bind, said
    // and left out (decision 281), the `while` whole, the modifier alone. A block no unit holds
    // isn't judged, as a named trait nothing includes isn't checked (decision 292).
    private void CheckHolders(
        Action<SourceRange, string> unbound,
        Action<SourceRange, string, string> news,
        Action<SourceRange, string, string> kept
    )
    {
        // A `while` left out may be the only one granting a linked trait (decision 305): the
        // `while`s again, with what can still be gained, until none goes; then the modifiers. An
        // average with nothing to average goes too, and a read of a zone it gave with it
        // (decisions 310 and 329): the averages are taken again each turn. So does a hook that can
        // never fire (decisions 343 and 345), which may be the only one adding a trait.
        SortedSet<int> anywhere;
        Dictionary<int, HashSet<(Type Section, int Index)>> gains;
        bool removed;
        CheckSharedTraits(unbound, news);
        TakeTypeShared();
        CheckAverageLines(unbound, news);
        var said = new HashSet<WhileRule>(); // looked up only (D2): a `while` a type can't evaluate, said once
        do
        {
            anywhere = Gainable();
            gains = Gains(anywhere);
            TakeTypeShared();
            removed = LeaveOutDeafHooks(anywhere, gains, unbound);
            removed |= CheckAverageStats(anywhere, gains, unbound);
            TakeAverages();
            // A `while` left out may be the only one giving a type a trait with an average: on its units then.
            removed |= CheckAverageLines(unbound, news);
            foreach (var (section, index, own) in WrittenBlocks())
            {
                var holders = Holders(section, index, anywhere, prefabs: true);
                if (section == typeof(TraitEntry))
                {
                    var types = TypeHolders(index);
                    holders.AddRange(types);
                    foreach (var rule in own.Whiles)
                    {
                        if (types.Count > 0 && !WhileRule.EvaluatedOnType(rule) && said.Add(rule))
                        {
                            kept(
                                rule.At,
                                "while on a type granting to another receiver (no evaluation yet)",
                                "This `while` runs on a type holding its trait through `shared` (decision 331) and grants to another receiver (decision 242): not evaluated there yet"
                            );
                        }
                    }
                }
                if (holders.Count == 0)
                    continue;
                var who = HoldersText(section, index);
                removed |= own.Whiles.RemoveAll(rule => Unbound(rule, holders, who, gains, anywhere, unbound)) > 0;
            }
            // Decision 287: a `shared` `while` runs on its type.
            foreach (var (section, index, shared) in SharedBlocks())
            {
                var types = TypesHolding(section, index)
                    .AsValueEnumerable()
                    .Select(static t => new Holder(t, [], Type: true))
                    .ToList();
                var who = HoldersText(section, index);
                removed |= shared.Whiles.RemoveAll(rule => Unbound(rule, types, who, gains, anywhere, unbound)) > 0;
            }
        } while (removed);
        foreach (var (section, index, own) in WrittenBlocks())
        {
            var holders = Holders(section, index, anywhere, prefabs: true);
            if (section == typeof(TraitEntry))
                holders.AddRange(TypeHolders(index));
            if (holders.Count == 0)
                continue;
            var who = HoldersText(section, index);
            own.RemoveLines<ModifierData>(line => Inert(line, holders, who));
        }
        // Decision 332: a `shared` modifier acts where its stat lives, on the units below for now.
        foreach (var (section, index, shared) in SharedBlocks())
        {
            var types = TypesHolding(section, index)
                .AsValueEnumerable()
                .Select(static t => new Holder(t, [], Type: true))
                .ToList();
            var who = HoldersText(section, index);
            shared.RemoveLines<ModifierData>(line => Inert(line, types, who));
        }

        bool Inert((ModifierData Data, ulong Written, SourceRange At) line, List<Holder> holders, string who)
        {
            var stat = line.Data.Stat.Stat;
            if (holders.AsValueEnumerable().Any(h => Reaches(h, stat, gains, anywhere)))
                return false;
            unbound(
                line.At,
                $"`{ModifiersText(line)}`: `{stat}` is on no unit {who}: it can never apply (decision 307). This modifier is left out (decision 281)."
            );
            return true;
        }
    }

    // Decisions 288 and 289: what a type would hold through `shared` that it can't yet: a named trait
    // declaring stats (a type's own, e1-0d), new; or carrying a game's trait, by that trait's
    // sharing: `Never`, it acts on each unit (a warning), else new. Said at the include in the
    // block or the grant, which is left out; a grant's game traits are refused where grants are
    // checked (decision 154).
    private void CheckSharedTraits(Action<SourceRange, string> unbound, Action<SourceRange, string, string> news)
    {
        var traitTable = _tables[typeof(TraitEntry)];
        foreach (var (_, _, shared) in SharedBlocks())
        {
            shared.Includes.RemoveAll(include => Unshareable(include.Trait, include.At, grant: false));
            foreach (var traits in SelfGrants(shared))
                traits.Includes.RemoveAll(include => Unshareable(include.Trait, include.At, grant: true));
        }

        bool Unshareable(int root, SourceRange at, bool grant)
        {
            var reached = new SortedSet<int>();
            Reach(root, reached);
            foreach (var trait in reached)
            {
                var through = trait == root ? "" : $" (through `{traitTable.Keys[trait]}`)";
                if (grant || OwnTraitsOf(typeof(TraitEntry), trait) is not { } traits)
                    continue;
                foreach (var shape in TraitShapes)
                {
                    if (shape.ReadInShared || shape.Type == typeof(StatData) || !shape.Has(traits))
                        continue;
                    if (shape.Sharing == Sharing.Never)
                    {
                        unbound(
                            at,
                            $"`{traitTable.Keys[root]}`{through} holds `{shape.Key}`, which acts on each unit, never on a type as one (decision 289): include it in `traits`. This include is left out (decision 281)."
                        );
                    }
                    else
                    {
                        news(
                            at,
                            $"{shape.Key} in a trait held through shared",
                            $"`{traitTable.Keys[root]}`{through} holds `{shape.Key}`, which isn't implemented yet on a type holding it through `shared` (decision 289). This include is left out until then"
                        );
                    }
                    return true;
                }
            }
            return false;
        }
    }

    // Decision 307 on one `while`: true, said, when a threshold or a scope of its condition, or a
    // modifier its grant gives its subject, can never hold on any of its holders.
    private bool Unbound(
        WhileRule rule,
        List<Holder> holders,
        string who,
        Dictionary<int, HashSet<(Type Section, int Index)>> gains,
        SortedSet<int> anywhere,
        Action<SourceRange, string> unbound
    )
    {
        var text = rule.Text(this, design: true);
        var units = holders.AsValueEnumerable().Any(static h => !h.Type);
        // Decision 331: what a type reads, named as the type: `` `skeleton (factions)` ``.
        var types = TypesText(holders);
        foreach (var op in rule.When)
        {
            // A threshold reads a unit's own stat, or a template's value at a scope or on a type
            // holding the `while` (decision 336): its own stat or its average of a stat with zones.
            if (
                op.Code is ConditionCode.AtLeast or ConditionCode.Below
                && op.Threshold.Stat is { Shape: not null } stat
                && !holders.AsValueEnumerable().Any(h => CanRead(h, op.Scope ?? WhileScope.Self, stat, gains))
            )
            {
                var read = op.Scope ?? WhileScope.Self;
                unbound(
                    rule.At,
                    read.Kind == WhileScope.ScopeKind.Self && units
                        ? $"`{text}`: `{stat}` is on no unit {who}: this threshold can never be true (decision 220). {DataReader.LeftOutWhile} is left out (decision 281)."
                        : $"`{text}`: no level gives {(read.Kind == WhileScope.ScopeKind.Self ? types : units ? $"the `{read.Text(this)}` of any unit {who}" : $"the `{read.Text(this)}` of {types}")} a value of `{stat}`, its own or an average of a stat with zones (decisions 330 and 336): this threshold can never be true. {DataReader.LeftOutWhile} is left out (decision 281)."
                );
                return true;
            }
            if (
                op.Scope is { Kind: WhileScope.ScopeKind.Relative, Section: { } level } scope
                && !holders.AsValueEnumerable().Any(h => ChainHas(h.Entry, level))
            )
            {
                unbound(
                    rule.At,
                    units
                        ? $"`{text}`: no unit {who} has a `{scope.Text(this)}` (decision 241): this condition can never be true. {DataReader.LeftOutWhile} is left out (decision 281)."
                        : $"`{text}`: {types} has no `{scope.Text(this)}` (decision 241): this condition can never be true. {DataReader.LeftOutWhile} is left out (decision 281)."
                );
                return true;
            }
            if (UnaveragedZone(op, holders) is { } zone)
            {
                var reader =
                    op.Scope is null or { Kind: WhileScope.ScopeKind.Self } ? types
                    : units ? $"the `{op.Scope.Text(this)}` of any unit {who}"
                    : $"the `{op.Scope.Text(this)}` of {types}";
                unbound(
                    rule.At,
                    $"`{text}`: `{zone.Name}` is a zone of `{zone.Stat}`, which no level averages for {reader} (decision 329): this condition can never be true. {DataReader.LeftOutWhile} is left out (decision 281)."
                );
                return true;
            }
        }
        foreach (var grant in rule.Grants)
        {
            if (grant.Receiver.Kind != WhileScope.ScopeKind.Self)
                continue; // another receiver: not evaluated yet (decision 242)
            foreach (var line in grant.Traits.LinesOf<ModifierData>())
            {
                var stat = line.Data.Stat.Stat;
                if (holders.AsValueEnumerable().Any(h => Reaches(h, stat, gains, anywhere)))
                    continue;
                unbound(
                    rule.At,
                    $"`{text}`: its grant's `{ModifiersText(line)}` is on a stat no unit {who} holds, `{stat}`: it can never apply (decision 307). {DataReader.LeftOutWhile} is left out (decision 281)."
                );
                return true;
            }
        }
        return false;
    }

    // Decision 305: each linked trait, with the entries whose units can gain it in play: those
    // holding a `while` that grants it to its subject, or a hook adding it to its subject (decision 348).
    private Dictionary<int, HashSet<(Type Section, int Index)>> Gains(SortedSet<int> anywhere)
    {
        var gains = new Dictionary<int, HashSet<(Type, int)>>(); // looked up only (D2)
        var linked = LinkedTraits();
        foreach (var (section, index, own) in WrittenBlocks())
        {
            var granted = new SortedSet<int>();
            foreach (var rule in own.Whiles)
            {
                foreach (var grant in rule.Grants)
                {
                    if (grant.Receiver.Kind != WhileScope.ScopeKind.Self)
                        continue;
                    foreach (var (trait, _) in grant.Traits.Includes)
                        Reach(trait, granted);
                }
            }
            AddedTo(own, granted);
            granted.IntersectWith(linked);
            if (granted.Count == 0)
                continue;
            var holders = Holders(section, index, anywhere, prefabs: true);
            foreach (var trait in granted)
            {
                if (!gains.TryGetValue(trait, out var entries))
                    gains.Add(trait, entries = []);
                foreach (var holder in holders)
                    entries.Add(holder.Entry);
            }
        }
        return gains;
    }

    // A unit of the holder's entry holds the stat: its chain includes the stat's trait, or it can
    // gain that trait in play (decision 305).
    private bool HoldsStat(Holder holder, Stat stat, Dictionary<int, HashSet<(Type Section, int Index)>> gains)
    {
        if (stat.Shape is null || !_tables[typeof(TraitEntry)].TryIndex(TraitOfStat(stat.Key), out var trait))
            return true; // a stat naming none: said where it's written, and left out
        return holder.Traits.Contains(trait)
            || (gains.TryGetValue(trait, out var entries) && entries.Contains(holder.Entry));
    }

    // A holder's modifier on the stat applies somewhere: a unit holding the stat, or a type with a
    // unit below holding it (decision 332: through the units below, a type's own stats coming with e1-0d).
    private bool Reaches(
        Holder holder,
        Stat stat,
        Dictionary<int, HashSet<(Type Section, int Index)>> gains,
        SortedSet<int> anywhere
    ) =>
        holder.Type
            ? OwnsStat(holder.Entry, stat.Index)
                || Holders(holder.Entry.Section, holder.Entry.Index, anywhere)
                    .AsValueEnumerable()
                    .Any(u => HoldsStat(u, stat, gains))
            : HoldsStat(holder, stat, gains);

    // The types among the holders, as a message names them: `skeleton (factions)`, or a list.
    private string TypesText(List<Holder> holders)
    {
        var names = holders
            .AsValueEnumerable()
            .Where(static h => h.Type)
            .Select(h => $"`{KeyAt(h.Entry.Section, h.Entry.Index)} ({Shape(h.Entry.Section).Key})`")
            .ToArray();
        return names.Length == 1 ? names[0] : $"none of {string.Join(", ", names)}";
    }

    /// <summary>What <paramref name="section"/>'s entry <paramref name="index"/> holds through <c>shared</c>; null for nothing.</summary>
    internal TypeShared? TypeSharedOf(Type section, int index) => _typeShared.GetValueOrDefault((section, index));

    // The types holding a shared block: its entry, or every entry of its section for the section's own (decision 285).
    private List<(Type Section, int Index)> TypesHolding(Type section, int index) =>
        index >= 0
            ? [(section, index)]
            : [.. ValueEnumerable.Range(0, _tables[section].Keys.Count).Select(i => (section, i))];

    // Decisions 272 and 331: what each type holds through `shared`: what its blocks include, then
    // what the `while`s running on it (its blocks', and those of every trait it holds) can grant it
    // in play, until nothing more comes; each trait with what it includes.
    private void TakeTypeShared()
    {
        _typeShared.Clear();
        TypesGain = false;
        foreach (var (section, index, shared) in SharedBlocks())
        {
            foreach (var type in TypesHolding(section, index))
            {
                if (!_typeShared.TryGetValue(type, out var held))
                    _typeShared.Add(type, held = new TypeShared([], [], []));
                foreach (var (trait, _) in shared.Includes)
                {
                    held.Named.Add(trait);
                    Reach(trait, held.Static);
                }
                foreach (var rule in shared.Whiles)
                    held.Rules.Add((section, index, rule));
            }
        }
        // Decision 348: what effects add at a type, it can gain in play as a grant (decisions 346
        // and 272): a `shared` hook's on the type; a hook with a type's scope at its holders' level;
        // a named trait's hook on a type holding it. Until nothing more is gained.
        var anywhere = Gainable();
        var units = UnitHolders(anywhere, Gains(anywhere));
        var taken = new Dictionary<(Type, int), SortedSet<int>>(); // the traits whose `while`s and hooks are taken; looked up only (D2)
        bool grew;
        do
        {
            grew = false;
            foreach (var (section, index, own) in WrittenBlocks())
            {
                foreach (var entry in BlockUnits(section, index, units))
                    grew |= GainAt(own, new Holder(entry, []), unit: true);
            }
            foreach (var (section, index, shared) in SharedBlocks())
            {
                foreach (var type in TypesHolding(section, index))
                    grew |= GainAt(shared, new Holder(type, [], Type: true), unit: false);
            }
            foreach (var table in _ordered) // D2: the data's order
            {
                for (var i = 0; i < table.Keys.Count; i++)
                {
                    if (_typeShared.GetValueOrDefault((table.Shape.Type, i)) is not { } held)
                        continue;
                    if (!taken.TryGetValue((table.Shape.Type, i), out var done))
                        taken.Add((table.Shape.Type, i), done = []);
                    foreach (var trait in held.Static.AsValueEnumerable().Concat(held.Gainable).ToArray())
                    {
                        if (!done.Add(trait))
                            continue;
                        if (OwnTraitsOf(typeof(TraitEntry), trait) is not { } own)
                            continue;
                        foreach (var rule in own.Whiles)
                            held.Rules.Add((typeof(TraitEntry), trait, rule));
                        grew |= GainAt(own, new Holder((table.Shape.Type, i), [], Type: true), unit: false);
                    }
                    foreach (var (_, _, rule) in held.Rules)
                    {
                        if (!WhileRule.EvaluatedOnType(rule))
                            continue; // never holds on a type: grants nothing
                        foreach (var trait in GrantedTraits(rule))
                            grew |= Gain((table.Shape.Type, i), trait);
                    }
                }
            }
        } while (grew);
        foreach (var held in _typeShared.Values) // D2: each set on its own, whatever the order
            held.Gainable.ExceptWith(held.Static);

        // A block's `add: { traits }` at the type its holder reaches: a type holder's own when
        // unscoped, else the level at the scope; a unit's unscoped adds are its own (AddedTo), its
        // scoped ones at its level; a permanent modifier's the same, its line's hidden trait no
        // named one (decision 253). True when a type gained something new.
        bool GainAt(TraitsData block, Holder holder, bool unit)
        {
            var any = false;
            foreach (var hook in block.Hooks)
            {
                foreach (var effect in hook.Effects)
                {
                    if (effect.TraitsAdded is null && effect is not Effect<AddModifier>)
                        continue;
                    if (unit && effect.Scope.Kind == WhileScope.ScopeKind.Self)
                        continue;
                    if (TemplateAt(holder, effect.Scope) is not { } type)
                        continue; // a level its chain lacks (decision 241): nothing there
                    TypesGain = true;
                    if (effect.TraitsAdded is not { } traits)
                        continue;
                    foreach (var id in traits)
                        any |= Gain(type, id.Index);
                }
            }
            return any;
        }

        // The type can gain the trait, with what it includes, unless it holds it from load.
        bool Gain((Type Section, int Index) type, int trait)
        {
            if (!_typeShared.TryGetValue(type, out var held))
                _typeShared.Add(type, held = new TypeShared([], [], []));
            if (held.Static.Contains(trait))
                return false;
            var count = held.Gainable.Count;
            Reach(trait, held.Gainable);
            return held.Gainable.Count != count;
        }
    }

    // What a `shared` block holds by name from load: its own includes and its section's block's,
    // each with what it includes (decision 333).
    private SortedSet<int> SharedIncludes(Type section, int index)
    {
        var held = new SortedSet<int>();
        foreach (var block in new[] { index >= 0 ? SharedOf(section, index) : null, SharedBlockOf(section) })
        {
            foreach (var (trait, _) in block?.Includes ?? [])
                Reach(trait, held);
        }
        return held;
    }

    /// <summary>
    /// The stats a type holds as its own (decision 288): those the named traits it holds through
    /// <c>shared</c> declare, by key, each with the trait declaring it and whether it's held from
    /// load (else while the trait is, gained in play); in the stats' order.
    /// </summary>
    internal List<(int Stat, int Trait, bool Static)> OwnStatsOf(Type section, int index)
    {
        var stats = new List<(int Stat, int Trait, bool Static)>();
        if (_typeShared.GetValueOrDefault((section, index)) is not { } held)
            return stats;
        foreach (var trait in held.Static)
        {
            foreach (var key in DeclaredStats(trait))
                stats.Add((key, trait, true));
        }
        foreach (var trait in held.Gainable)
        {
            foreach (var key in DeclaredStats(trait))
                stats.Add((key, trait, false));
        }
        // D2: by stat. One trait declares each (`DeclaredStats`), held from load or gainable, never
        // both (`TakeTypeShared`): no two of one stat.
        stats.Sort(static (a, b) => a.Stat.CompareTo(b.Stat));
        return stats;
    }

    /// <summary>
    /// A type's own stat as it starts (decision 288): its trait's declaration, with what the type's
    /// <c>shared</c> blocks tune of it field by field (decision 283), its entry's winning over its
    /// section's (decision 285), and what the traits it holds from load tune of it, under those
    /// (decision 298).
    /// </summary>
    internal StatData OwnStat(Type section, int index, int stat, int trait) =>
        OwnStatWritten(section, index, stat, trait).Data;

    // A type's own stat as it starts, with the fields some level writes, a bit each (decision 292).
    private (StatData Data, ulong Written) OwnStatWritten(Type section, int index, int stat, int trait)
    {
        var merged = default(StatData);
        ulong written = 0;
        void Take(TraitValues<StatData>? values)
        {
            for (var k = 0; k < (values?.Items.Length ?? 0); k++)
            {
                if (values!.Items[k].Key.Index != stat) // !: no items without it
                    continue;
                foreach (var field in StatFields)
                {
                    var bit = StatData.Bit(field.Member);
                    if ((values.ItemsWritten[k].Written & bit) == 0 || (written & bit) != 0)
                        continue;
                    field.Merge(ref merged, in values.Items[k].Data, targetWrote: false);
                    written |= bit;
                }
            }
        }
        Take(SharedOf(section, index)?.Find<StatData>());
        Take(SharedBlockOf(section)?.Find<StatData>());
        foreach (var tuner in OwnStatTuners(section, index, stat, trait))
            Take(_traits.GetValueOrDefault((typeof(TraitEntry), tuner))?.Find<StatData>());
        Take(_traits.GetValueOrDefault((typeof(TraitEntry), trait))?.Find<StatData>()); // its declaration
        return (merged, written);
    }

    // The traits a type holds from load tuning one of its own stats, but the one declaring it
    // (decision 283), the more specific first (decision 298): one reaching another's reaches more.
    private List<int> OwnStatTuners(Type section, int index, int stat, int trait)
    {
        var tuners = new List<(int Trait, int Reached)>();
        foreach (var held in TypeSharedOf(section, index)?.Static ?? [])
        {
            if (held == trait || TuneOf(held, stat) is null)
                continue;
            var reached = new SortedSet<int>();
            Reach(held, reached);
            tuners.Add((held, reached.Count));
        }
        tuners.Sort(
            static (a, b) => a.Reached != b.Reached ? b.Reached.CompareTo(a.Reached) : a.Trait.CompareTo(b.Trait)
        );
        return [.. tuners.AsValueEnumerable().Select(static t => t.Trait)];
    }

    // What a named trait writes of a stat, with the fields written and where; null for nothing.
    private (ulong Written, SourceRange At)? TuneOf(int trait, int stat)
    {
        if (_traits.GetValueOrDefault((typeof(TraitEntry), trait))?.Find<StatData>() is not { } tunes)
            return null;
        for (var k = 0; k < tunes.Items.Length; k++)
        {
            if (tunes.Items[k].Key.Index == stat)
                return tunes.ItemsWritten[k];
        }
        return null;
    }

    // Decision 298 at a type: two traits it holds tuning one field of its own stat, neither reaching
    // the other's, unless its `shared` blocks or a trait reaching both write the field themselves,
    // which win over them (decision 292). The two and the field, the first such in the traits' and
    // the fields' order; null for none.
    private (int First, int Second, string Field)? OwnStatCollision(Type section, int index, int stat, int trait)
    {
        ulong blocks = 0;
        foreach (var block in new[] { SharedOf(section, index), SharedBlockOf(section) })
        {
            var tunes = block?.Find<StatData>();
            for (var k = 0; k < (tunes?.Items.Length ?? 0); k++)
            {
                if (tunes!.Items[k].Key.Index == stat) // !: no items without it
                    blocks |= tunes.ItemsWritten[k].Written;
            }
        }
        var tuners = OwnStatTuners(section, index, stat, trait);
        for (var a = 0; a < tuners.Count; a++)
        {
            var reached = new SortedSet<int>();
            Reach(tuners[a], reached);
            for (var b = a + 1; b < tuners.Count; b++)
            {
                if (reached.Contains(tuners[b]))
                    continue; // the more specific's wins
                var both = TuneOf(tuners[a], stat)!.Value.Written & TuneOf(tuners[b], stat)!.Value.Written & ~blocks; // !: both tune it
                // The more specific come first: only one before these two can reach both.
                for (var above = 0; above < a && both != 0; above++)
                {
                    var below = new SortedSet<int>();
                    Reach(tuners[above], below);
                    if (below.Contains(tuners[a]) && below.Contains(tuners[b]))
                        both &= ~TuneOf(tuners[above], stat)!.Value.Written; // !: it tunes it
                }
                foreach (var field in StatFields)
                {
                    if ((both & StatData.Bit(field.Member)) != 0)
                        return (tuners[a], tuners[b], field.Name);
                }
            }
        }
        return null;
    }

    // A stat's fields, as a tune merges them (decision 292).
    private static IReadOnlyList<FieldShape<StatData>> StatFields => ((TraitShape<StatData>)StatData.Trait).TypedFields;

    // True when the type holds the stat as its own (decision 288), from load or gained in play.
    private bool OwnsStat((Type Section, int Index) type, int stat) =>
        OwnStatsOf(type.Section, type.Index).AsValueEnumerable().Any(s => s.Stat == stat);

    // Decision 336: the value a template has of a stat, its own or its average; an average of a
    // stat with no zones has no value yet (decision 330).
    private TemplateValue ValueOf((Type Section, int Index) template, Stat stat)
    {
        if (OwnsStat(template, stat.Index))
            return TemplateValue.Own;
        if (!AveragesOf(template.Section, template.Index).AsValueEnumerable().Any(a => a.Stat == stat.Index))
            return TemplateValue.None;
        return IsGauge(stat) ? TemplateValue.Average : TemplateValue.Zoneless;
    }

    // What a template has of a stat, a threshold at its scope reading it (decision 336).
    private enum TemplateValue
    {
        None,
        Own,
        Average,
        Zoneless,
    }

    // The types holding a named trait through `shared` (decision 331), each a holder its `while`s run on.
    private List<Holder> TypeHolders(int trait)
    {
        var holders = new List<Holder>();
        foreach (var table in _ordered) // D2: the data's order
        {
            for (var i = 0; i < table.Keys.Count; i++)
            {
                if (_typeShared.GetValueOrDefault((table.Shape.Type, i)) is { } held && held.Holds(trait))
                    holders.Add(new Holder((table.Shape.Type, i), [], Type: true));
            }
        }
        return holders;
    }

    // True when some type's `shared` block includes the named trait by name (decision 346): one it
    // holds only through another's include, a `remove` there can't take.
    private bool IncludedInShared(int trait) =>
        _typeShared.Values.AsValueEnumerable().Any(held => held.Named.Contains(trait)); // D2: whether any, whatever the order

    // Decision 348: the entries whose units can hold each named trait, never every unit as
    // `anywhere` counts them for what a trait carries: their data's (its chain's includes), a
    // zone's and what it includes (the units holding its gauge's stat), and what a block's grants or
    // hooks give its subject (the units holding that block), until nothing more is held.
    private Dictionary<int, HashSet<(Type Section, int Index)>> UnitHolders(
        SortedSet<int> anywhere,
        Dictionary<int, HashSet<(Type Section, int Index)>> gains
    )
    {
        var who = new Dictionary<int, HashSet<(Type, int)>>(); // looked up only (D2)
        for (var t = 0; t < _tables[typeof(TraitEntry)].Keys.Count; t++)
            who[t] = [.. Holders(typeof(TraitEntry), t, []).AsValueEnumerable().Select(static h => h.Entry)];
        for (var g = 0; g < _gauges.Length; g++)
        {
            if (_gauges[g].ZoneTraits.Length == 0)
                continue; // a gauge written with no zone, said where it's written
            var stat = GaugeStat(g);
            (Type, int)[] holding =
            [
                .. Holders(typeof(TraitEntry), _gauges[g].ZoneTraits[0], anywhere)
                    .AsValueEnumerable()
                    .Where(h => HoldsStat(h, stat, gains))
                    .Select(static h => h.Entry),
            ];
            foreach (var zone in _gauges[g].ZoneTraits)
            {
                var reach = new SortedSet<int>();
                Reach(zone, reach);
                foreach (var trait in reach)
                    who[trait].UnionWith(holding);
            }
        }
        bool grew;
        do
        {
            grew = false;
            foreach (var (section, index, own) in WrittenBlocks())
            {
                var given = new SortedSet<int>();
                foreach (var rule in own.Whiles)
                {
                    foreach (var trait in GrantedTraits(rule))
                        Reach(trait, given);
                }
                AddedTo(own, given);
                if (given.Count == 0)
                    continue;
                var holders = BlockUnits(section, index, who);
                foreach (var trait in given)
                {
                    var count = who[trait].Count;
                    who[trait].UnionWith(holders);
                    grew |= who[trait].Count != count;
                }
            }
        } while (grew);
        return who;
    }

    // The entries whose units hold a block, in the data's order (D2): a named trait's, those that can
    // hold it (UnitHolders); another's, those below its entry or of its section.
    private List<(Type Section, int Index)> BlockUnits(
        Type section,
        int index,
        Dictionary<int, HashSet<(Type Section, int Index)>> units
    )
    {
        if (section != typeof(TraitEntry))
            return [.. Holders(section, index, []).AsValueEnumerable().Select(static h => h.Entry)];
        var holding = units[index];
        var ordered = new List<(Type, int)>();
        foreach (var table in _ordered)
        {
            for (var i = 0; i < table.Keys.Count; i++)
            {
                if (holding.Contains((table.Shape.Type, i)))
                    ordered.Add((table.Shape.Type, i));
            }
        }
        return ordered;
    }

    /// <summary>True when an effect can add a trait at a type (decision 348): the sim keeps the types' side even with no `shared` block.</summary>
    internal bool TypesGain { get; private set; }

    // True for a named trait some type holds through `shared` (decision 331).
    internal bool TypeHeld(int trait)
    {
        foreach (var table in _ordered) // D2: the data's order
        {
            for (var i = 0; i < table.Keys.Count; i++)
            {
                if (_typeShared.GetValueOrDefault((table.Shape.Type, i)) is { } held && held.Holds(trait))
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// A template's averages (decisions 310 and 313 to 315): the stats its own level's lines and
    /// its chain's give it, from load or in play (decisions 317 and 328), each by its key among the
    /// stats, with how it counts (its own line's way, the default for what the levels above give
    /// it), in the stats' order; empty for none.
    /// </summary>
    internal IReadOnlyList<(int Stat, AverageBy By)> AveragesOf(Type section, int index) =>
        _averages.TryGetValue((section, index), out var averages)
            ? [.. averages.AsValueEnumerable().Select(static a => (a.Stat, a.By))]
            : [];

    /// <summary>A template's averages with where each comes from (decisions 317 and 328), in the stats' order; empty for none.</summary>
    internal IReadOnlyList<AverageEntry> AverageEntriesOf(Type section, int index) =>
        _averages.TryGetValue((section, index), out var averages) ? averages : [];

    // A level's own average lines, each with what holds it there (decisions 314, 317 and 328): its
    // entry's `shared`, then its section's (decision 285: the section's block is each entry's own
    // level, the entry's winning), then the named traits its type holds through `shared` from load,
    // then those it can gain in play, then the grants of the `while`s running on it.
    private IEnumerable<(AverageData Data, int Trait, WhileRule? Rule)> LevelAverages(Type section, int index)
    {
        foreach (var (line, _, _) in SharedOf(section, index)?.LinesOf<AverageData>() ?? [])
            yield return (line, -1, null);
        foreach (var (line, _, _) in SharedBlockOf(section)?.LinesOf<AverageData>() ?? [])
            yield return (line, -1, null);
        if (_typeShared.GetValueOrDefault((section, index)) is not { } held)
            yield break;
        foreach (var trait in held.Static)
        {
            foreach (var (line, _, _) in OwnTraitsOf(typeof(TraitEntry), trait)?.LinesOf<AverageData>() ?? [])
                yield return (line, -1, null);
        }
        foreach (var trait in held.Gainable)
        {
            foreach (var (line, _, _) in OwnTraitsOf(typeof(TraitEntry), trait)?.LinesOf<AverageData>() ?? [])
                yield return (line, trait, null);
        }
        foreach (var (_, _, rule) in held.Rules)
        {
            if (!WhileRule.EvaluatedOnType(rule))
                continue; // never holds on a type
            foreach (var grant in rule.Grants)
            {
                if (grant.Receiver.Kind != WhileScope.ScopeKind.Self)
                    continue;
                foreach (var (line, _, _) in grant.Traits.LinesOf<AverageData>())
                    yield return (line, -1, rule);
            }
        }
    }

    // Decision 314: an average written on a level gives every template below it theirs, from load
    // or while its holder holds it there (decision 317).
    private void TakeAverages()
    {
        _averages.Clear();
        foreach (var table in _ordered)
        {
            if (!table.Shape.HoldsBlock)
                continue;
            for (var i = 0; i < table.Keys.Count; i++)
            {
                var sources = new List<(int Stat, AverageSource Source)>();
                var stats = new SortedSet<int>(); // D2: in the stats' order
                (Type Section, int Index)? at = (table.Shape.Type, i);
                for (var steps = 0; at is { } level && steps <= _links.Count; steps++) // an `is` cycle, reported, ends
                {
                    foreach (var (line, trait, rule) in LevelAverages(level.Section, level.Index))
                    {
                        if (line.Stat.Shape is null)
                            continue;
                        stats.Add(line.Stat.Index);
                        sources.Add((line.Stat.Index, new AverageSource(level, trait, rule, line.By, Own: steps == 0)));
                    }
                    at = _links.TryGetValue(level, out var link) ? (link.Section, link.Index) : null;
                }
                // Decision 335: a stat the type holds as its own has no average there.
                stats.ExceptWith(
                    OwnStatsOf(table.Shape.Type, i).AsValueEnumerable().Select(static s => s.Stat).ToArray()
                );
                if (stats.Count == 0)
                    continue;
                var averages = new List<AverageEntry>();
                foreach (var stat in stats)
                {
                    AverageSource[] of =
                    [
                        .. sources.AsValueEnumerable().Where(s => s.Stat == stat).Select(static s => s.Source),
                    ];
                    // Decision 315: its own line counts its way, the levels a line gives an average the default.
                    var own = of.AsValueEnumerable()
                        .Where(static s => s.Own && s.Static)
                        .Select(static s => s.By)
                        .ToArray();
                    averages.Add(
                        new AverageEntry(stat, own.Length > 0 ? own[0] ?? AverageBy.Templates : AverageBy.Templates, of)
                    );
                }
                _averages[(table.Shape.Type, i)] = averages;
            }
        }
    }

    // Every shared block written, an entry's or a section's (at -1), in the data's order.
    internal List<(Type Section, int Index, TraitsData Shared)> SharedBlocks()
    {
        var blocks = new List<(Type, int, TraitsData)>();
        foreach (var table in _ordered)
        {
            if (!table.Shape.HoldsShared)
                continue;
            if (SharedBlockOf(table.Shape.Type) is { } block)
                blocks.Add((table.Shape.Type, -1, block));
            for (var i = 0; i < table.Keys.Count; i++)
            {
                if (SharedOf(table.Shape.Type, i) is { } shared)
                    blocks.Add((table.Shape.Type, i, shared));
            }
        }
        return blocks;
    }

    // An average line as the data writes it: `average: happiness.value`.
    private string AverageText((AverageData Data, ulong Written, SourceRange At) line) =>
        $"{AverageData.Trait.Key}: {AverageData.Trait.LineText(in line.Data, line.Written, this)}";

    // An average of a stat with no zones waits for its reader (decision 330), and one in a block
    // only units hold has nothing below it (decision 328), each left out; a named trait a type holds
    // through `shared` averages for that type (decision 331). True when one went.
    private bool CheckAverageLines(Action<SourceRange, string> unbound, Action<SourceRange, string, string> news)
    {
        var removed = false;
        foreach (var (_, _, shared) in SharedBlocks())
        {
            removed |= shared.RemoveLines<AverageData>(line => Zoneless(line, news));
            foreach (var traits in SelfGrants(shared))
                removed |= traits.RemoveLines<AverageData>(line => Zoneless(line, news));
        }
        foreach (var (section, index, own) in WrittenBlocks())
        {
            var typeHeld = section == typeof(TraitEntry) && TypeHeld(index);
            removed |= own.RemoveLines<AverageData>(line => typeHeld ? Zoneless(line, news) : UnitsOnly(line, unbound));
            foreach (var traits in SelfGrants(own))
            {
                removed |= traits.RemoveLines<AverageData>(line =>
                    typeHeld ? Zoneless(line, news) : UnitsOnly(line, unbound)
                );
            }
        }
        return removed;
    }

    // What a block's `while`s grant their subject, block by block.
    private static IEnumerable<TraitsData> SelfGrants(TraitsData block)
    {
        foreach (var rule in block.Whiles)
        {
            foreach (var grant in rule.Grants)
            {
                if (grant.Receiver.Kind == WhileScope.ScopeKind.Self)
                    yield return grant.Traits;
            }
        }
    }

    // Decision 330: an average of a stat with no zones has no reader yet: new, left out.
    private bool Zoneless(
        (AverageData Data, ulong Written, SourceRange At) line,
        Action<SourceRange, string, string> news
    )
    {
        if (line.Data.Stat.Shape is null || IsGauge(line.Data.Stat))
            return false;
        news(
            line.At,
            "average of a stat with no zones (decision 330)",
            $"`{AverageText(line)}` isn't implemented yet: `{line.Data.Stat}` has no zones, and an average of one has no reader yet (decision 330)"
        );
        return true;
    }

    // Decision 328: an average in a block only units hold, gained in play or not, averages nothing.
    private bool UnitsOnly((AverageData Data, ulong Written, SourceRange At) line, Action<SourceRange, string> unbound)
    {
        unbound(
            line.At,
            $"`{AverageText(line)}`: only units hold this block, and a unit has nothing below it to average (decision 328): write it in a type's `shared`. This average is left out (decision 281)."
        );
        return true;
    }

    // Decision 310: a line whose stat no unit below its level can hold has nothing to average.
    private bool CheckAverageStats(
        SortedSet<int> anywhere,
        Dictionary<int, HashSet<(Type Section, int Index)>> gains,
        Action<SourceRange, string> unbound
    )
    {
        var removed = false;
        foreach (var (section, index, shared) in SharedBlocks())
        {
            var units = Holders(section, index, anywhere);
            // Decision 335: counting templates, a type below owning the stat is a part, its own value.
            var owners = Holders(section, index, anywhere, prefabs: true)
                .AsValueEnumerable()
                .Where(h => index >= 0 ? h.Entry != (section, index) : h.Entry.Section != section)
                .ToList();
            var who = HoldersText(section, index);
            removed |= shared.RemoveLines<AverageData>(line => Nothing(line, units, who, owners));
            foreach (var traits in SelfGrants(shared))
                removed |= traits.RemoveLines<AverageData>(line => Nothing(line, units, who, owners));
        }
        // Decision 331: a named trait a type holds through `shared`, over the units below those types.
        var traitTable = _tables[typeof(TraitEntry)];
        foreach (var (section, index, own) in WrittenBlocks())
        {
            if (section != typeof(TraitEntry))
                continue;
            var types = TypeHolders(index);
            if (types.Count == 0)
                continue;
            var units = types
                .AsValueEnumerable()
                .SelectMany(t => Holders(t.Entry.Section, t.Entry.Index, anywhere))
                .ToList();
            // Decision 335, as a type's own block: a type below one holding it, owning the stat, is a part.
            var owners = types
                .AsValueEnumerable()
                .SelectMany(t =>
                    Holders(t.Entry.Section, t.Entry.Index, anywhere, prefabs: true)
                        .AsValueEnumerable()
                        .Where(h => h.Entry != t.Entry)
                        .ToArray()
                )
                .ToList();
            var who = $"below a type holding `{traitTable.Keys[index]}`";
            removed |= own.RemoveLines<AverageData>(line => Nothing(line, units, who, owners));
            foreach (var traits in SelfGrants(own))
                removed |= traits.RemoveLines<AverageData>(line => Nothing(line, units, who, owners));
        }
        return removed;

        bool Nothing(
            (AverageData Data, ulong Written, SourceRange At) line,
            List<Holder> units,
            string who,
            List<Holder>? owners = null
        )
        {
            var stat = line.Data.Stat;
            if (stat.Shape is null || units.AsValueEnumerable().Any(h => HoldsStat(h, stat, gains)))
                return false;
            if (
                line.Data.By is not AverageBy.Units
                && owners?.AsValueEnumerable().Any(h => OwnsStat(h.Entry, stat.Index)) == true
            )
            {
                return false;
            }
            unbound(
                line.At,
                $"`{AverageText(line)}`: `{stat}` is on no unit {who}: there's nothing to average (decision 310). This average is left out (decision 281)."
            );
            return true;
        }
    }

    // A stat split into zones: one an average of can be read (decision 330).
    private bool IsGauge(Stat stat) => _gauges.AsValueEnumerable().Any(g => g.Key == stat.Index);

    // Decision 329: a zone read at a template's scope that no holder's template there averages: the
    // zone, by its name, and its stat; null for any other leaf.
    private (string Name, Stat Stat)? UnaveragedZone(ConditionOp op, List<Holder> holders)
    {
        var scope = op.Scope ?? WhileScope.Self;
        // Unscoped, a type reads its own average's zone (decision 331); a unit, its own zone: not judged.
        if (scope.Kind == WhileScope.ScopeKind.Self && holders.AsValueEnumerable().Any(static h => !h.Type))
            return null;
        var trait = op.Code switch
        {
            ConditionCode.Has => op.Trait,
            ConditionCode.Zones => Math.Max(op.Range.Min, op.Range.Max), // either bound's zone: one gauge
            _ => -1,
        };
        if (trait < 0 || !ZoneOf(trait, out var zone))
            return null;
        var stat = _gauges[zone.Gauge].Key;
        var averaged = scope.Kind switch
        {
            WhileScope.ScopeKind.Named => Averages(scope.Section!, scope.Index), // !: a named scope names its template
            WhileScope.ScopeKind.Self or WhileScope.ScopeKind.Type => holders
                .AsValueEnumerable()
                .Any(h => Averages(h.Entry.Section, h.Entry.Index)), // the unit's own type, or the type itself
            _ => holders
                .AsValueEnumerable()
                .Any(h =>
                    ChainAt(h.Entry, scope.Section!) is { } template && Averages(template.Section, template.Index)
                ), // !: a relative scope has its section
        };
        return averaged ? null : (_tables[typeof(TraitEntry)].Keys[trait], _gauges[zone.Gauge].Stat);

        // Its average, or its own stat, whose zones are its (decisions 288 and 335).
        bool Averages(Type section, int index) =>
            AveragesOf(section, index).AsValueEnumerable().Any(a => a.Stat == stat) || OwnsStat((section, index), stat);
    }

    // The template a holder reads at a scope: its own entry for a type holding it unscoped, or for
    // `type`; its chain's entry of a relative scope's section; a named one. Null where its chain
    // lacks the level (decision 241), or for a unit read unscoped (its own stat, not a template's).
    private (Type Section, int Index)? TemplateAt(Holder holder, WhileScope scope) =>
        scope.Kind switch
        {
            WhileScope.ScopeKind.Self => holder.Type ? holder.Entry : null,
            WhileScope.ScopeKind.Type => holder.Entry,
            WhileScope.ScopeKind.Named => (scope.Section!, scope.Index), // !: a named scope names its template
            _ => ChainAt(holder.Entry, scope.Section!), // !: a relative scope has its section
        };

    // A threshold on the stat can hold for the holder: its own stat on a unit, read unscoped;
    // else the template's value it reads (decision 336).
    private bool CanRead(
        Holder holder,
        WhileScope scope,
        Stat stat,
        Dictionary<int, HashSet<(Type Section, int Index)>> gains
    ) =>
        scope.Kind == WhileScope.ScopeKind.Self && !holder.Type
            ? HoldsStat(holder, stat, gains)
            : TemplateAt(holder, scope) is { } template
                && ValueOf(template, stat) is TemplateValue.Own or TemplateValue.Average;

    // The entry of `section` in an entry's chain; null when it has none.
    private (Type Section, int Index)? ChainAt((Type Section, int Index) entry, Type section)
    {
        (Type Section, int Index)? at = entry;
        for (var steps = 0; at is { } level && steps <= _links.Count; steps++)
        {
            if (level.Section == section)
                return level;
            at = _links.TryGetValue(level, out var link) ? (link.Section, link.Index) : null;
        }
        return null;
    }

    // The entry's chain has an entry of `section`: a unit of it has that level (decision 241).
    private bool ChainHas((Type Section, int Index) entry, Type section) => ChainAt(entry, section) is not null;

    // Who can hold a block, as a message names them: those with a named trait, those below a
    // section's own block (decision 285), those below an entry.
    private string HoldersText(Type section, int index) =>
        section == typeof(TraitEntry) ? $"with `{KeyAt(section, index)}`"
        : index < 0 ? $"below `{AllOf(section)}`"
        : $"below `{KeyAt(section, index)} ({Shape(section).Key})`";

    // An entry that can hold a `while`, with its chain's traits (what a grant of them adds nothing to).
    // `Type` for a type holding it through `shared`: its `while`s then run on the type (decision 331).
    private readonly record struct Holder((Type Section, int Index) Entry, SortedSet<int> Traits, bool Type = false);

    // The entries that can hold a `while` written in the block of `section`'s `index`, of the
    // sections whose entries are things in the world (a template is never one), or with
    // `prefabs` of every section with prefabs (decision 307: anything spawned from one can hold
    // it): those below that entry (any of the section's, for its own block at -1), or whose
    // chain includes that named trait (every one, when a unit can gain it in play).
    private List<Holder> Holders(Type section, int index, SortedSet<int> anywhere, bool prefabs = false)
    {
        var holders = new List<Holder>();
        foreach (var table in _ordered)
        {
            if (prefabs ? !table.Shape.OfTemplates : !Spawns(table.Shape.Type))
                continue;
            for (var i = 0; i < table.Keys.Count; i++)
            {
                var traits = new SortedSet<int>();
                var below = false;
                foreach (var level in Chain((table.Shape.Type, i)))
                {
                    below |= level == (section, index) || (index < 0 && level.Section == section);
                    foreach (var (trait, _) in OwnTraitsOf(level.Section, level.Index)?.Includes ?? [])
                        Reach(trait, traits);
                    foreach (var (trait, _) in BlockOf(level.Section)?.Includes ?? [])
                        Reach(trait, traits);
                }
                var holds = section == typeof(TraitEntry) ? traits.Contains(index) || anywhere.Contains(index) : below;
                if (holds)
                    holders.Add(new Holder((table.Shape.Type, i), traits));
            }
        }
        return holders;
    }

    // A switch on one stat: on from `Enter` and staying on while past `Stay`, upward (`at_least`, a
    // range's lower bound) or downward (`below`, a range's upper bound), in sim units.
    private readonly record struct Switch(Stat Stat, bool Upward, long Enter, long Stay, long Margin);

    // The switches a leaf reads on its subject's own stats: a threshold's, a range of zones' bounds.
    private List<Switch> Switches(ConditionOp op)
    {
        var switches = new List<Switch>();
        if (op.Scope is { Kind: not WhileScope.ScopeKind.Self })
            return switches;
        if (op.Code is ConditionCode.AtLeast or ConditionCode.Below && op.Threshold.Stat is { } stat)
        {
            var (_, bound, margin) = op.Threshold;
            switches.Add(
                op.Code == ConditionCode.AtLeast
                    ? new Switch(stat, true, bound, bound - margin, margin)
                    : new Switch(stat, false, bound, bound + margin, margin)
            );
            return switches;
        }
        var range = op.Code switch
        {
            ConditionCode.Zones => op.Range,
            ConditionCode.Has when ZoneOf(op.Trait, out _) => (op.Trait, op.Trait),
            _ => (-1, -1),
        };
        var zones = ZoneRange(range);
        if (zones.Length == 0 || !ZoneOf(zones[0], out var low) || !ZoneOf(zones[^1], out var high))
            return switches;
        var gaugeStat = GaugeStat(low.Gauge);
        var bounds = GaugeZones(low.Gauge);
        var m = GaugeMargin(low.Gauge);
        if (low.Zone > 0)
            switches.Add(new Switch(gaugeStat, true, bounds[low.Zone].Value, bounds[low.Zone].Value - m, m));
        if (high.Zone < bounds.Length - 1)
        {
            var next = bounds[high.Zone + 1].Value;
            switches.Add(new Switch(gaugeStat, false, next - m, next, m)); // back in below its margin, out from the bound
        }

        return switches;
    }

    // A modifier on the value of `stat`, a resolved stat (two unresolved ones aren't one).
    private static bool OnValueOf(in ModifierData modifier, Stat stat) =>
        modifier.Part == StatPart.Value
        && modifier.Stat.Stat.Shape is { } trait
        && trait == stat.Shape
        && modifier.Stat.Stat.Index == stat.Index;

    // Decision 325: a modifier line as people read it, `modifiers: { stat: hunger.value, flat: -20 }`.
    private string ModifiersText((ModifierData Data, ulong Written, SourceRange At) line) =>
        $"{ModifierData.Trait.Key}: {ModifierData.Trait.LineText(in line.Data, line.Written, this)}";

    // Adds every line trait's lines `from` writes to `into`'s (decisions 153 and 318).
    private void AddLines(TraitsData into, TraitsData from)
    {
        foreach (var shape in TraitShapes)
            shape.AddLines(into, from);
    }

    // The message for a leaf of `rule` that would flicker on `holder`; null when it doesn't.
    private string? Flicker(WhileRule rule, ConditionOp op, bool negated, Holder holder)
    {
        foreach (var sw in Switches(op))
        {
            if (sw.Stat.Shape is null)
                continue; // a stat naming none: said and left out at load, nothing to read
            // The holder's chain's own value modifiers on the stat, then what the grants add.
            long baseFlat = 0,
                basePercent = 0;
            foreach (var level in Chain(holder.Entry))
            {
                foreach (var (modifier, _, _) in TraitsOf(level.Section, level.Index)?.LinesOf<ModifierData>() ?? [])
                {
                    if (OnValueOf(modifier, sw.Stat))
                    {
                        baseFlat += modifier.Flat;
                        basePercent += modifier.Percent;
                    }
                }
            }
            long flat = 0,
                percent = 0;
            var granted = new SortedSet<int>();
            foreach (var grant in rule.Grants)
            {
                if (grant.Receiver.Kind != WhileScope.ScopeKind.Self)
                    continue;
                foreach (var (modifier, _, _) in grant.Traits.LinesOf<ModifierData>())
                {
                    if (OnValueOf(modifier, sw.Stat))
                    {
                        flat += modifier.Flat;
                        percent += modifier.Percent;
                    }
                }
                foreach (var (trait, _) in grant.Traits.Includes)
                    Reach(trait, granted);
            }
            foreach (var trait in granted)
            {
                if (holder.Traits.Contains(trait))
                    continue; // its chain has it already: granting it adds nothing (decision 219)
                foreach (var (modifier, _, _) in OwnTraitsOf(typeof(TraitEntry), trait)?.LinesOf<ModifierData>() ?? [])
                {
                    if (OnValueOf(modifier, sw.Stat))
                    {
                        flat += modifier.Flat;
                        percent += modifier.Percent;
                    }
                }
            }
            if (flat == 0 && percent == 0)
                continue;
            if (100 + basePercent <= 0)
                continue; // the value as read is 0 whatever the grant: nothing moves
            var check = new FlickerCheck(sw.Upward, sw.Enter, sw.Stay, baseFlat, basePercent, flat, percent, negated);
            var center = (sw.Enter * 100 / (100 + basePercent)) - baseFlat;
            var reach =
                (
                    2
                    * (
                        Math.Abs(sw.Enter - sw.Stay)
                        + Math.Abs(flat)
                        + Math.Abs(baseFlat)
                        + (
                            (Math.Abs(percent) + Math.Abs(basePercent))
                            * (Math.Abs(sw.Enter) + Math.Abs(flat) + Math.Abs(baseFlat))
                            / 100
                        )
                    )
                ) + 4;
            if (check.Lowest(center - reach, center + reach) is { } raw)
            {
                return $"`{rule.Text(this, design: true)}`: its grants move `{sw.Stat}` by {DesignUnits.Stat(FlickerCheck.Long(check.Read(raw, true) - check.Read(raw, false)))} at {DesignUnits.Stat(FlickerCheck.Long(check.Read(raw, false)))}, past its margin of {DesignUnits.Stat(sw.Margin)}: it would switch every tick (decision 221). Widen the margin or change the grant.";
            }
        }

        return null;
    }

    /// <summary>
    /// Decision 221's numbers for one bound of a `while`'s condition, on one holder: the value as
    /// read with the grant in or out (decision 152), the chain's own modifiers on the stat
    /// (<paramref name="BaseFlat"/>, <paramref name="BasePercent"/>) and what the grants add.
    /// </summary>
    internal readonly record struct FlickerCheck(
        bool Upward,
        long Enter,
        long Stay,
        long BaseFlat,
        long BasePercent,
        long Flat,
        long Percent,
        bool Negated
    )
    {
        /// <summary>The value as read at <paramref name="raw"/>, the grant in or out; in Int128, as the search reads its window's far ends.</summary>
        public Int128 Read(long raw, bool holding) =>
            ((Int128)raw + BaseFlat + (holding ? Flat : 0))
            * (100 + Math.Max(-100, BasePercent + (holding ? Percent : 0)))
            / 100;

        /// <summary>Whether the `while` holds after a tick at <paramref name="raw"/>, from <paramref name="on"/>: its grant in while it holds (out, under a `not`).</summary>
        public bool Next(long raw, bool on)
        {
            var value = Read(raw, on ^ Negated);
            var bound = on ? Stay : Enter;
            return Upward ? value >= bound : value < bound;
        }

        /// <summary>
        /// The lowest raw value from <paramref name="low"/> to <paramref name="high"/> at which the
        /// `while` switches every tick, null when none does. It does exactly when a tick turns it on
        /// from off and off from on: a two-tick cycle, whichever state it starts in. Each of those is
        /// monotone in the raw value (the value as read never falls as it grows, its multiplier being
        /// at least 0, and each is one comparison of it with a bound), so each holds on a run that
        /// reaches an end of the window, and the values that flicker are one run: its ends are found
        /// by halving, in steps of the window's log, not one per value (a `percent: 1000000` grant
        /// took the loader 6 s, the most the reader takes a minute).
        /// </summary>
        public long? Lowest(long low, long high)
        {
            var check = this; // a struct's lambdas can't read `this`
            if (Run(low, high, raw => check.Next(raw, false)) is not var (lowOn, highOn))
                return null;
            if (Run(low, high, raw => !check.Next(raw, true)) is not var (lowOff, highOff))
                return null;
            var first = Math.Max(lowOn, lowOff);
            return first <= Math.Min(highOn, highOff) ? first : null;
        }

        /// <summary>A value of the message, within a long whatever the window read.</summary>
        public static long Long(Int128 value) => (long)Int128.Clamp(value, long.MinValue, long.MaxValue);

        // Where a predicate monotone in the raw value holds from low to high: a run that reaches one
        // end of the window, all of it, or none (null).
        private static (long Low, long High)? Run(long low, long high, Func<long, bool> holds)
        {
            bool atLow = holds(low),
                atHigh = holds(high);
            if (atLow == atHigh)
                return atLow ? (low, high) : null;
            // One end holds and the other not: the edge is between them, halved down to two
            // neighbours, `last` as the low end, `next` as the high end.
            long last = low,
                next = high;
            while (next - last > 1)
            {
                var middle = last + ((next - last) / 2);
                if (holds(middle) == atLow)
                    last = middle;
                else
                    next = middle;
            }
            return atLow ? (low, last) : (next, high);
        }
    }

    /// <summary>The most `while` steps a chain may take: all settle within the tick (decision 223).</summary>
    internal const int MaxChain = 8;

    // Decision 223: the longest chain of `while`s from each trait, in steps (a grant read by another
    // `while`), the graph having no cycle; one deeper than MaxChain is an error at its first grant.
    private static void CheckChains(
        List<(int Trait, SourceRange At, bool Rule)>[] edges,
        IReadOnlyList<string> keys,
        Action<SourceRange, string> error
    )
    {
        var depth = new int[edges.Length];
        var next = new int[edges.Length]; // where the deepest chain goes from each trait, -1 at its end
        var at = new SourceRange[edges.Length];
        var done = new bool[edges.Length];
        int Depth(int trait)
        {
            if (done[trait])
                return depth[trait];
            done[trait] = true;
            next[trait] = -1;
            foreach (var (to, where, rule) in edges[trait])
            {
                var steps = Depth(to) + (rule ? 1 : 0);
                if (steps <= depth[trait])
                    continue;
                depth[trait] = steps;
                next[trait] = to;
                at[trait] = where;
            }
            return depth[trait];
        }
        var reported = new bool[edges.Length];
        for (var t = 0; t < edges.Length; t++)
        {
            if (Depth(t) <= MaxChain || reported[t])
                continue;
            // The last node is the start of the `while`s reading no trait: not a trait, no key.
            var chain = new List<string>();
            for (var on = t; on >= 0; on = next[on])
            {
                if (on < keys.Count)
                    chain.Add(keys[on]);
                reported[on] = true; // the chain's later traits: reported with this one
            }
            var head = t < keys.Count ? $"`{keys[t]}`" : "A `while` reading no trait";
            error(
                at[t],
                $"{head} starts a chain of {depth[t]} `while` steps: {string.Join(" → ", chain)}. At most {MaxChain} settle in a tick (decision 223): shorten it."
            );
        }
    }

    /// <summary>
    /// The traits of an entry (decision 166): what an inspector shows, a presenter's or the
    /// <c>traits</c> command's; see <see cref="TraitTree(string, string)"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The id comes from another load of the data.</exception>
    public IReadOnlyList<TraitLine> TraitTree<T>(Id<T> id)
        where T : struct, ISectionData<T> => TraitTree(T.Shape.Key, Key(id))!; // !: an id of this data names an entry

    /// <summary>The traits of the entry at <paramref name="index"/> in <paramref name="section"/>; see <see cref="TraitTree(string, string)"/>.</summary>
    internal IReadOnlyList<TraitLine> TraitTree(Type section, int index)
    {
        var table = _tables[section];
        return TraitTree(table.Shape.Key, table.Keys[index])!; // !: an entry of this data
    }

    /// <summary>
    /// The line of a zone's trait in a unit's list (decision 178): its key, its source the zone's
    /// gauge, its traits below it as a named trait's are.
    /// </summary>
    internal TraitLine ZoneLine(int gauge, int zone)
    {
        var trait = _gauges[gauge].ZoneTraits[zone];
        var name = _tables[typeof(TraitEntry)].Keys[trait];
        var children = OwnTraitsOf(typeof(TraitEntry), trait) is { } traits
            ? Block(traits, name, name, [], [], [], repeat: false)
            : [];
        return new TraitLine(name, $"zone of {GaugeKey(gauge)}", children, false);
    }

    /// <summary>
    /// A template's watched average in its trait list (decision 243): the zone's line, as a unit's,
    /// its source the average with its value and units; <c>no units</c> with none (decision 239).
    /// </summary>
    internal TraitLine AverageLine(int gauge, int zone, long value, int count)
    {
        var key = GaugeKey(gauge);
        return zone < 0
            ? new TraitLine($"{key}: no units", $"average of {key}", [], false)
            : ZoneLine(gauge, zone) with
            {
                Source = string.Create(
                    CultureInfo.InvariantCulture,
                    $"average of {key}, {DesignUnits.Stat(value)} over {count} unit(s)"
                ),
            };
    }

    /// <summary>
    /// A template's own stat in its trait list (decisions 288 and 334): its zone's line, as a unit's,
    /// its source the stat with its value as read; a stat with no zones (or before its first tick),
    /// its value alone; <c>not held</c> while the trait it comes with isn't (a stat gained in play).
    /// </summary>
    internal TraitLine OwnStatLine(string stat, int gauge, int zone, long? value)
    {
        if (value is not { } read)
            return new TraitLine($"{stat}: not held", $"own {stat}", [], false);
        var text = DesignUnits.Stat(read);
        return gauge < 0 || zone < 0
            ? new TraitLine($"{stat}: {text}", $"own {stat}", [], false)
            : ZoneLine(gauge, zone) with
            {
                Source = $"own {stat}, {text}",
            };
    }

    /// <summary>
    /// Where a <c>while</c> holding on a unit comes from (decision 214): its condition and the
    /// block writing it, <c>when { has: furious }, from brute (families)</c>.
    /// </summary>
    internal string WhileSource(WhileRule rule, Type section, int index) =>
        index < 0
            ? $"{rule.Text(this, design: true)}, from {AllOf(section)}"
            : $"{rule.Text(this, design: true)}, from {KeyAt(section, index)} ({Shape(section).Key})";

    /// <summary>Where a section's own block's lines come from (decision 285): <c>all units</c>.</summary>
    internal string AllOf(Type section) => $"all {Shape(section).Key}";

    /// <summary>
    /// The lines a holding <c>while</c>'s grants to the unit write themselves (decision 325), one
    /// each, from <paramref name="source"/>. Grants to another receiver aren't the unit's: not listed.
    /// </summary>
    internal IEnumerable<TraitLine> GrantLines(WhileRule rule, string source)
    {
        foreach (var grant in rule.Grants)
        {
            if (grant.Receiver.Kind != WhileScope.ScopeKind.Self)
                continue;
            foreach (var line in LineTexts(grant.Traits, source, repeat: false))
                yield return line;
        }
    }

    // Decision 325: each line of every line trait a block writes, as written, from `source`; lines
    // add up, so none is ever replaced (a repeated block's are marked so).
    private IEnumerable<TraitLine> LineTexts(TraitsData traits, string source, bool repeat, Unused? unused = null)
    {
        foreach (var shape in TraitShapes)
        {
            List<int> stats = unused is null ? [] : LineStats(shape, traits);
            var i = 0;
            foreach (var (text, _) in shape.LineTexts(traits, this))
            {
                var stat = i < stats.Count ? stats[i] : -1;
                i++;
                var off =
                    unused is not null
                    && stat >= 0
                    && (shape == AverageData.Trait ? unused.Averages : unused.Modifiers).Contains(stat);
                yield return new TraitLine($"{shape.Key}: {text}", source, [], repeat || off);
            }
        }
    }

    // The stat of each average's or modifier's line, in the order its shape lists them; none for another shape.
    private static List<int> LineStats(TraitShape shape, TraitsData traits)
    {
        if (shape == AverageData.Trait)
            return [.. traits.LinesOf<AverageData>().AsValueEnumerable().Select(static l => l.Data.Stat.Index)];
        if (shape == ModifierData.Trait)
            return [.. traits.LinesOf<ModifierData>().AsValueEnumerable().Select(static l => l.Data.Stat.Stat.Index)];
        return [];
    }

    // Decisions 332 and 335 in a type's tree: the stats on which a line doesn't act where it's shown,
    // an average's (the entry holds the stat as its own) and a modifier's (a level between holds it);
    // and, in a level above's `shared` block, its fields (decision 334: its own stats' and traits').
    private sealed record Unused(HashSet<int> Averages, HashSet<int> Modifiers, bool Fields);

    /// <summary>The traits a holding <c>while</c> grants the unit itself, by index: those its grant blocks name.</summary>
    internal static IEnumerable<int> GrantedTraits(WhileRule rule) =>
        rule
            .Grants.AsValueEnumerable()
            .Where(static g => g.Receiver.Kind == WhileScope.ScopeKind.Self)
            .SelectMany(static g => g.Traits.Includes)
            .Select(static include => include.Trait)
            .ToArray();

    /// <summary>
    /// A permanent modifier's line as a trait list shows it held (decision 356), in the form a
    /// <c>modifiers</c> line takes, <c>modifiers: { stat: combatant.attack, flat: 1 }</c>, with its sources.
    /// </summary>
    internal TraitLine ModifierLine(Effect<AddModifier> line, IEnumerable<string> sources) =>
        new(ModifiersText((line.Data.Modifier, line.Written, line.At)), string.Join("; ", sources), [], false);

    /// <summary>
    /// A trait a unit holds through <c>while</c>s (decision 219): its key once, its sources
    /// (every <c>while</c> granting it) joined, its traits below it as a named trait's are.
    /// </summary>
    internal TraitLine GrantedLine(int trait, IEnumerable<string> sources)
    {
        var name = KeyAt(typeof(TraitEntry), trait);
        var children = OwnTraitsOf(typeof(TraitEntry), trait) is { } traits
            ? Block(traits, name, name, [], [], [], repeat: false)
            : [];
        return new TraitLine(name, string.Join("; ", sources), children, false);
    }

    /// <summary>
    /// The traits of the entry <paramref name="key"/> of the section <paramref name="section"/>
    /// (decision 166): its own traits, each named trait it includes as a tree, then its section's own
    /// block (decision 285) unless an entry of its own section up its chain holds it, then the same
    /// up its <c>is</c> chain: one line per field written (decision 295), each with its source, a
    /// field written nearer the entry marking it replaced (decisions 165 and 292); null when there's
    /// no such entry.
    /// </summary>
    internal IReadOnlyList<TraitLine>? TraitTree(string section, string key)
    {
        var table = _ordered.AsValueEnumerable().FirstOrDefault(t => t.Shape.Key == section && !t.Shape.Single);
        if (table is null || !table.TryIndex(key, out var index))
            return null;
        var lines = new List<TraitLine>();
        var written = new HashSet<string>(StringComparer.Ordinal); // what's written nearer the entry: what replaces
        (Type Section, int Index)? at = (table.Shape.Type, index);
        var first = true;
        // Decisions 332 and 335: an average of a stat the entry holds as its own isn't taken; a
        // `shared` modifier on a stat a level above it holds as its own, from load, acts there.
        var ownStats = OwnStatsOf(table.Shape.Type, index);
        var unused = new Unused([.. ownStats.AsValueEnumerable().Select(static s => s.Stat)], [], Fields: false);
        for (var steps = 0; at is { } level && steps <= _links.Count; steps++) // an `is` cycle ends, as everywhere
        {
            if (!first)
            {
                var above = OwnStatsOf(level.Section, level.Index).AsValueEnumerable().Where(static s => s.Static);
                unused = unused with
                {
                    Modifiers = [.. unused.Modifiers, .. above.Select(static s => s.Stat)], // D2: a set union, the same whatever the order
                    Fields = true, // a level above's `shared` fields are its own stats' and traits', never the entry's
                };
            }
            var source = first
                ? "own"
                : $"{_tables[level.Section].Keys[level.Index]} ({_tables[level.Section].Shape.Key})";
            if (OwnTraitsOf(level.Section, level.Index) is { } own)
            {
                var here = new HashSet<string>(StringComparer.Ordinal);
                lines.AddRange(Block(own, source, first ? null : source, written, here, [], repeat: false));
                written.UnionWith(here); // D2: a set union, the same whatever the order
            }
            // Decision 285: the section's own block, just above the section's topmost entry of the chain.
            if (BlockOf(level.Section) is { } block && HoldsBlockItself(level.Section, level.Index))
            {
                var all = AllOf(level.Section);
                var here = new HashSet<string>(StringComparer.Ordinal);
                lines.AddRange(Block(block, all, all, written, here, [], repeat: false));
                written.UnionWith(here);
            }
            // Decisions 272 and 333: what the level holds through `shared`, the entry's and its
            // section's, every unit below pointing to it: its lines add up, it replaces nothing.
            var level0 = first ? "shared" : $"{source} shared";
            foreach (
                var (shared, from) in new[]
                {
                    (SharedOf(level.Section, level.Index), level0),
                    (SharedBlockOf(level.Section), $"{AllOf(level.Section)} shared"),
                }
            )
            {
                if (shared is not null)
                    lines.AddRange(Block(shared, from, from, [], [], [], repeat: false, unused));
            }
            // Decision 334: its own stats, each by the trait declaring it.
            if (first)
            {
                var names = KeyNames(StatData.Trait);
                foreach (var (stat, trait, held) in ownStats)
                {
                    var by = KeyAt(typeof(TraitEntry), trait);
                    lines.Add(new TraitLine($"own stat: {names[stat]}", held ? by : $"{by}, while held", [], false));
                }
            }
            first = false;
            at = _links.TryGetValue(level, out var link) ? (link.Section, link.Index) : null;
        }

        return lines;
    }

    // A block's own traits, then its includes as trees: a field (decision 295) in `before` (nearer
    // the entry) or written earlier in the block is replaced; what this block writes goes into `here`. Its
    // traits come from `source`; its includes are included by `includer`, or by the entry itself.
    // A trait reached again within the same level (a diamond) is counted once by the sim (decision
    // 165): `shown` holds those already listed, and a `repeat`'s modifiers are marked as not counted.
    private List<TraitLine> Block(
        TraitsData traits,
        string source,
        string? includer,
        HashSet<string> before,
        HashSet<string> here,
        HashSet<int> shown,
        bool repeat,
        Unused? unused = null
    )
    {
        var lines = new List<TraitLine>();
        foreach (var (label, text) in FieldLines(traits))
        {
            var off = unused is { Fields: true }; // what it includes too: held by the type, its own stats' and traits'
            lines.Add(new TraitLine(text, source, [], off || before.Contains(label) || here.Contains(label)));
            here.Add(label);
        }
        // Lines add up (decisions 153 and 318): never replaced, but where they don't act (332, 335).
        lines.AddRange(LineTexts(traits, source, repeat, unused));
        // Decision 196: each `while`, its grants below it (they're held only while it's true: never replacing).
        foreach (var rule in traits.Whiles)
        {
            var granted = new List<TraitLine>();
            foreach (var grant in rule.Grants)
            {
                // Its traits granted, not included; a block for another receiver under a line naming it (decision 212).
                var block = Block(grant.Traits, source, "granted", [], [], [], repeat, unused);
                if (grant.Receiver.Kind == WhileScope.ScopeKind.Self)
                    granted.AddRange(block);
                else
                    granted.Add(new TraitLine($"to {grant.Receiver.Text(this)}", source, block, false));
            }
            lines.Add(new TraitLine($"while: {rule.Text(this, design: true)}", source, granted, false));
        }
        // Decision 248: each hook, its effects below it in order; a level above's `shared` hook fires
        // on that type, never on the entry (decision 271).
        foreach (var hook in traits.Hooks)
        {
            var off = unused is { Fields: true };
            List<TraitLine> effects =
            [
                .. hook.Effects.AsValueEnumerable().Select(e => new TraitLine(e.Text(this), source, [], off)),
            ];
            lines.Add(new TraitLine($"{Hook.Prefix}{hook.Event}", source, effects, off));
        }
        var ids = Ids<TraitEntry>().ToArray();
        foreach (var (trait, _) in traits.MergeOrder ?? traits.Includes) // as they merge (decision 298)
        {
            var inner = new HashSet<string>(StringComparer.Ordinal);
            var name = Key(ids[trait]);
            var again = !shown.Add(trait);
            var children = OwnTraitsOf(typeof(TraitEntry), trait) is { } included
                ? Block(included, name, name, Union(before, here), inner, shown, repeat || again, unused)
                : [];
            lines.Add(new TraitLine(name, includer is null ? "included" : $"included by {includer}", children, false));
            here.UnionWith(inner); // D2: a set union, the same whatever the order
        }

        return lines;
    }

    // D2: set unions, the same whatever the order.
    private static HashSet<string> Union(HashSet<string> a, HashSet<string> b)
    {
        var union = new HashSet<string>(a, StringComparer.Ordinal);
        union.UnionWith(b);
        return union;
    }

    // Each field a block writes, in design units, one line each (decision 295):
    // (`hunger.stats.value.start`, `hunger.stats.value.start: 80`); a trait or key written with no
    // field, its name alone.
    private List<(string Label, string Text)> FieldLines(TraitsData traits)
    {
        var lines = new List<(string, string)>();
        foreach (var shape in TraitShapes)
        {
            if (shape.Lines)
                continue; // decision 325: a line each, not a line per field
            var dump = new DataDump(this, design: true); // decision 226: what people read
            shape.Dump(traits, shape.Key, dump);
            var items = new List<(string Path, string Value)>();
            foreach (var line in dump.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var colon = line.IndexOf(':', StringComparison.Ordinal);
                var path = line[..colon];
                if (shape.KeyedBy is not null && KeyedLine(shape, path) is var (key, fields))
                    path = fields is null ? shape.KeyPath(key) : $"{shape.KeyPath(key)}.{fields}"; // `hunger.stats.value.start`
                items.Add((path, line[(colon + 1)..].Trim()));
            }
            var depth = shape.KeyedBy is null ? 1 : 2; // `mobile`, or `needs.hunger`: a value
            for (var i = 0; i < items.Count; i++)
            {
                var (path, value) = items[i];
                if (value.Length > 0)
                {
                    lines.Add((path, $"{path}: {value}"));
                    continue;
                }
                // A value's own line, kept only when it writes no field.
                var written = items
                    .AsValueEnumerable()
                    .Skip(i + 1)
                    .Any(item => item.Path.StartsWith(path + ".", StringComparison.Ordinal));
                if (!written && path.Split('.').Length >= depth)
                    lines.Add((path, path));
            }
        }

        return lines;
    }

    // A keyed trait's line in the dump, `stats."hunger.value".start` (a key with a dot quoted, decision
    // 119), as its key and the field after it; null for a line of no key.
    private (string Key, string? Field)? KeyedLine(TraitShape trait, string path)
    {
        var prefix = $"{trait.Key}.";
        if (!path.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        var rest = path[prefix.Length..];
        foreach (var name in KeyNames(trait))
        {
            var written = DataDump.Key(name);
            if (rest == written)
                return (name, null);
            if (rest.StartsWith($"{written}.", StringComparison.Ordinal))
                return (name, rest[(written.Length + 1)..]);
        }
        return null;
    }

    // `needs.joy.start`, or `mobile.speed` for a trait holding one value, `hunger.stats.value.start` for a stat.
    private string Written(TraitShape trait, int key, int field) =>
        key < 0
            ? $"{trait.Key}.{trait.FieldName(field)}"
            : $"{trait.KeyPath(KeyNames(trait)[key])}.{trait.FieldName(field)}";

    /// <summary>True when <paramref name="id"/> is this load's id of the entry at <paramref name="index"/> in <paramref name="section"/>.</summary>
    internal bool Owns(Type section, int index, object id) =>
        _tables.TryGetValue(section, out var table) && table.Owns(index, id);

    /// <summary>
    /// The entry keyed <paramref name="entry"/> of the section keyed <paramref name="section"/>, by its section's type, its
    /// index and this load's id object: what a save's start names it by (decision 77, #304). False when the data has none.
    /// </summary>
    internal bool TryEntry(string section, string entry, out Type type, out int index, out object id)
    {
        foreach (var table in _ordered)
        {
            if (table.Shape.Key != section || !table.TryIndex(entry, out index))
                continue;
            type = table.Shape.Type;
            id = table.IdAt(index);
            return true;
        }
        (type, index, id) = (typeof(void), -1, new object());
        return false;
    }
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

    /// <summary>What the game's checks said of the data as a whole (<see cref="DataCheck.Note"/>), in the order said.</summary>
    public IReadOnlyList<string> Notes => Found.Notes;

    internal Diagnostics Found { get; }
}

/// <summary>
/// What a game's <c>Check</c> reports with (decision 94): errors at the place of one of the entry's
/// fields, or of one id in an id map; a one-block section's at its key, <c>map:</c>, whatever it names.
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

    /// <summary>
    /// An error at a field of the entry: <c>check.Error(nameof(Recruits), "...")</c>. A one-block section's lands at its
    /// key, <c>map:</c>, whichever field it names.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="member"/> isn't one of the entry's fields.</exception>
    public void Error(string member, string message) => _diagnostics.Error(At(member, -1), message);

    /// <summary>
    /// An error at one id of an id map field: <c>check.Error(nameof(Recruits), unit, "...")</c>. A one-block section's
    /// lands at its key.
    /// </summary>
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

    /// <summary>
    /// A warning at a field of the entry, for what the data can be used with but probably didn't mean:
    /// <c>check.Warning(nameof(Cost), "...")</c>. A Release build fails on it, a Debug one lists it (decision 307). A
    /// one-block section's lands at its key.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="member"/> isn't one of the entry's fields.</exception>
    public void Warning(string member, string message) => _diagnostics.Warning(At(member, -1), message);

    /// <summary>
    /// Says something of the data as a whole, no error nor warning, for the designer: <c>check</c> prints it after the
    /// diagnostics, "2 kinds of movement for routes: walk (point), walk with large" (decision 474). The language server
    /// shows none. Said once: a section's check says it at its first entry.
    /// </summary>
    public void Note(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        _diagnostics.Note(message);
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
