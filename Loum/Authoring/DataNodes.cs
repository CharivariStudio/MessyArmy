namespace Loum.Authoring;

/// <summary>
/// A node of a data file: a map, a list or a value, with where it is. Loum's own, over
/// YamlDotNet (decision 85): the generated readers, the bake and the language server read these,
/// and no YamlDotNet type reaches game code.
/// </summary>
internal abstract class DataNode
{
    private protected DataNode(SourceRange range) => Range = range;

    /// <summary>Where the node is, from its first character to just after its last.</summary>
    public SourceRange Range { get; }
}

/// <summary>A key and its value in a <see cref="DataMap"/>.</summary>
internal sealed record DataPair(DataValue Key, DataNode Value);

/// <summary>A map, its keys unique (a repeated key is an error at parse), in the file's order.</summary>
internal sealed class DataMap : DataNode
{
    private readonly Dictionary<string, DataPair> _byKey;

    internal DataMap(SourceRange range, IReadOnlyList<DataPair> pairs)
        : base(range)
    {
        Pairs = pairs;
        _byKey = new Dictionary<string, DataPair>(pairs.Count, StringComparer.Ordinal);
        foreach (var pair in pairs)
            _byKey.Add(pair.Key.Text, pair);
    }

    /// <summary>The pairs, in the order the file writes them.</summary>
    public IReadOnlyList<DataPair> Pairs { get; }

    /// <summary>The value under <paramref name="key"/>, or null if the map doesn't have it.</summary>
    public DataNode? Get(string key) => _byKey.TryGetValue(key, out var pair) ? pair.Value : null;
}

/// <summary>A list, in the file's order.</summary>
internal sealed class DataList : DataNode
{
    internal DataList(SourceRange range, IReadOnlyList<DataNode> items)
        : base(range) => Items = items;

    /// <summary>The items, in the order the file writes them.</summary>
    public IReadOnlyList<DataNode> Items { get; }
}

/// <summary>A single value: a number, a word, a quoted string, or nothing.</summary>
internal sealed class DataValue : DataNode
{
    internal DataValue(SourceRange range, string text, bool quoted)
        : base(range)
    {
        Text = text;
        Quoted = quoted;
    }

    /// <summary>The text as written, quotes removed.</summary>
    public string Text { get; }

    /// <summary>
    /// True for <c>"..."</c>, <c>'...'</c> and block strings: always text, so <c>"100"</c> isn't a
    /// number and <c>""</c> isn't nothing.
    /// </summary>
    public bool Quoted { get; }

    /// <summary>Nothing: a key with no value, <c>~</c> or <c>null</c> (<c>Null</c>, <c>NULL</c>), unquoted, as YAML's core schema reads it.</summary>
    public bool IsNull => !Quoted && Text is "" or "~" or "null" or "Null" or "NULL";
}
