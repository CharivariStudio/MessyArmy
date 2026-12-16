namespace Loum.Authoring;

/// <summary>
/// The names written in the data, for the language server's completion (decision 81): each
/// section's entry ids, each keyed trait's keys (<c>needs</c>' <c>hunger</c>), the named traits with
/// a stat of their own, their zones and each section's <c>look_schema</c> fields. Read from the files as parsed, not from a
/// <see cref="GameData"/>, so data with errors, the usual state while typing, still offers its names.
/// </summary>
internal sealed class DataIndex
{
    /// <summary>The key of the map an entry section's look fields are declared in (decision 97).</summary>
    internal const string LookSchema = "look_schema";

    private readonly SortedDictionary<string, SortedSet<string>> _entries = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, SortedSet<string>> _traitKeys = new(StringComparer.Ordinal);

    // By section, then a block's path after it: `units`, `units.badge` (decision 518).
    private readonly SortedDictionary<string, SortedSet<string>> _lookFields = new(StringComparer.Ordinal);
    private readonly HashSet<string> _lookBlocks = new(StringComparer.Ordinal); // looked up only
    private readonly SortedSet<string> _zones = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _stats = new(StringComparer.Ordinal);

    /// <summary>The names of every file's root map, read with <paramref name="shapes"/>.</summary>
    public static DataIndex Of(IEnumerable<DataMap> roots, DataShapes shapes)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(shapes);
        var keyed = new HashSet<string>(StringComparer.Ordinal); // looked up only
        foreach (var trait in shapes.TraitShapes)
        {
            if (trait.KeyedBy is not null && trait.Type != typeof(StatData)) // a named trait's stats are indexed with it (decision 304)
                keyed.Add(trait.Key);
        }
        var index = new DataIndex();
        foreach (var root in roots)
            index.Add(root, shapes, keyed);
        return index;
    }

    /// <summary>The ids of <paramref name="section"/>'s entries, in ordinal order.</summary>
    public IReadOnlyCollection<string> Entries(string section) =>
        _entries.TryGetValue(section, out var keys) ? keys : [];

    /// <summary>The keys written under the keyed trait <paramref name="trait"/> anywhere, in ordinal order.</summary>
    public IReadOnlyCollection<string> TraitKeys(string trait) =>
        _traitKeys.TryGetValue(trait, out var keys) ? keys : [];

    /// <summary>
    /// The fields of <paramref name="section"/>'s <c>look_schema</c>, or of the block <paramref name="block"/> names in it
    /// (<c>[badge]</c>, decision 518), in ordinal order; none for a block it hasn't.
    /// </summary>
    public IReadOnlyCollection<string> LookFields(string section, IReadOnlyList<string> block) =>
        _lookFields.TryGetValue(LookPath(section, block), out var keys) ? keys : [];

    /// <summary>Whether <paramref name="field"/>, a field's path in <paramref name="section"/>'s <c>look_schema</c>, is a block.</summary>
    public bool IsLookBlock(string section, IReadOnlyList<string> field) =>
        _lookBlocks.Contains(LookPath(section, field));

    private static string LookPath(string section, IReadOnlyList<string> path) =>
        path.Count == 0 ? section : $"{section}.{string.Join('.', path)}";

    /// <summary>Every named trait's stats' zones, each a trait (decision 180), in ordinal order.</summary>
    public IReadOnlyCollection<string> Zones => _zones;

    /// <summary>Every stat a named trait declares, by its trait and its name, <c>hunger.value</c> (decision 304), in ordinal order.</summary>
    public IReadOnlySet<string> Stats => _stats;

    /// <summary>The names of the stats <paramref name="trait"/> declares, <c>value</c>, in ordinal order.</summary>
    public IEnumerable<string> StatsOf(string trait) =>
        _stats
            .AsValueEnumerable()
            .Where(stat => stat.StartsWith($"{trait}.", StringComparison.Ordinal))
            .Select(stat => stat[(trait.Length + 1)..])
            .ToArray();

    private void Add(DataMap root, DataShapes shapes, HashSet<string> keyed)
    {
        foreach (var (key, value) in root.Pairs)
        {
            var section = shapes.Sections.AsValueEnumerable().FirstOrDefault(s => s.Key == key.Text);
            if (section is { Single: false } && value is DataMap entries)
                AddEntries(section.Key, entries);
            AddTraitKeys(value, keyed, 0);
        }
    }

    // Decision 285: a section's entries under `types:`, beside its look schema and its own block.
    private void AddEntries(string section, DataMap map)
    {
        foreach (var (key, value) in map.Pairs)
        {
            if (key.Text == LookSchema && value is DataMap schema)
                AddLookFields(section, schema, 0);
            if (key.Text == DataSet.Types && value is DataMap entries)
            {
                foreach (var (id, fields) in entries.Pairs)
                {
                    Set(_entries, section).Add(id.Text);
                    if (section == TraitEntry.Section.Key && fields is DataMap trait)
                        AddTrait(id.Text, trait);
                }
            }
        }
    }

    // A look schema's fields at `at` (`units`, `units.badge`), each block's under its own path (decision 518).
    private void AddLookFields(string at, DataMap schema, int depth)
    {
        foreach (var (field, type) in schema.Pairs)
        {
            Set(_lookFields, at).Add(field.Text);
            if (type is DataMap block && depth < DataParser.MaxDepth)
            {
                _lookBlocks.Add($"{at}.{field.Text}");
                AddLookFields($"{at}.{field.Text}", block, depth + 1);
            }
        }
    }

    // `hunger: { stats: { value: { zones: { starving: {...} } } } }`: its stats, and their zones.
    private void AddTrait(string name, DataMap trait)
    {
        if (trait.Get(StatData.Trait.Key) is not DataMap stats)
            return;
        foreach (var (stat, value) in stats.Pairs)
        {
            _stats.Add($"{name}.{stat.Text}");
            if (value is DataMap fields && fields.Get(StatData.FieldName(nameof(StatData.Zones))) is DataMap zones)
            {
                foreach (var (zone, _) in zones.Pairs)
                    _zones.Add(zone.Text);
            }
        }
    }

    // A keyed trait's keys wherever the trait is written: under `traits:`, in a named trait, in a grant.
    private void AddTraitKeys(DataNode node, HashSet<string> keyed, int depth)
    {
        if (depth > DataParser.MaxDepth)
            return;
        switch (node)
        {
            case DataMap map:
                foreach (var (key, value) in map.Pairs)
                {
                    if (keyed.Contains(key.Text) && value is DataMap keys)
                    {
                        foreach (var (name, _) in keys.Pairs)
                            Set(_traitKeys, key.Text).Add(name.Text);
                    }
                    AddTraitKeys(value, keyed, depth + 1);
                }
                break;
            case DataList list:
                foreach (var item in list.Items)
                    AddTraitKeys(item, keyed, depth + 1);
                break;
        }
    }

    private static SortedSet<string> Set(SortedDictionary<string, SortedSet<string>> sets, string key)
    {
        if (!sets.TryGetValue(key, out var set))
            sets.Add(key, set = new SortedSet<string>(StringComparer.Ordinal));
        return set;
    }
}
