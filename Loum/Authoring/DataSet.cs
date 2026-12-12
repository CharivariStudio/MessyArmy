namespace Loum.Authoring;

/// <summary>A section the game's code declares: its name, and whether it's one block or entries keyed by id.</summary>
/// <param name="Single">
/// True for a section that is one block across all files (<c>sim:</c>); false for a section of
/// entries keyed by id (<c>units:</c>), which may spread over several files.
/// </param>
internal sealed record SectionLayout(string Name, bool Single);

/// <summary>One entry of a section: a family, a unit, a building...</summary>
/// <param name="Key">The id as written, for messages pointing at it.</param>
/// <param name="Fields">The entry's fields; empty for an entry written with nothing under it.</param>
internal sealed record DataEntry(string Section, string Id, DataValue Key, DataMap Fields)
{
    /// <summary>
    /// Where the entry is written, as messages name it: <c>units.grunt</c>, or for a zone's trait
    /// its zone, <c>traits.heat.zones.freezing</c> (decision 180).
    /// </summary>
    public string Shown { get; init; } = $"{Section}.{Id}";
}

/// <summary>
/// The game data: every <c>*.yaml</c> of a folder, merged (decision 70). Any file may hold any
/// sections, and a section of entries may spread over several files. A section of entries writes
/// them under <c>types:</c>, beside its own block of traits, <c>traits:</c>, and its
/// <c>look_schema:</c> (decision 285): <c>units: { traits: {...}, types: { grunt: {...} } }</c>.
/// An id is unique within its section across all files, and entries come in ordinal order of
/// their ids, so which file holds an entry changes nothing. A section the code doesn't declare is
/// reported as new.
/// </summary>
internal sealed class DataSet
{
    /// <summary>The key a section's entries are written under (decision 285).</summary>
    public const string Types = "types";

    /// <summary>The key of a section's own block of traits, which each of its entries holds (decision 285).</summary>
    public const string Block = "traits";

    /// <summary>The key of a type's shared block (decisions 271 and 327): a section's beside `types:`, an entry's beside `traits:`.</summary>
    public const string Shared = "shared";

    /// <summary>
    /// The key of the job layers (decision 513), top first: beside `types:` in Loum's `jobs:` alone,
    /// `jobs: { layers: [ need, task ], types: {...} }`.
    /// </summary>
    public const string Layers = "layers";

    private readonly Dictionary<string, List<DataEntry>> _entries;
    private readonly Dictionary<string, (DataValue Key, DataMap? Fields)> _singles;
    private readonly Dictionary<string, (DataValue Key, DataNode Schema)> _lookSchemas;
    private readonly Dictionary<string, (DataValue Key, DataNode Traits)> _blocks;
    private readonly Dictionary<string, (DataValue Key, DataNode Traits)> _sharedBlocks;
    private readonly Dictionary<string, (DataValue Key, DataNode Layers)> _layers;
    private readonly Dictionary<string, SectionLayout> _shapes;

    private DataSet(
        Dictionary<string, List<DataEntry>> entries,
        Dictionary<string, (DataValue Key, DataMap? Fields)> singles,
        Dictionary<string, (DataValue Key, DataNode Schema)> lookSchemas,
        Dictionary<string, (DataValue Key, DataNode Traits)> blocks,
        Dictionary<string, (DataValue Key, DataNode Traits)> sharedBlocks,
        Dictionary<string, (DataValue Key, DataNode Layers)> layers,
        Dictionary<string, SectionLayout> shapes
    )
    {
        _entries = entries;
        _singles = singles;
        _lookSchemas = lookSchemas;
        _blocks = blocks;
        _sharedBlocks = sharedBlocks;
        _layers = layers;
        _shapes = shapes;
    }

    /// <summary>The first file, in ordinal order, for what no file writes; empty when there's none.</summary>
    public string FirstFile { get; private init; } = "";

    /// <summary>
    /// True when a file couldn't be read: what it writes is unknown, so a section no file writes
    /// may be in it and isn't reported missing.
    /// </summary>
    public bool Unreadable { get; private init; }

    /// <summary>
    /// Reads every <c>*.yaml</c> under <paramref name="folder"/>, its subfolders included. A file
    /// that can't be read (a broken link, no permission) is an error, and the others still load.
    /// </summary>
    public static DataSet LoadFolder(string folder, IReadOnlyList<SectionLayout> sections, Diagnostics diagnostics)
    {
        var files = new List<(string File, string Text)>();
        var unreadable = false;
        foreach (var path in Directory.EnumerateFiles(folder, "*.yaml", SearchOption.AllDirectories))
        {
            if (!path.EndsWith(".yaml", StringComparison.Ordinal))
                continue; // Windows' pattern also matches `.yamlx`
            var file = Path.GetRelativePath(folder, path).Replace('\\', '/');
            try
            {
                files.Add((file, File.ReadAllText(path)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                diagnostics.Error(new SourceRange(file, 1, 1, 1, 1), $"Couldn't read the file: {e.Message}");
                unreadable = true;
            }
        }
        return Load(files, sections, diagnostics, unreadable);
    }

    /// <summary>Merges files given as text: <c>File</c> is the path messages show, each one given once.</summary>
    public static DataSet Load(
        IReadOnlyList<(string File, string Text)> files,
        IReadOnlyList<SectionLayout> sections,
        Diagnostics diagnostics
    ) => Load(files, sections, diagnostics, unreadable: false);

    // unreadable: a file of the folder couldn't be read from disk, already reported.
    private static DataSet Load(
        IReadOnlyList<(string File, string Text)> files,
        IReadOnlyList<SectionLayout> sections,
        Diagnostics diagnostics,
        bool unreadable
    )
    {
        var shapes = new Dictionary<string, SectionLayout>(StringComparer.Ordinal);
        foreach (var shape in sections)
        {
            if (!shapes.TryAdd(shape.Name, shape))
            {
                throw new ArgumentException(
                    $"The section `{shape.Name}` is declared twice: declare each section once.",
                    nameof(sections)
                );
            }
        }

        List<string> names = [.. sections.AsValueEnumerable().Select(shape => shape.Name)];

        var entries = new Dictionary<string, List<DataEntry>>(StringComparer.Ordinal);
        var singles = new Dictionary<string, (DataValue Key, DataMap? Fields)>(StringComparer.Ordinal);
        foreach (var shape in sections)
        {
            if (!shape.Single)
                entries.Add(shape.Name, []);
        }

        // Files in ordinal order of their paths: of two places, the later one is reported, the same on every machine.
        List<(string File, string Text)> ordered = [.. files];
        ordered.Sort(static (a, b) => string.CompareOrdinal(a.File, b.File));
        for (var i = 1; i < ordered.Count; i++)
        {
            if (ordered[i].File == ordered[i - 1].File)
            {
                throw new ArgumentException(
                    $"The file `{ordered[i].File}` is given twice: give each file once.",
                    nameof(files)
                );
            }
        }

        var firstAt = new Dictionary<(string Section, string Id), DataValue>();
        var lookSchemas = new Dictionary<string, (DataValue Key, DataNode Schema)>(StringComparer.Ordinal);
        var blocks = new Dictionary<string, (DataValue Key, DataNode Traits)>(StringComparer.Ordinal);
        var sharedBlocks = new Dictionary<string, (DataValue Key, DataNode Traits)>(StringComparer.Ordinal);
        var layers = new Dictionary<string, (DataValue Key, DataNode Layers)>(StringComparer.Ordinal);

        foreach (var (file, text) in ordered)
        {
            if (DataParser.Parse(file, text, diagnostics) is not { } root)
            {
                unreadable = true;
                continue;
            }
            foreach (var (key, value) in root.Pairs)
            {
                DataKeys.Check(key, diagnostics); // decision 131
                if (!shapes.TryGetValue(key.Text, out var shape))
                {
                    diagnostics.NotImplemented(key.Range, key.Text, key.Text, names);
                    continue;
                }
                if (shape.Single)
                {
                    AddSingle(key, value, singles, diagnostics);
                }
                else
                {
                    AddSection(
                        key,
                        value,
                        entries[shape.Name],
                        firstAt,
                        lookSchemas,
                        blocks,
                        sharedBlocks,
                        layers,
                        diagnostics
                    );
                }
            }
        }

        if (entries.TryGetValue(TraitEntry.Section.Key, out var traits))
            ZoneTraits(traits, firstAt, diagnostics);

        foreach (var shape in sections)
        {
            if (!shape.Single)
                entries[shape.Name].Sort(static (a, b) => string.CompareOrdinal(a.Id, b.Id));
        }

        return new DataSet(entries, singles, lookSchemas, blocks, sharedBlocks, layers, shapes)
        {
            FirstFile = ordered.Count > 0 ? ordered[0].File : "",
            Unreadable = unreadable,
        };
    }

    /// <summary>The entries of a section declared with entries, in ordinal order of their ids.</summary>
    public IReadOnlyList<DataEntry> Entries(string section) =>
        _entries.TryGetValue(section, out var list) ? list : throw Undeclared(section, single: false);

    /// <summary>
    /// A section declared as one block, or null if no file writes it, or writes it as something
    /// other than a map of fields (an error at its place: see <see cref="Writes"/>).
    /// </summary>
    public DataMap? Single(string section)
    {
        if (!_shapes.TryGetValue(section, out var shape) || !shape.Single)
            throw Undeclared(section, single: true);
        return _singles.TryGetValue(section, out var block) ? block.Fields : null;
    }

    /// <summary>
    /// The key a one-block section is written at, where its check reports (decision 94), or null if no file writes
    /// it as a map of fields.
    /// </summary>
    public DataValue? SingleKey(string section)
    {
        if (!_shapes.TryGetValue(section, out var shape) || !shape.Single)
            throw Undeclared(section, single: true);
        return _singles.TryGetValue(section, out var block) && block.Fields is not null ? block.Key : null;
    }

    /// <summary>
    /// True when a file writes the one-block section, even as something other than a map of fields:
    /// that file's error says what's wrong, so the section isn't also missing.
    /// </summary>
    public bool Writes(string section)
    {
        if (!_shapes.TryGetValue(section, out var shape) || !shape.Single)
            throw Undeclared(section, single: true);
        return _singles.ContainsKey(section);
    }

    /// <summary>A section's <c>look_schema</c> (decision 97), or null if no file writes one.</summary>
    public DataNode? LookSchema(string section) =>
        _lookSchemas.TryGetValue(section, out var schema) ? schema.Schema : null;

    /// <summary>A section's own block of traits (decision 285) and its key, or null if no file writes one.</summary>
    public (DataValue Key, DataNode Traits)? SectionBlock(string section) =>
        _blocks.TryGetValue(section, out var block) ? block : null;

    /// <summary>A section's own shared block (decisions 285 and 327) and its key, or null if no file writes one.</summary>
    public (DataValue Key, DataNode Traits)? SectionShared(string section) =>
        _sharedBlocks.TryGetValue(section, out var block) ? block : null;

    /// <summary>A section's job layers (decision 513) and their key, or null if no file writes them: `jobs:`'s alone.</summary>
    public (DataValue Key, DataNode Layers)? SectionLayers(string section) =>
        _layers.TryGetValue(section, out var written) ? written : null;

    private ArgumentException Undeclared(string section, bool single) =>
        new(
            _shapes.TryGetValue(section, out var shape)
                ? $"`{section}` is declared {(shape.Single ? "as one block: read it with Single" : "with entries: read it with Entries")}."
                : $"`{section}` isn't declared: add `new SectionLayout(\"{section}\", Single: {(single ? "true" : "false")})` to the sections the data is loaded with.",
            nameof(section)
        );

    private static void AddSingle(
        DataValue key,
        DataNode value,
        Dictionary<string, (DataValue Key, DataMap? Fields)> singles,
        Diagnostics diagnostics
    )
    {
        if (singles.TryGetValue(key.Text, out var first))
        {
            diagnostics.Error(
                key.Range,
                $"`{key.Text}` is already written at {first.Key.Range.Place}: it's one block across all files."
            );
            return;
        }
        switch (value)
        {
            case DataMap map:
                singles.Add(key.Text, (key, map));
                break;
            case DataValue { IsNull: true }:
                singles.Add(key.Text, (key, new DataMap(value.Range, [])));
                break;
            default:
                diagnostics.Error(value.Range, $"`{key.Text}` is a map of fields.");
                singles.Add(key.Text, (key, null)); // written: not also "no file writes" it
                break;
        }
    }

    // A section of entries (decision 285): its entries under `types:`, its own block of traits under
    // `traits:`, its `look_schema:`; `shared:` is new until e1-0. Anything else is an error saying
    // where entries go, so a file written before decision 285 says how to fix it.
    private static void AddSection(
        DataValue section,
        DataNode value,
        List<DataEntry> into,
        Dictionary<(string, string), DataValue> firstAt,
        Dictionary<string, (DataValue Key, DataNode Schema)> lookSchemas,
        Dictionary<string, (DataValue Key, DataNode Traits)> blocks,
        Dictionary<string, (DataValue Key, DataNode Traits)> sharedBlocks,
        Dictionary<string, (DataValue Key, DataNode Layers)> layers,
        Diagnostics diagnostics
    )
    {
        if (value is DataValue { IsNull: true })
            return;
        if (value is not DataMap map)
        {
            diagnostics.Error(
                value.Range,
                $"`{section.Text}` is a map: its entries under `{Types}:`, `{section.Text}: {{ {Types}: {{ an_id: {{...}} }} }}` (decision 285)."
            );
            return;
        }
        foreach (var (key, fields) in map.Pairs)
        {
            switch (key.Text)
            {
                case DataReader.LookSchema:
                    AddOnce(section, key, fields, lookSchemas, diagnostics);
                    break;
                case Block:
                    AddOnce(section, key, fields, blocks, diagnostics);
                    break;
                case Shared:
                    AddOnce(section, key, fields, sharedBlocks, diagnostics);
                    break;
                case Types:
                    AddTypes(section, fields, into, firstAt, diagnostics);
                    break;
                case Layers when section.Text == JobEntry.Section.Key:
                    AddOnce(section, key, fields, layers, diagnostics);
                    break;
                default:
                    // Decision 291: named traits have no block, so only their look schema goes beside.
                    var beside =
                        section.Text == TraitEntry.Section.Key ? $"`{DataReader.LookSchema}`"
                        : section.Text == JobEntry.Section.Key
                            ? $"`{Layers}`, `{Block}`, `{Shared}` and `{DataReader.LookSchema}`"
                        : $"`{Block}`, `{Shared}` and `{DataReader.LookSchema}`";
                    diagnostics.Error(
                        key.Range,
                        $"`{section.Text}.{key.Text}`: a section's entries go under `{Types}:` (decision 285), `{section.Text}: {{ {Types}: {{ {key.Text}: {{...}} }} }}`; beside it, only {beside}."
                    );
                    break;
            }
        }
    }

    // Decision 97's look schema and decision 285's block: one each per section, across all files.
    private static void AddOnce(
        DataValue section,
        DataValue key,
        DataNode value,
        Dictionary<string, (DataValue Key, DataNode Value)> into,
        Diagnostics diagnostics
    )
    {
        if (into.TryGetValue(section.Text, out var first))
        {
            diagnostics.Error(
                key.Range,
                $"`{section.Text}.{key.Text}` is already written at {first.Key.Range.Place}: it's one block across all files."
            );
            return;
        }
        into.Add(section.Text, (key, value));
    }

    // `types: { grunt: {...}, ... }`: each key an entry of the section.
    private static void AddTypes(
        DataValue section,
        DataNode value,
        List<DataEntry> into,
        Dictionary<(string, string), DataValue> firstAt,
        Diagnostics diagnostics
    )
    {
        if (value is DataValue { IsNull: true })
            return;
        if (value is not DataMap types)
        {
            diagnostics.Error(value.Range, $"`{section.Text}.{Types}` is a map of entries keyed by id.");
            return;
        }
        foreach (var (id, fields) in types.Pairs)
        {
            DataKeys.Check(id, diagnostics); // decision 131: still read, so what names it isn't also an error
            AddEntry(section, id, fields, into, firstAt, diagnostics);
        }
    }

    // Decision 180: each zone of a named trait's stat (decisions 286 and 304) is written with its
    // trait, `stats: { value: { zones: { freezing: { from: 0, look: {...}, modifiers: [...] } } } }`.
    // The zone's trait becomes an entry of `traits`, named where it's written; the stat keeps the
    // bound, `zones: { freezing: 0 }`, the value node as written. What isn't a map is the reader's to say.
    private static void ZoneTraits(
        List<DataEntry> traits,
        Dictionary<(string, string), DataValue> firstAt,
        Diagnostics diagnostics
    )
    {
        var statsKey = StatData.Trait.Key; // `stats`
        var written = traits.Count; // the traits written: a zone's own declares no stat
        for (var g = 0; g < written; g++)
        {
            var trait = traits[g];
            if (trait.Fields.Get(statsKey) is not DataMap stats)
                continue;
            var changed = false;
            var kept = new List<DataPair>();
            foreach (var (name, value) in stats.Pairs)
            {
                if (
                    value is DataMap stat
                    && Zoned(stat, $"{trait.Shown}.{statsKey}.{name.Text}", traits, firstAt, diagnostics) is { } zoned
                )
                {
                    kept.Add(new DataPair(name, zoned));
                    changed = true;
                }
                else
                {
                    kept.Add(new DataPair(name, value));
                }
            }
            if (changed)
            {
                traits[g] = trait with
                {
                    Fields = Replaced(trait.Fields, statsKey, new DataMap(stats.Range, [.. kept])),
                };
            }
        }
    }

    // A stat with its zones' traits taken out, each an entry of `traits` (decision 180); null when it has no zones.
    private static DataMap? Zoned(
        DataMap stat,
        string shownStat,
        List<DataEntry> traits,
        Dictionary<(string, string), DataValue> firstAt,
        Diagnostics diagnostics
    )
    {
        var zonesKey = StatData.FieldName(nameof(StatData.Zones)); // `zones`
        if (stat.Get(zonesKey) is not DataMap zones)
        {
            if (stat.Get(zonesKey) is not { } wrong || wrong is DataValue { IsNull: true })
                return null; // a stat with no zones
            diagnostics.Error(
                wrong.Range,
                $"`{zonesKey}` is a map of zones, each with its bound and its trait (decision 180): `{zonesKey}: {{ starving: {{ {StatData.From}: 0, look: {{ name: Starving }} }} }}`."
            );
            // Said once: read as no zone, so neither the reader nor a missing `zones` says it again.
            return Replaced(stat, zonesKey, new DataMap(wrong.Range, []));
        }
        var bounds = new List<DataPair>();
        foreach (var (name, zone) in zones.Pairs)
        {
            var shown = $"{shownStat}.{zonesKey}.{name.Text}";
            if (name.Text == DataReader.LookSchema)
            {
                diagnostics.Error(
                    name.Range,
                    $"`{shown}`: a zone is a trait, and `{DataReader.LookSchema}` names what a section's entries show, never a trait (decision 97); name the zone otherwise."
                );
                continue;
            }
            if (zone is not DataMap map)
            {
                diagnostics.Error(
                    zone.Range,
                    $"A zone is a map, its bound and its trait (decision 180): `{name.Text}: {{ {StatData.From}: 20, look: {{ name: ... }} }}`."
                );
                continue;
            }
            if (map.Get(StatData.From) is not { } from)
            {
                diagnostics.Error(name.Range, $"`{shown}` needs `{StatData.From}`: where the zone starts.");
                continue;
            }
            var rest = map.Pairs.AsValueEnumerable().Where(static p => p.Key.Text != StatData.From).ToArray();
            var trait = new DataEntry(TraitEntry.Section.Key, name.Text, name, new DataMap(map.Range, rest))
            {
                Shown = shown,
            };
            if (firstAt.TryGetValue((trait.Section, trait.Id), out var earlier))
            {
                diagnostics.Error(
                    name.Range,
                    $"`{name.Text}` is already in `{trait.Section}` at {earlier.Range.Place}: a zone is a trait (decision 180), so zone names and trait ids are unique together."
                );
                continue;
            }
            traits.Add(trait);
            firstAt.Add((trait.Section, trait.Id), name);
            bounds.Add(new DataPair(name, from)); // only a zone with its trait: a refused one is said once
        }
        return Replaced(stat, zonesKey, new DataMap(zones.Range, bounds));
    }

    private static DataMap Replaced(DataMap map, string key, DataNode value) =>
        new(
            map.Range,
            [.. map.Pairs.AsValueEnumerable().Select(p => p.Key.Text == key ? new DataPair(p.Key, value) : p)]
        );

    private static void AddEntry(
        DataValue section,
        DataValue id,
        DataNode fields,
        List<DataEntry> into,
        Dictionary<(string, string), DataValue> firstAt,
        Diagnostics diagnostics
    )
    {
        if (firstAt.TryGetValue((section.Text, id.Text), out var earlier))
        {
            diagnostics.Error(
                id.Range,
                $"`{id.Text}` is already in `{section.Text}` at {earlier.Range.Place}: an id is unique in its section across all files."
            );
            return;
        }
        switch (fields)
        {
            case DataMap entry:
                into.Add(new DataEntry(section.Text, id.Text, id, entry));
                break;
            case DataValue { IsNull: true }:
                into.Add(new DataEntry(section.Text, id.Text, id, new DataMap(fields.Range, [])));
                break;
            default:
                diagnostics.Error(fields.Range, $"`{id.Text}` is a map of fields (`name:`, `is:`...).");
                return;
        }
        firstAt.Add((section.Text, id.Text), id);
    }
}
