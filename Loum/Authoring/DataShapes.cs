using System.ComponentModel;

namespace Loum.Authoring;

/// <summary>
/// A struct declared with <see cref="SectionAttribute"/>: the generator implements it with the
/// struct's field list (decision 88).
/// </summary>
public interface ISectionData<T>
    where T : struct, ISectionData<T>
{
    /// <summary>The section's key and fields, written by the generator.</summary>
    static abstract SectionShape<T> Shape { get; }
}

/// <summary>
/// A section whose entries are things in the world, <c>[Section("units", Spawns = true)]</c>: the
/// generator adds it, and only its ids can be spawned (decision 109).
/// </summary>
public interface ISpawnData<T> : ISectionData<T>
    where T : struct, ISpawnData<T>;

/// <summary>A struct declared with <see cref="WordAttribute"/>: the generator implements it with its field list.</summary>
public interface IWordData<T>
    where T : struct, IWordData<T>
{
    /// <summary>The word's key, sections and fields, written by the generator.</summary>
    static abstract WordShape<T> Shape { get; }
}

/// <summary>Fills one field of a data struct; generated (decision 88).</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public delegate void Setter<T, in TValue>(ref T target, TValue value);

/// <summary>Reads one field of a data struct back, for the dump and the bake (decisions 114 and 119); generated.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public delegate TValue Getter<T, out TValue>(in T source);

/// <summary>
/// A game's own check of one entry, run once every file is read and every id resolved (decision 94).
/// </summary>
/// <param name="entry">The entry, as read.</param>
/// <param name="self">Its id, to compare with what it points to.</param>
/// <param name="check">Reports errors at the place of a field or of an id in it.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public delegate void EntryCheck<T>(in T entry, Id<T> self, DataCheck check)
    where T : struct, ISectionData<T>;

/// <summary>
/// A word's own <c>Bake</c> (decision 104): writes one value of the word onto the prefab of the
/// entry it's on, through <paramref name="bake"/>.
/// </summary>
/// <param name="data">The word's value, as read: one per key for a keyed word.</param>
/// <param name="bake">Writes to the prefab being baked, and only during the call.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public delegate void WordBaker<T>(in T data, WordBake bake)
    where T : struct, IWordData<T>;

/// <summary>A section's key, kind and fields, for the reader, <c>check</c> and the language server.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class SectionShape
{
    /// <exception cref="ArgumentException">
    /// <paramref name="key"/> isn't snake_case (decision 131; the generator's LOUM1204), or
    /// <paramref name="scope"/> isn't a word a scope can be (decision 208; LOUM1220).
    /// </exception>
    private protected SectionShape(string key, bool single, Type type, IReadOnlyList<FieldShape> fields, string? scope)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!DataKeys.IsSnakeCase(key))
            throw new ArgumentException(DataKeys.Refusal(key), nameof(key));
        if (scope is not null && (single || !DataKeys.IsSnakeCase(scope) || IsLoumScope(scope)))
        {
            throw new ArgumentException(
                $"`{scope}` can't name `{key}` in a scope: a snake_case word, not `self`, `type` or `camp`, on a section of entries (decision 208).",
                nameof(scope)
            );
        }
        Key = key;
        Single = single;
        Type = type;
        Fields = fields;
        Scope = scope;
    }

    /// <summary>The scopes Loum names itself (decision 205): no section takes them.</summary>
    internal static bool IsLoumScope(string word) => word is "self" or "type" or "camp";

    /// <summary>The word a scope names this section's level of a chain by (decision 208), or null.</summary>
    public string? Scope { get; }

    /// <summary>The section's key in the data.</summary>
    public string Key { get; }

    /// <summary>True for one block across all files, false for entries keyed by id.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Naming",
        "CA1720",
        Justification = "The data's word for a one-block section, not the type System.Single."
    )]
    public bool Single { get; }

    /// <summary>The struct its entries are read into.</summary>
    public Type Type { get; }

    /// <summary>
    /// True for Loum's <c>gauges:</c>, whose entries are written under a word and keyed by their
    /// stat's path, <c>needs.hunger</c> (decision 174); false for every other section.
    /// </summary>
    internal bool Grouped => Type == typeof(GaugeEntry);

    /// <summary>Its fields, in declaration order.</summary>
    public IReadOnlyList<FieldShape> Fields { get; }

    /// <summary>
    /// True for a section that may have its own block of words (decision 285): entries keyed by
    /// id, written under <c>types:</c>, holding words; never named traits (decision 291) nor a
    /// one-block section.
    /// </summary>
    internal bool HoldsBlock =>
        !Single
        && !Grouped
        && Type != typeof(TraitEntry)
        && Fields.AsValueEnumerable().Any(static fieldShape => fieldShape.HoldsWords);

    internal abstract SectionTable CreateTable(IReadOnlyList<string> keys);
}

/// <summary>The shape of one section's struct; built by generated code only.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class SectionShape<T> : SectionShape
    where T : struct, ISectionData<T>
{
    /// <summary>The section <paramref name="key"/>, read into <typeparamref name="T"/> by <paramref name="fields"/>.</summary>
    /// <param name="check">The game's own check of each entry (decision 94), or null.</param>
    /// <param name="scope">The word a scope names this section by (decision 208), or null.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Naming",
        "CA1720",
        Justification = "The data's word for a one-block section, not the type System.Single."
    )]
    public SectionShape(
        string key,
        bool single,
        IReadOnlyList<FieldShape<T>> fields,
        EntryCheck<T>? check = null,
        string? scope = null
    )
        : base(key, single, typeof(T), fields, scope)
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
    /// <exception cref="ArgumentException">
    /// <paramref name="key"/> isn't snake_case (decision 131; the generator's LOUM1204), or is
    /// `include`, `look`, `modifiers` or `while` (decisions 152, 167 and 196; LOUM1219).
    /// </exception>
    private protected WordShape(
        string key,
        string? keyedBy,
        IReadOnlyList<Type> on,
        Type type,
        IReadOnlyList<FieldShape> fields,
        bool stats
    )
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!DataKeys.IsSnakeCase(key))
            throw new ArgumentException(DataKeys.Refusal(key), nameof(key));
        Key = key;
        KeyedBy = keyedBy;
        On = on;
        Type = type;
        Fields = fields;
        if (key is DataReader.Include or DataReader.Look or DataReader.Modifiers or DataReader.While)
        {
            throw new ArgumentException(
                $"No word is named `{key}`: `include` lists a block's named traits, `modifiers` its modifiers, `while` its conditional traits and `look` is an entry's (decisions 152, 167 and 196).",
                nameof(key)
            );
        }

        if (stats && keyedBy is null)
        {
            throw new ArgumentException(
                $"`{key}` holds one value: a word of stats is keyed (decision 160).",
                nameof(stats)
            );
        }

        Stats = stats;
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

    /// <summary>True when each of its keys is a stat from 0 to 100 % (decision 160): what a <see cref="Stat"/> may name.</summary>
    public bool Stats { get; }

    /// <summary>True when the word has a <c>Bake</c>: without one it's read and checked, and not in the sim (decision 108).</summary>
    public abstract bool Bakes { get; }

    /// <summary>Reads the word under one entry's <c>traits:</c> into <paramref name="traits"/>.</summary>
    internal abstract void Read(DataPair word, TraitsData traits, DataReader reader);

    /// <summary>Makes the load's keys of a keyed word, one object each, and gives every entry's values theirs.</summary>
    internal abstract WordKeys NumberKeys(IReadOnlyList<TraitsData> all);

    /// <summary>
    /// Bakes the word's values on one entry, if it writes the word, through <paramref name="bake"/>:
    /// once, or once per key with that key's entity from <paramref name="keyEntities"/>.
    /// </summary>
    internal abstract void Bake(TraitsData traits, WordBake bake, IReadOnlyList<Ecs.Entity> keyEntities);

    /// <summary>Writes the word's values on one entry, if it writes the word, as lines of the dump under <paramref name="path"/>.</summary>
    internal abstract void Dump(TraitsData traits, string path, DataDump dump);

    /// <summary>The word's values on one entry as the bake's C# (<c>builder.Word(...)</c>), or null when it doesn't write the word.</summary>
    internal abstract string? Code(TraitsData traits, ContentCode code);

    /// <summary>What the word writes on these words: each key's place, or -1 for a word holding one value; nothing when it isn't there.</summary>
    internal abstract IEnumerable<int> Writes(TraitsData traits);

    /// <summary>Adds to <paramref name="into"/> what <paramref name="from"/> writes of the word and it doesn't yet: the earlier wins (decision 165).</summary>
    internal abstract void Fill(TraitsData into, TraitsData from);
}

/// <summary>A word's keys in one load: their text in ordinal order, and the one key object of each (decision 106).</summary>
internal sealed record WordKeys(IReadOnlyList<string> Names, Array Objects);

/// <summary>The shape of one word's struct; built by generated code only.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class WordShape<T> : WordShape
    where T : struct, IWordData<T>
{
    /// <summary>The word <paramref name="key"/>, allowed in the sections of <paramref name="on"/>.</summary>
    /// <param name="bake">The word's own <c>Bake</c> (decision 104), or null: not in the sim yet (decision 108).</param>
    /// <param name="stats">True when each key is a stat (decision 160): only for a keyed word.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="stats"/> on a word with no <paramref name="keyedBy"/>, or a key `include`, `look` or `modifiers`.
    /// </exception>
    public WordShape(
        string key,
        string? keyedBy,
        IReadOnlyList<Type> on,
        IReadOnlyList<FieldShape<T>> fields,
        WordBaker<T>? bake = null,
        bool stats = false
    )
        : base(key, keyedBy, on, typeof(T), fields, stats)
    {
        TypedFields = fields;
        Baker = bake;
    }

    internal IReadOnlyList<FieldShape<T>> TypedFields { get; }

    private WordBaker<T>? Baker { get; }

    /// <inheritdoc/>
    public override bool Bakes => Baker is not null;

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
            {
                DataKeys.Check(key, reader.Diagnostics); // decision 131
                values.AddPending(key.Text, reader.ReadFields(key, fields, TypedFields, Key, $"{Key}.{key.Text}"));
            }
        }
        else if (word.Value is not DataValue { IsNull: true })
        {
            reader.Diagnostics.Error(
                word.Value.Range,
                $"`{Key}` is a map with one entry per {KeyedBy}: `{Key}: {{ <{KeyedBy}>: {{ ... }} }}`."
            );
        }
        traits.Add(values);
    }

    internal override IEnumerable<int> Writes(TraitsData traits)
    {
        if (traits.Find<T>() is not { } word)
            return [];
        return word.Keyed ? word.Items.AsValueEnumerable().Select(static item => item.Key.Index).ToArray() : [-1];
    }

    internal override void Fill(TraitsData into, TraitsData from)
    {
        if (from.Find<T>() is not { } word)
            return;
        var have = into.Find<T>();
        if (!word.Keyed)
        {
            if (have is null)
                into.Add(new WordValues<T>(keyed: false) { Value = word.Value });
            return;
        }
        var items = have?.Items ?? [];
        var added = word
            .Items.AsValueEnumerable()
            .Where(item => !items.AsValueEnumerable().Any(kept => kept.Key.Index == item.Key.Index))
            .ToArray();
        if (have is null)
        {
            have = new WordValues<T>(keyed: true);
            into.Add(have);
        }
        have.SetItems([.. items, .. added]);
    }

    internal override WordKeys NumberKeys(IReadOnlyList<TraitsData> all)
    {
        if (KeyedBy is null)
            return new WordKeys([], Array.Empty<WordKey<T>>());
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var traits in all)
        {
            if (traits.Find<T>() is { } word)
            {
                foreach (var (key, _) in word.Pending)
                    names.Add(key);
            }
        }

        List<string> ordered = [.. names];
        var objects = new WordKey<T>[ordered.Count];
        var byName = new Dictionary<string, WordKey<T>>(StringComparer.Ordinal);
        for (var i = 0; i < ordered.Count; i++)
            byName.Add(ordered[i], objects[i] = new WordKey<T>(i));
        foreach (var traits in all)
            traits.Find<T>()?.Number(byName);
        return new WordKeys(ordered, objects);
    }

    internal override void Bake(TraitsData traits, WordBake bake, IReadOnlyList<Ecs.Entity> keyEntities)
    {
        if (Baker is null || traits.Find<T>() is not { } word)
            return;
        if (!word.Keyed)
        {
            var value = word.Value;
            bake.Run(Baker, in value, Ecs.Entity.None);
            return;
        }
        foreach (ref readonly var item in word.Items.AsSpan())
            bake.Run(Baker, in item.Data, keyEntities[item.Key.Index]);
    }

    internal override void Dump(TraitsData traits, string path, DataDump dump)
    {
        if (traits.Find<T>() is not { } word)
            return;
        if (!word.Keyed)
        {
            dump.Entry(path);
            var value = word.Value;
            foreach (var field in TypedFields)
                field.Dump(in value, path, dump);
            return;
        }
        dump.Entry(path); // written with no key at all is still written
        foreach (ref readonly var item in word.Items.AsSpan())
        {
            var at = $"{path}.{DataDump.Key(dump.Data.Key(item.Key))}";
            dump.Entry(at);
            foreach (var field in TypedFields)
                field.Dump(in item.Data, at, dump);
        }
    }

    internal override string? Code(TraitsData traits, ContentCode code)
    {
        if (traits.Find<T>() is not { } word)
            return null;
        if (!word.Keyed)
        {
            var value = word.Value;
            return $"{ContentCode.Builder}.Word({code.Struct(in value, TypedFields)})";
        }
        var items = new List<string>();
        foreach (ref readonly var item in word.Items.AsSpan())
            items.Add($"({code.Key(item.Key)}, {code.Struct(in item.Data, TypedFields)})");
        return $"{ContentCode.Builder}.Keyed<{ContentCode.TypeName(typeof(T))}>([{string.Join(", ", items)}])";
    }
}

/// <summary>
/// Every section and word a game declares: the generated <c>LoumData.Shapes</c> of its assembly
/// (decision 89), part of its <see cref="GameDefinition"/> (decision 111). Loum adds its own (<c>sim:</c>).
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
    public static SectionShape Section<T>()
        where T : struct, ISectionData<T> => T.Shape;

    /// <summary>The shape of <typeparamref name="T"/>, for the generated list.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static WordShape Word<T>()
        where T : struct, IWordData<T> => T.Shape;

    /// <summary>
    /// The declarations of several assemblies together, in order of their keys.
    /// </summary>
    /// <exception cref="ArgumentException">Two declarations share a key: each key is declared once.</exception>
    public static DataShapes Combine(params DataShapes[] parts)
    {
        List<SectionShape> sections = [.. parts.AsValueEnumerable().SelectMany(part => part.Sections)];
        List<WordShape> words = [.. parts.AsValueEnumerable().SelectMany(part => part.Words)];
        // By key, then type: two declarations of one key are named in the same order every time (D5).
        sections.Sort(
            static (a, b) =>
                string.CompareOrdinal(a.Key, b.Key) is var order and not 0
                    ? order
                    : string.CompareOrdinal(a.Type.FullName, b.Type.FullName)
        );
        words.Sort(
            static (a, b) =>
                string.CompareOrdinal(a.Key, b.Key) is var order and not 0
                    ? order
                    : string.CompareOrdinal(a.Type.FullName, b.Type.FullName)
        );
        for (var i = 1; i < sections.Count; i++)
        {
            if (sections[i].Key == sections[i - 1].Key)
            {
                throw new ArgumentException(
                    $"The section `{sections[i].Key}` is declared by both {sections[i - 1].Type} and {sections[i].Type}: declare each key once.",
                    nameof(parts)
                );
            }
        }

        // Decision 208: a scope's word names one section.
        for (var i = 0; i < sections.Count; i++)
        {
            for (var j = i + 1; j < sections.Count; j++)
            {
                if (sections[i].Scope is { } scope && sections[j].Scope == scope)
                {
                    throw new ArgumentException(
                        $"The scope `{scope}` names both `{sections[i].Key}` and `{sections[j].Key}`: each scope word names one section.",
                        nameof(parts)
                    );
                }
            }
        }

        for (var i = 1; i < words.Count; i++)
        {
            if (words[i].Key == words[i - 1].Key)
            {
                throw new ArgumentException(
                    $"The word `{words[i].Key}` is declared by both {words[i - 1].Type} and {words[i].Type}: declare each key once.",
                    nameof(parts)
                );
            }
        }

        return new DataShapes(sections, words);
    }
}
