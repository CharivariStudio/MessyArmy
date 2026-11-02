using System.ComponentModel;

namespace Loum.Authoring;

/// <summary>
/// Builds a <see cref="GameData"/> from literals: what the bake's generated code calls
/// (decision 114), so a release gets the same data the YAML loads, with no parsing. Only generated
/// code uses it: the data was checked when it was baked, so nothing here checks it again beyond
/// what keeps the result whole: every id and key its own, keys in order and unique, every entry
/// and look given once, nothing given after <see cref="Build"/>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class GameDataBuilder
{
    private readonly GameDefinition _game;
    private readonly DataShapes _shapes;
    private readonly Dictionary<Type, SectionTable> _tables = [];
    private readonly Dictionary<Type, WordKeys> _keys = [];
    private readonly HashSet<Stat> _stats = new(ReferenceEqualityComparer.Instance); // the stats Stat handed out
    private readonly HashSet<Modifier> _modifiers = new(ReferenceEqualityComparer.Instance); // those Modifier made
    private readonly Dictionary<(Type Section, int Index), (Type Section, int Index, SourceRange At)> _links = [];
    private readonly Dictionary<(Type Section, int Index), TraitsData> _traits = [];
    private readonly HashSet<(Type Section, int Index)> _given = [];
    private readonly HashSet<(Type Section, int Index)> _looked = [];
    private readonly Looks _looks = Looks.Baked();
    private bool _built;

    /// <summary>A builder for data of <paramref name="game"/>, as <see cref="GameData.LoadFolder"/> loads with it.</summary>
    public GameDataBuilder(GameDefinition game)
    {
        ArgumentNullException.ThrowIfNull(game);
        _game = game;
        _shapes = GameData.Combined(game);
    }

    /// <summary>A one-block section's value (<c>sim:</c>).</summary>
    /// <exception cref="ArgumentException">A field names an id that isn't this builder's.</exception>
    public void Settings<T>(T value)
        where T : struct, ISectionData<T>
    {
        Open();
        if (!T.Shape.Single)
            throw new InvalidOperationException($"`{T.Shape.Key}` has entries: give them with Section and Entry.");
        OwnsIds(in value, T.Shape.TypedFields, T.Shape.Key);
        var table = (SectionTable<T>)Table<T>([T.Shape.Key]);
        table.Set(0, in value);
        _given.Add((typeof(T), 0));
    }

    /// <summary>A section's ids, in ordinal order as the loader numbers them: one id object per entry.</summary>
    /// <exception cref="ArgumentException">The keys aren't in ordinal order, or one is there twice, or one isn't an entry's key (snake_case; a gauge's <c>word.key</c>, decision 174).</exception>
    public Id<T>[] Section<T>(string[] keys)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(keys);
        Open();
        if (T.Shape.Single)
            throw new InvalidOperationException($"`{T.Shape.Key}` is one block: give it with Settings.");
        string[] copy = [.. keys];
        Ordered(copy, T.Shape.Key, nameof(keys), T.Shape.Grouped);
        return [.. ((SectionTable<T>)Table<T>(copy)).Ids]; // a copy: the table's own stays as built
    }

    /// <summary>A keyed word's keys, in ordinal order: one key object each (decision 106).</summary>
    /// <exception cref="ArgumentException">The keys aren't in ordinal order, or one is there twice, or one isn't snake_case.</exception>
    public WordKey<T>[] Keys<T>(string[] names)
        where T : struct, IWordData<T>
    {
        ArgumentNullException.ThrowIfNull(names);
        Open();
        Declared<T>();
        if (T.Shape.KeyedBy is null)
            throw new InvalidOperationException($"`{T.Shape.Key}` holds one value: it has no keys.");
        if (_keys.ContainsKey(typeof(T)))
            throw new InvalidOperationException($"The keys of `{T.Shape.Key}` are given once.");
        string[] copy = [.. names];
        Ordered(copy, T.Shape.Key, nameof(names));
        var objects = new WordKey<T>[copy.Length];
        for (var i = 0; i < objects.Length; i++)
            objects[i] = new WordKey<T>(i);
        _keys.Add(typeof(T), new WordKeys(copy, objects));
        return [.. objects]; // a copy: the data's own stays as built
    }

    /// <summary>One entry, whole: its fields, its <c>is</c> and its words, as the reader would have read them.</summary>
    /// <exception cref="ArgumentException">The id, or one the entry names, isn't this builder's; or the entry is given twice.</exception>
    public void Entry<T>(Id<T> id, T entry)
        where T : struct, ISectionData<T>
    {
        Open();
        var table = Own(id);
        OwnsIds(in entry, T.Shape.TypedFields, $"{T.Shape.Key}.{table.Keys[id.Index]}");
        if (
            T
                .Shape.TypedFields.AsValueEnumerable()
                .Select(field => field.TraitsOf(in entry))
                .FirstOrDefault(static t => t is not null)
                is { } words
            && !ReferenceEquals(words.Owner, this)
        )
        {
            throw new ArgumentException(
                $"`{T.Shape.Key}.{table.Keys[id.Index]}`'s words aren't this builder's: make them with its Traits.",
                nameof(entry)
            );
        }
        // Recorded only once every check passed: a refused entry is still not given.
        if (!_given.Add((typeof(T), id.Index)))
        {
            throw new ArgumentException(
                $"The `{T.Shape.Key}` entry {table.Keys[id.Index]} is given twice.",
                nameof(id)
            );
        }

        var (link, traits) = table.Set(id.Index, in entry);
        if (link is { } at)
            _links[(typeof(T), id.Index)] = (at.Section, at.Index, default);
        if (traits is not null)
            _traits[(typeof(T), id.Index)] = traits;
    }

    /// <summary>An entry's look values (decision 100): each field, its type's name (<c>text</c>), its value.</summary>
    /// <exception cref="ArgumentException">The id isn't this builder's, or the entry's look is given twice.</exception>
    public void Look<T>(Id<T> id, (string Field, string Type, string Value)[] values)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(values);
        Open();
        var table = Own(id);
        var looks = new List<LookValue>();
        foreach (var (field, type, value) in values)
        {
            try
            {
                looks.Add(new LookValue(field, Looks.TypeOf(type), value, default));
            }
            catch (ArgumentException e)
            {
                throw new ArgumentException($"`{type}` isn't a look type.", nameof(values), e);
            }
        }
        if (!_looked.Add((typeof(T), id.Index)))
        {
            throw new ArgumentException(
                $"The look of `{T.Shape.Key}` entry {table.Keys[id.Index]} is given twice.",
                nameof(id)
            );
        }

        _looks.Set(T.Shape.Key, id.Index, looks);
    }

    /// <summary>An id map's value, in the order of the ids.</summary>
    /// <exception cref="ArgumentException">An id isn't this builder's, or is there twice.</exception>
    public IdMap<T, long> IdMap<T>((Id<T> Id, long Value)[] items)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(items);
        Open();
        foreach (var (id, _) in items)
            Own(id);
        (Id<T> Id, long Value)[] sorted = [.. items];
        Array.Sort(sorted, static (a, b) => a.Id.Index.CompareTo(b.Id.Index));
        for (var i = 1; i < sorted.Length; i++)
        {
            if (sorted[i].Id == sorted[i - 1].Id)
                throw new ArgumentException($"An id map of `{T.Shape.Key}` names an entry twice.", nameof(items));
        }

        return new IdMap<T, long>(sorted);
    }

    /// <summary>A stat's path (decision 160), naming one of this builder's keys of a word of stats.</summary>
    /// <exception cref="ArgumentException">The key isn't this builder's, or its word's keys aren't stats.</exception>
    public Stat Stat<T>(WordKey<T> key)
        where T : struct, IWordData<T>
    {
        ArgumentNullException.ThrowIfNull(key);
        Open();
        Declared<T>();
        if (!T.Shape.Stats)
        {
            throw new ArgumentException(
                $"`{T.Shape.Key}`'s keys aren't stats: a stat is a key of a word of stats.",
                nameof(key)
            );
        }

        if (
            !_keys.TryGetValue(typeof(T), out var keys)
            || key.Index >= keys.Objects.Length
            || !ReferenceEquals(keys.Objects.GetValue(key.Index), key)
        )
        {
            throw new ArgumentException(
                $"This key of `{T.Shape.Key}` isn't this builder's: take it from its Keys.",
                nameof(key)
            );
        }

        var stat = new Stat(T.Shape.Key, keys.Names[key.Index]);
        stat.Resolve(T.Shape, key.Index);
        _stats.Add(stat);
        return stat;
    }

    /// <summary>Names with their numbers, in the data's order.</summary>
    /// <exception cref="ArgumentException">A name isn't snake_case, or is there twice.</exception>
    public NameMap NameMap((string Name, long Value)[] items)
    {
        ArgumentNullException.ThrowIfNull(items);
        Open();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, _) in items)
        {
            if (!DataKeys.IsSnakeCase(name))
                throw new ArgumentException(DataKeys.Refusal(name), nameof(items));
            if (!seen.Add(name))
                throw new ArgumentException($"`{name}` is there twice: each name once.", nameof(items));
        }

        return new NameMap([.. items]);
    }

    /// <summary>An entry's words.</summary>
    /// <exception cref="ArgumentException">A word is there twice.</exception>
    public Words Traits(BakedWord[] words) => Traits(words, [], []);

    /// <summary>An entry's words and the named traits it includes, with no modifier.</summary>
    /// <exception cref="ArgumentException">A word is there twice, or a trait isn't this builder's.</exception>
    public Words Traits(BakedWord[] words, Id<TraitEntry>[] include) => Traits(words, include, []);

    /// <summary>A modifier (decision 152): <paramref name="flat"/> in sim units, or <paramref name="percent"/>, not both.</summary>
    /// <exception cref="ArgumentException">The stat isn't this builder's, both numbers are set, or one is past ±<see cref="Ecs.Limits.Bound"/>.</exception>
    public Modifier Modifier(Stat stat, StatPart part, long flat, long percent)
    {
        ArgumentNullException.ThrowIfNull(stat);
        Open();
        if (!_stats.Contains(stat))
            throw new ArgumentException("The stat isn't this builder's: make it with its Stat.", nameof(stat));
        if (flat != 0 && percent != 0)
            throw new ArgumentException("A modifier is `flat` or `percent`, one of them.", nameof(percent));
        if (flat is > Ecs.Limits.Bound or < -Ecs.Limits.Bound || percent is > Ecs.Limits.Bound or < -Ecs.Limits.Bound)
        {
            throw new ArgumentException(
                $"A modifier's numbers stay within ±{Ecs.Limits.Bound} (decision 151): {flat}, {percent}.",
                nameof(flat)
            );
        }

        var modifier = new Modifier(stat, part, flat, percent);
        _modifiers.Add(modifier);
        return modifier;
    }

    /// <summary>
    /// An entry's words, the named traits it includes (decision 165) and its modifiers (decision
    /// 152), in the order written.
    /// </summary>
    /// <exception cref="ArgumentException">A word is there twice, or a trait isn't this builder's.</exception>
    public Words Traits(BakedWord[] words, Id<TraitEntry>[] include, Modifier[] modifiers)
    {
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(include);
        ArgumentNullException.ThrowIfNull(modifiers);
        Open();
        var traits = new TraitsData { Owner = this };
        foreach (var modifier in modifiers)
        {
            if (modifier is null || !_modifiers.Contains(modifier))
            {
                throw new ArgumentException(
                    "A modifier isn't this builder's: make it with its Modifier.",
                    nameof(modifiers)
                );
            }
        }

        traits.Modifiers.AddRange(modifiers);
        foreach (var trait in include)
        {
            Own(trait);
            traits.Includes.Add((trait.Index, default));
        }
        var seen = new HashSet<Type>();
        foreach (var word in words)
        {
            ArgumentNullException.ThrowIfNull(word, nameof(words));
            if (!ReferenceEquals(word.Owner, this))
            {
                throw new ArgumentException(
                    $"{word.Type.Name} isn't this builder's: make it with its Word or Keyed.",
                    nameof(words)
                );
            }

            if (!seen.Add(word.Type))
                throw new ArgumentException($"An entry's words name {word.Type.Name} twice.", nameof(words));
            word.AddTo(traits);
        }
        return new Words(traits);
    }

    /// <summary>A word holding one value.</summary>
    /// <exception cref="ArgumentException">A field names an id that isn't this builder's.</exception>
    public BakedWord Word<T>(T value)
        where T : struct, IWordData<T>
    {
        Open();
        Declared<T>();
        if (T.Shape.KeyedBy is not null)
            throw new InvalidOperationException($"`{T.Shape.Key}` is keyed: give it with Keyed.");
        OwnsIds(in value, T.Shape.TypedFields, T.Shape.Key);
        return new BakedWord(this, typeof(T), traits => traits.Add(new WordValues<T>(keyed: false) { Value = value }));
    }

    /// <summary>A keyed word's values, one per key of this builder.</summary>
    /// <exception cref="ArgumentException">A key isn't this builder's or is there twice, or a field names an id that isn't this builder's.</exception>
    public BakedWord Keyed<T>((WordKey<T> Key, T Data)[] values)
        where T : struct, IWordData<T>
    {
        ArgumentNullException.ThrowIfNull(values);
        Open();
        Declared<T>();
        var keys = _keys.TryGetValue(typeof(T), out var given)
            ? (WordKey<T>[])given.Objects
            : throw new InvalidOperationException($"Give the keys of `{T.Shape.Key}` with Keys first.");
        var seen = new HashSet<int>();
        foreach (var (key, data) in values)
        {
            ArgumentNullException.ThrowIfNull(key, nameof(values));
            if (key.Index >= keys.Length || !ReferenceEquals(keys[key.Index], key))
                throw new ArgumentException($"A key of `{T.Shape.Key}` isn't this builder's.", nameof(values));
            if (!seen.Add(key.Index))
            {
                throw new ArgumentException(
                    $"`{T.Shape.Key}` names the key {given.Names[key.Index]} twice.",
                    nameof(values)
                );
            }

            OwnsIds(in data, T.Shape.TypedFields, $"{T.Shape.Key}.{given.Names[key.Index]}");
        }
        (WordKey<T> Key, T Data)[] items = [.. values];
        return new BakedWord(
            this,
            typeof(T),
            traits =>
            {
                var word = new WordValues<T>(keyed: true);
                word.SetItems(items);
                traits.Add(word);
            }
        );
    }

    /// <summary>The data, once: every section the game declares, those given no entries empty.</summary>
    /// <exception cref="InvalidOperationException">
    /// Built twice, an entry not given, or includes the loader would refuse (decision 165): two
    /// writing the same key, one coming back to its trait, or a word brought where it isn't allowed.
    /// </exception>
    public GameData Build()
    {
        if (_built)
            throw new InvalidOperationException("A GameDataBuilder builds once.");
        _built = true;
        var tables = new List<SectionTable>();
        foreach (var shape in _shapes.Sections)
        {
            // A one-block section not given holds its default values, as when the data doesn't write
            // it; unless it has a required field, which the loader would have reported missing.
            if (
                shape.Single
                && !_tables.ContainsKey(shape.Type)
                && shape.Fields.AsValueEnumerable().Any(static field => field.Required)
            )
            {
                throw new InvalidOperationException($"`{shape.Key}` isn't given: give it with Settings.");
            }

            var table = _tables.TryGetValue(shape.Type, out var given)
                ? given
                : shape.CreateTable(shape.Single ? [shape.Key] : []);
            for (var i = 0; i < table.Keys.Count && !shape.Single; i++)
            {
                if (!_given.Contains((shape.Type, i)))
                    throw new InvalidOperationException($"`{shape.Key}` entry {table.Keys[i]} isn't given.");
            }

            tables.Add(table);
        }
        var keys = new Dictionary<Type, WordKeys>();
        foreach (var word in _shapes.Words)
            keys.Add(word.Type, _keys.GetValueOrDefault(word.Type) ?? word.NumberKeys([]));
        var sim = (
            (SectionTable<SimSettings>)tables.AsValueEnumerable().First(static t => t.Shape.Type == typeof(SimSettings))
        ).Entries[0];
        var data = new GameData(_game, _shapes, tables, keys, _links, _traits, _looks, (int)sim.TicksPerSecond);
        data.ExpandIncludes(static (_, message) => throw new InvalidOperationException(message));
        return data;
    }

    private void Declared<T>()
        where T : struct, IWordData<T>
    {
        if (!_shapes.Words.AsValueEnumerable().Contains(T.Shape))
            throw new InvalidOperationException($"{typeof(T).Name} isn't among the game's words.");
    }

    private void Open()
    {
        if (_built)
        {
            throw new InvalidOperationException(
                "This GameDataBuilder has built its data: nothing is given after Build."
            );
        }
    }

    // Every id a value's fields hold is this builder's: data built from literals never names another load.
    private void OwnsIds<T>(in T value, IReadOnlyList<FieldShape<T>> fields, string what)
        where T : struct
    {
        foreach (var field in fields)
        {
            if (
                !field.IdsOwned(
                    in value,
                    (section, index, id) => _tables.TryGetValue(section, out var table) && table.Owns(index, id)
                )
            )
            {
                throw new ArgumentException(
                    $"`{what}.{field.Name}` names an id that isn't this builder's.",
                    nameof(value)
                );
            }
        }
    }

    private SectionTable Table<T>(string[] keys)
        where T : struct, ISectionData<T>
    {
        if (_tables.ContainsKey(typeof(T)))
            throw new InvalidOperationException($"`{T.Shape.Key}` is given once.");
        if (!_shapes.Sections.AsValueEnumerable().Contains(T.Shape))
            throw new InvalidOperationException($"{typeof(T).Name} isn't among the game's sections.");
        var table = T.Shape.CreateTable(keys);
        _tables.Add(typeof(T), table);
        return table;
    }

    private SectionTable<T> Own<T>(Id<T> id)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(id);
        return _tables.TryGetValue(typeof(T), out var table) && table.Owns(id.Index, id)
            ? (SectionTable<T>)table
            : throw new ArgumentException($"This id of `{T.Shape.Key}` isn't this builder's.", nameof(id));
    }

    // In the loader's order and form (decisions 70 and 131): data built from literals has the keys a load would.
    private static void Ordered(string[] keys, string of, string parameter, bool grouped = false)
    {
        foreach (var key in keys)
        {
            if (key is null || !DataKeys.IsEntryKey(key, grouped))
            {
                throw new ArgumentException(
                    key is null
                        ? $"A key of `{of}` is null."
                        : $"A key of `{of}`: {DataKeys.EntryKeyRefusal(key, grouped)}",
                    parameter
                );
            }
        }

        for (var i = 1; i < keys.Length; i++)
        {
            if (string.CompareOrdinal(keys[i - 1], keys[i]) >= 0)
            {
                throw new ArgumentException(
                    $"The keys of `{of}` are given once each, in ordinal order: {keys[i - 1]} then {keys[i]}.",
                    parameter
                );
            }
        }
    }
}

/// <summary>One word of an entry, as the bake gives it: added to the entry's words when they're built.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class BakedWord
{
    /// <summary>A word made by <paramref name="owner"/>, which alone takes it into an entry's words.</summary>
    /// <param name="type">The word's data type, so an entry's words name it once.</param>
    /// <param name="addTo">Adds the word's values to an entry's words.</param>
    internal BakedWord(GameDataBuilder owner, Type type, Action<TraitsData> addTo)
    {
        Owner = owner;
        Type = type;
        AddTo = addTo;
    }

    /// <summary>The builder that made it.</summary>
    internal GameDataBuilder Owner { get; }

    /// <summary>The word's data type, <c>NeedData</c>.</summary>
    internal Type Type { get; }

    /// <summary>Adds the word's values to an entry's words.</summary>
    internal Action<TraitsData> AddTo { get; }
}
