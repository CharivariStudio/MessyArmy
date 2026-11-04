namespace Loum.Authoring;

/// <summary>A section the game's code declares: its name, and whether it's one block or entries keyed by id.</summary>
/// <param name="Single">
/// True for a section that is one block across all files (<c>sim:</c>); false for a section of
/// entries keyed by id (<c>units:</c>), which may spread over several files.
/// </param>
/// <param name="Grouped">
/// True for a section of entries written under a word, <c>gauges: { needs: { hunger: {...} } }</c>
/// (decision 174): each entry keyed <c>needs.hunger</c>.
/// </param>
internal sealed record SectionLayout(string Name, bool Single, bool Grouped = false);

/// <summary>One entry of a section: a family, a unit, a building...</summary>
/// <param name="Key">The id as written, for messages pointing at it.</param>
/// <param name="Fields">The entry's fields; empty for an entry written with nothing under it.</param>
internal sealed record DataEntry(string Section, string Id, DataValue Key, DataMap Fields)
{
    /// <summary>
    /// Where the entry is written, as messages name it: <c>units.grunt</c>, or for a zone's trait
    /// its zone, <c>gauges.needs.heat.zones.freezing</c> (decision 180).
    /// </summary>
    public string Shown { get; init; } = $"{Section}.{Id}";
}

/// <summary>
/// The game data: every <c>*.yaml</c> of a folder, merged (decision 70). Any file may hold any
/// sections, and a section of entries may spread over several files. An id is unique within its
/// section across all files, and entries come in ordinal order of their ids, so which file
/// holds an entry changes nothing. A section the code doesn't declare is reported as new.
/// </summary>
internal sealed class DataSet
{
    private readonly Dictionary<string, List<DataEntry>> _entries;
    private readonly Dictionary<string, (DataValue Key, DataMap? Fields)> _singles;
    private readonly Dictionary<string, (DataValue Key, DataNode Schema)> _lookSchemas;
    private readonly Dictionary<string, SectionLayout> _shapes;

    private DataSet(
        Dictionary<string, List<DataEntry>> entries,
        Dictionary<string, (DataValue Key, DataMap? Fields)> singles,
        Dictionary<string, (DataValue Key, DataNode Schema)> lookSchemas,
        Dictionary<string, SectionLayout> shapes
    )
    {
        _entries = entries;
        _singles = singles;
        _lookSchemas = lookSchemas;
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
                    AddSingle(key, value, singles, diagnostics);
                else
                    AddEntries(key, value, shape.Grouped, entries[shape.Name], firstAt, lookSchemas, diagnostics);
            }
        }

        if (
            entries.TryGetValue(GaugeEntry.Section.Key, out var gauges)
            && entries.TryGetValue(TraitEntry.Section.Key, out var traits)
        )
        {
            ZoneTraits(gauges, traits, firstAt, diagnostics);
        }

        foreach (var shape in sections)
        {
            if (!shape.Single)
                entries[shape.Name].Sort(static (a, b) => string.CompareOrdinal(a.Id, b.Id));
        }

        return new DataSet(entries, singles, lookSchemas, shapes)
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

    private static void AddEntries(
        DataValue section,
        DataNode value,
        bool grouped,
        List<DataEntry> into,
        Dictionary<(string, string), DataValue> firstAt,
        Dictionary<string, (DataValue Key, DataNode Schema)> lookSchemas,
        Diagnostics diagnostics
    )
    {
        if (value is DataValue { IsNull: true })
            return;
        if (value is not DataMap map)
        {
            diagnostics.Error(
                value.Range,
                grouped
                    ? $"`{section.Text}` is a map of words, each a map of entries keyed by its keys: `{section.Text}: {{ needs: {{ hunger: {{...}} }} }}`."
                    : $"`{section.Text}` is a map of entries keyed by id."
            );
            return;
        }
        foreach (var (id, fields) in map.Pairs)
        {
            // Decision 97: what the section's entries show, never an id; one block across all files.
            if (id.Text == DataReader.LookSchema)
            {
                if (lookSchemas.TryGetValue(section.Text, out var first))
                {
                    diagnostics.Error(
                        id.Range,
                        $"`{section.Text}.{id.Text}` is already written at {first.Key.Range.Place}: it's one block across all files."
                    );
                }
                else
                {
                    lookSchemas.Add(section.Text, (id, fields));
                }

                continue;
            }
            DataKeys.Check(id, diagnostics); // decision 131: still read, so what names it isn't also an error
            if (!grouped)
            {
                AddEntry(section, id, fields, into, firstAt, diagnostics);
                continue;
            }
            // Decision 174: `needs: { hunger: {...} }`, each key an entry keyed `needs.hunger`.
            if (fields is DataValue { IsNull: true })
                continue;
            if (fields is not DataMap group)
            {
                diagnostics.Error(
                    fields.Range,
                    $"`{section.Text}.{id.Text}` is a map of entries keyed by `{id.Text}`'s keys: `{id.Text}: {{ hunger: {{...}} }}`."
                );
                continue;
            }
            foreach (var (key, entry) in group.Pairs)
            {
                DataKeys.Check(key, diagnostics);
                AddEntry(
                    section,
                    new DataValue(key.Range, $"{id.Text}.{key.Text}", quoted: false),
                    entry,
                    into,
                    firstAt,
                    diagnostics
                );
            }
        }
    }

    // Decision 180: each zone is written with its trait, `freezing: { from: 0, look: {...},
    // modifiers: [...] }`. The trait becomes an entry of `traits`, named where it's written; the
    // gauge keeps the bound, `zones: { freezing: 0 }`, the value node as written.
    private static void ZoneTraits(
        List<DataEntry> gauges,
        List<DataEntry> traits,
        Dictionary<(string, string), DataValue> firstAt,
        Diagnostics diagnostics
    )
    {
        var zonesKey = GaugeEntry.FieldName(nameof(GaugeEntry.Zones)); // `zones`
        for (var g = 0; g < gauges.Count; g++)
        {
            var gauge = gauges[g];
            if (gauge.Fields.Get(zonesKey) is not DataMap zones)
            {
                if (gauge.Fields.Get(zonesKey) is { } written and not DataValue { IsNull: true })
                {
                    diagnostics.Error(
                        written.Range,
                        $"`{zonesKey}` is a map of zones, each with its bound and its trait (decision 180): `{zonesKey}: {{ starving: {{ {GaugeEntry.From}: 0, look: {{ name: Starving }} }} }}`."
                    );
                    // Said once: read as no zone, so neither the reader nor a missing `zones` says it again.
                    gauges[g] = gauge with
                    {
                        Fields = Replaced(gauge.Fields, zonesKey, new DataMap(written.Range, [])),
                    };
                }
                continue; // none: the reader says it's missing
            }
            var bounds = new List<DataPair>();
            foreach (var (name, zone) in zones.Pairs)
            {
                var shown = $"{gauge.Shown}.{zonesKey}.{name.Text}";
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
                        $"A zone is a map, its bound and its trait (decision 180): `{name.Text}: {{ {GaugeEntry.From}: 20, look: {{ name: ... }} }}`."
                    );
                    continue;
                }
                if (map.Get(GaugeEntry.From) is not { } from)
                {
                    diagnostics.Error(name.Range, $"`{shown}` needs `{GaugeEntry.From}`: where the zone starts, in %.");
                    continue;
                }
                var words = map.Pairs.AsValueEnumerable().Where(static p => p.Key.Text != GaugeEntry.From).ToArray();
                var trait = new DataEntry(TraitEntry.Section.Key, name.Text, name, new DataMap(map.Range, words))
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
            gauges[g] = gauge with { Fields = Replaced(gauge.Fields, zonesKey, new DataMap(zones.Range, bounds)) };
        }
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
