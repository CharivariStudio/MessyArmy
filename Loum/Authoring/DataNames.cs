namespace Loum.Authoring;

/// <summary>
/// What a game's code names in Loum's own sections, as the data writes it (decision 511, amended by #327): each
/// section's keys, and each named trait's declared stats. Taken from the one reader as it reads the data, by the full
/// load (<see cref="GameData.Names"/>, which the bake checks the game's file with) and by the names-only load
/// (<see cref="GameData.LoadNames"/>, which writes that file before the game compiles) alike.
/// </summary>
internal sealed class DataNames
{
    private readonly Dictionary<Type, IReadOnlyList<string>> _keys; // looked up only (D2)
    private readonly List<string>[] _stats; // by named trait, in its keys' order

    private DataNames(Dictionary<Type, IReadOnlyList<string>> keys, List<string>[] stats)
    {
        _keys = keys;
        _stats = stats;
    }

    /// <summary>The keys of <typeparamref name="T"/>'s section, in the order of its ids.</summary>
    /// <exception cref="InvalidOperationException">The section isn't Loum's, so isn't read.</exception>
    public IReadOnlyList<string> Keys<T>()
        where T : struct, ISectionData<T> =>
        _keys.TryGetValue(typeof(T), out var keys)
            ? keys
            : throw new InvalidOperationException(
                $"{typeof(T).Name} isn't among the sections the names were read from."
            );

    /// <summary>The job layers, <c>jobs.layers</c>, top first (decision 513): what the handles' tool writes a tag of each for.</summary>
    public IReadOnlyList<string> JobLayers { get; init; } = [];

    /// <summary>Each job's layer as written, by the jobs' keys' order (decision 513): empty for one that writes none.</summary>
    public IReadOnlyList<string> KindLayers { get; init; } = [];

    /// <summary>The stats the named trait at <paramref name="trait"/> declares (decision 304), each by its own name (<c>rate</c>), in ordinal order.</summary>
    public IReadOnlyList<string> StatsOf(int trait) => _stats[trait];

    /// <summary>Every declared stat by its key, <c>builder.rate</c>: what a stat may name (decision 304). Looked up only (D2).</summary>
    public HashSet<string> Declared()
    {
        var declared = new HashSet<string>(StringComparer.Ordinal);
        var traits = Keys<TraitEntry>();
        for (var t = 0; t < traits.Count; t++)
        {
            foreach (var stat in _stats[t])
                declared.Add($"{traits[t]}.{stat}");
        }
        return declared;
    }

    /// <summary>
    /// The names in <paramref name="tables"/> as <paramref name="reader"/> read them, <paramref name="stats"/> the stats'
    /// keys numbered, <paramref name="layers"/> the job layers: a stat a named trait declares is its own, keyed by it (a tune's key alone isn't one, decision 306).
    /// </summary>
    public static DataNames Read(
        IReadOnlyList<SectionTable> tables,
        DataReader reader,
        TraitKeys stats,
        IReadOnlyList<string>? layers = null,
        IReadOnlyList<string>? kindLayers = null
    )
    {
        var keys = tables.AsValueEnumerable().ToDictionary(static t => t.Shape.Type, static t => t.Keys);
        var traits = keys[typeof(TraitEntry)];
        var declared = new List<string>[traits.Count];
        for (var t = 0; t < traits.Count; t++)
        {
            declared[t] = [];
            if (reader.EntryTraits.GetValueOrDefault((typeof(TraitEntry), t))?.Find<StatData>() is not { } written)
                continue;
            foreach (var (key, _) in written.Items)
            {
                var name = stats.Names[key.Index];
                if (GameData.TraitOfStat(name) == traits[t])
                    declared[t].Add(name[(traits[t].Length + 1)..]);
            }
            declared[t].Sort(StringComparer.Ordinal); // D5: a trait's stats are distinct
        }
        return new DataNames(keys, declared) { JobLayers = layers ?? [], KindLayers = kindLayers ?? [] };
    }
}

/// <summary>What the names-only load gave (<see cref="GameData.LoadNames"/>): the names, or null when it reported an error; and what it reported.</summary>
internal sealed record NamesLoad(DataNames? Names, Diagnostics Found);
