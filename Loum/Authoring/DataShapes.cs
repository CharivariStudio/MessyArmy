using System.ComponentModel;

namespace Loum.Authoring;

/// <summary>
/// A struct declared with <see cref="SectionAttribute"/>: the generator implements it with the
/// struct's field list (decision 88).
/// </summary>
public interface ISectionData<T> where T : struct, ISectionData<T>
{
    /// <summary>The section's key and fields, written by the generator.</summary>
    static abstract SectionShape<T> Shape { get; }
}

/// <summary>A struct declared with <see cref="WordAttribute"/>: the generator implements it with its field list.</summary>
public interface IWordData<T> where T : struct, IWordData<T>
{
    /// <summary>The word's key, sections and fields, written by the generator.</summary>
    static abstract WordShape<T> Shape { get; }
}

/// <summary>Fills one field of a data struct; generated (decision 88).</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public delegate void Setter<T, in TValue>(ref T target, TValue value);

/// <summary>
/// A game's own check of one entry, run once every file is read and every id resolved (decision 94).
/// </summary>
/// <param name="entry">The entry, as read.</param>
/// <param name="self">Its id, to compare with what it points to.</param>
/// <param name="check">Reports errors at the place of a field or of an id in it.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public delegate void EntryCheck<T>(in T entry, Id<T> self, DataCheck check) where T : struct, ISectionData<T>;

/// <summary>A section's key, kind and fields, for the reader, <c>check</c> and the language server.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class SectionShape
{
    private protected SectionShape(string key, bool single, Type type, IReadOnlyList<FieldShape> fields)
    {
        Key = key;
        Single = single;
        Type = type;
        Fields = fields;
    }

    /// <summary>The section's key in the data.</summary>
    public string Key { get; }

    /// <summary>True for one block across all files, false for entries keyed by id.</summary>
    public bool Single { get; }

    /// <summary>The struct its entries are read into.</summary>
    public Type Type { get; }

    /// <summary>Its fields, in declaration order.</summary>
    public IReadOnlyList<FieldShape> Fields { get; }

    internal abstract SectionTable CreateTable(IReadOnlyList<string> keys);
}

/// <summary>The shape of one section's struct; built by generated code only.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class SectionShape<T> : SectionShape where T : struct, ISectionData<T>
{
    /// <summary>The section <paramref name="key"/>, read into <typeparamref name="T"/> by <paramref name="fields"/>.</summary>
    /// <param name="check">The game's own check of each entry (decision 94), or null.</param>
    public SectionShape(string key, bool single, IReadOnlyList<FieldShape<T>> fields, EntryCheck<T>? check = null)
        : base(key, single, typeof(T), fields)
    {
        TypedFields = fields;
        Check = check;
    }

    internal IReadOnlyList<FieldShape<T>> TypedFields { get; }

    internal EntryCheck<T>? Check { get; }

    internal override SectionTable CreateTable(IReadOnlyList<string> keys) => new SectionTable<T>(this, keys);
}

/// <summary>A word's key, how it's keyed, where it may appear, and its fields.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class WordShape
{
    private protected WordShape(string key, string? keyedBy, IReadOnlyList<Type> on, Type type, IReadOnlyList<FieldShape> fields)
    {
        Key = key;
        KeyedBy = keyedBy;
        On = on;
        Type = type;
        Fields = fields;
    }

    /// <summary>The word's key in the data.</summary>
    public string Key { get; }

    /// <summary>What a key is, "need", for a keyed word; null for one value.</summary>
    public string? KeyedBy { get; }

    /// <summary>The entry types of the sections it may appear in (decision 95).</summary>
    public IReadOnlyList<Type> On { get; }

    /// <summary>The struct its value is read into.</summary>
    public Type Type { get; }

    /// <summary>Its fields, in declaration order.</summary>
    public IReadOnlyList<FieldShape> Fields { get; }

    /// <summary>Reads the word under one entry's <c>traits:</c> into <paramref name="traits"/>.</summary>
    internal abstract void Read(DataPair word, TraitsData traits, DataReader reader);

    /// <summary>Numbers the keys of every entry's value, once every entry is read.</summary>
    internal abstract IReadOnlyList<string> NumberKeys(IReadOnlyList<TraitsData> all);
}

/// <summary>The shape of one word's struct; built by generated code only.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class WordShape<T> : WordShape where T : struct, IWordData<T>
{
    /// <summary>The word <paramref name="key"/>, allowed in the sections of <paramref name="on"/>.</summary>
    public WordShape(string key, string? keyedBy, IReadOnlyList<Type> on, IReadOnlyList<FieldShape<T>> fields)
        : base(key, keyedBy, on, typeof(T), fields) => TypedFields = fields;

    internal IReadOnlyList<FieldShape<T>> TypedFields { get; }

    internal override void Read(DataPair word, TraitsData traits, DataReader reader)
    {
        var values = new WordValues<T>(KeyedBy is not null);
        if (KeyedBy is null)
        {
            values.Value = reader.ReadFields(word.Key, word.Value, TypedFields, Key, Key);
        }
        else if (word.Value is DataMap keys)
        {
            foreach (var (key, fields) in keys.Pairs)
                values.AddPending(key.Text, reader.ReadFields(key, fields, TypedFields, Key, $"{Key}.{key.Text}"));
        }
        else if (word.Value is not DataValue { IsNull: true })
        {
            reader.Diagnostics.Error(word.Value.Range, $"`{Key}` is a map with one entry per {KeyedBy}: `{Key}: {{ <{KeyedBy}>: {{ ... }} }}`.");
        }
        traits.Add(values);
    }

    internal override IReadOnlyList<string> NumberKeys(IReadOnlyList<TraitsData> all)
    {
        if (KeyedBy is null) return [];
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var traits in all)
            if (traits.Find<T>() is { } word)
                foreach (var (key, _) in word.Pending) keys.Add(key);
        List<string> ordered = [.. keys];
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < ordered.Count; i++) numbers.Add(ordered[i], i);
        foreach (var traits in all) traits.Find<T>()?.Number(numbers);
        return ordered;
    }
}

/// <summary>
/// Every section and word a game declares: the generated <c>LoumData.Shapes</c> of its assembly
/// (decision 89), passed to <see cref="GameData.LoadFolder"/>. Loum adds its own (<c>sim:</c>).
/// </summary>
public sealed class DataShapes
{
    /// <summary>The sections and words of one assembly; built by generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public DataShapes(IReadOnlyList<SectionShape> sections, IReadOnlyList<WordShape> words)
    {
        Sections = sections;
        Words = words;
    }

    /// <summary>The sections, in order of their keys once combined.</summary>
    public IReadOnlyList<SectionShape> Sections { get; }

    /// <summary>The words, in order of their keys once combined.</summary>
    public IReadOnlyList<WordShape> Words { get; }

    /// <summary>The shape of <typeparamref name="T"/>, for the generated list.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static SectionShape Section<T>() where T : struct, ISectionData<T> => T.Shape;

    /// <summary>The shape of <typeparamref name="T"/>, for the generated list.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static WordShape Word<T>() where T : struct, IWordData<T> => T.Shape;

    /// <summary>
    /// The declarations of several assemblies together, in order of their keys.
    /// </summary>
    /// <exception cref="ArgumentException">Two declarations share a key: each key is declared once.</exception>
    public static DataShapes Combine(params DataShapes[] parts)
    {
        List<SectionShape> sections = [.. parts.SelectMany(part => part.Sections)];
        List<WordShape> words = [.. parts.SelectMany(part => part.Words)];
        // By key, then type: two declarations of one key are named in the same order every time (D5).
        sections.Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key) is var order and not 0 ? order : string.CompareOrdinal(a.Type.FullName, b.Type.FullName));
        words.Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key) is var order and not 0 ? order : string.CompareOrdinal(a.Type.FullName, b.Type.FullName));
        for (var i = 1; i < sections.Count; i++)
            if (sections[i].Key == sections[i - 1].Key)
                throw new ArgumentException($"The section `{sections[i].Key}` is declared by both {sections[i - 1].Type} and {sections[i].Type}: declare each key once.", nameof(parts));
        for (var i = 1; i < words.Count; i++)
            if (words[i].Key == words[i - 1].Key)
                throw new ArgumentException($"The word `{words[i].Key}` is declared by both {words[i - 1].Type} and {words[i].Type}: declare each key once.", nameof(parts));
        return new DataShapes(sections, words);
    }
}
