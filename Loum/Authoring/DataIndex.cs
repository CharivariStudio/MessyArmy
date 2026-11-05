namespace Loum.Authoring;

/// <summary>
/// The names written in the data, for the language server's completion (decision 81): each
/// section's entry ids, each keyed word's keys (<c>needs</c>' <c>hunger</c>), the gauges' zones and
/// each section's <c>look_schema</c> fields. Read from the files as parsed, not from a
/// <see cref="GameData"/>, so data with errors, the usual state while typing, still offers its names.
/// </summary>
internal sealed class DataIndex
{
    /// <summary>The key of the map an entry section's look fields are declared in (decision 97).</summary>
    internal const string LookSchema = "look_schema";

    private readonly SortedDictionary<string, SortedSet<string>> _entries = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, SortedSet<string>> _wordKeys = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, SortedSet<string>> _lookFields = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _zones = new(StringComparer.Ordinal);

    /// <summary>The names of every file's root map, read with <paramref name="shapes"/>.</summary>
    public static DataIndex Of(IEnumerable<DataMap> roots, DataShapes shapes)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(shapes);
        var keyed = new HashSet<string>(StringComparer.Ordinal); // looked up only
        foreach (var word in shapes.Words)
        {
            if (word.KeyedBy is not null)
                keyed.Add(word.Key);
        }
        var index = new DataIndex();
        foreach (var root in roots)
            index.Add(root, shapes, keyed);
        return index;
    }

    /// <summary>The ids of <paramref name="section"/>'s entries, in ordinal order.</summary>
    public IReadOnlyCollection<string> Entries(string section) =>
        _entries.TryGetValue(section, out var keys) ? keys : [];

    /// <summary>The keys written under the keyed word <paramref name="word"/> anywhere, in ordinal order.</summary>
    public IReadOnlyCollection<string> WordKeys(string word) => _wordKeys.TryGetValue(word, out var keys) ? keys : [];

    /// <summary>The fields of <paramref name="section"/>'s <c>look_schema</c>, in ordinal order.</summary>
    public IReadOnlyCollection<string> LookFields(string section) =>
        _lookFields.TryGetValue(section, out var keys) ? keys : [];

    /// <summary>Every gauge's zones, each a trait (decision 180), in ordinal order.</summary>
    public IReadOnlyCollection<string> Zones => _zones;

    private void Add(DataMap root, DataShapes shapes, HashSet<string> keyed)
    {
        foreach (var (key, value) in root.Pairs)
        {
            var section = shapes.Sections.AsValueEnumerable().FirstOrDefault(s => s.Key == key.Text);
            if (section is { Single: false } && value is DataMap entries)
            {
                if (section.Grouped)
                    AddGauges(entries);
                else
                    AddEntries(section.Key, entries);
            }
            AddWordKeys(value, keyed, 0);
        }
    }

    // Decision 285: a section's entries under `types:`, beside its look schema and its own block.
    private void AddEntries(string section, DataMap map)
    {
        foreach (var (key, value) in map.Pairs)
        {
            if (key.Text == LookSchema && value is DataMap schema)
            {
                foreach (var (field, _) in schema.Pairs)
                    Set(_lookFields, section).Add(field.Text);
            }
            if (key.Text == DataSet.Types && value is DataMap entries)
            {
                foreach (var (id, _) in entries.Pairs)
                    Set(_entries, section).Add(id.Text);
            }
        }
    }

    // `gauges: { needs: { hunger: { zones: { starving: {...} } } } }`: the stat's key and its zones.
    private void AddGauges(DataMap words)
    {
        var zonesKey = GaugeEntry.FieldName(nameof(GaugeEntry.Zones));
        foreach (var (word, keys) in words.Pairs)
        {
            if (keys is not DataMap stats)
                continue;
            foreach (var (stat, gauge) in stats.Pairs)
            {
                Set(_wordKeys, word.Text).Add(stat.Text);
                if (gauge is DataMap fields && fields.Get(zonesKey) is DataMap zones)
                {
                    foreach (var (zone, _) in zones.Pairs)
                        _zones.Add(zone.Text);
                }
            }
        }
    }

    // A keyed word's keys wherever the word is written: under `traits:`, in a named trait, in a grant.
    private void AddWordKeys(DataNode node, HashSet<string> keyed, int depth)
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
                            Set(_wordKeys, key.Text).Add(name.Text);
                    }
                    AddWordKeys(value, keyed, depth + 1);
                }
                break;
            case DataList list:
                foreach (var item in list.Items)
                    AddWordKeys(item, keyed, depth + 1);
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
