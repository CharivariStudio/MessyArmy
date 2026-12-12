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
    private readonly Dictionary<Type, TraitKeys> _keys = [];
    private readonly HashSet<Stat> _stats = new(ReferenceEqualityComparer.Instance); // the stats Stat handed out
    private readonly HashSet<ConditionOp> _ops = new(ReferenceEqualityComparer.Instance); // the condition operations made
    private readonly HashSet<WhileScope> _scopes = new(ReferenceEqualityComparer.Instance); // the scopes made, beside Self and Type
    private readonly HashSet<WhileRule> _whiles = new(ReferenceEqualityComparer.Instance); // those While made
    private readonly HashSet<Effect> _effects = new(ReferenceEqualityComparer.Instance); // those Effect made
    private readonly HashSet<Hook> _hooks = new(ReferenceEqualityComparer.Instance); // those OnEnter, OnExit and On made
    private readonly HashSet<WhileGrant> _grants = new(ReferenceEqualityComparer.Instance); // the blocks Grant made
    private readonly Dictionary<(Type Section, int Index), (Type Section, int Index, SourceRange At)> _links = [];
    private readonly Dictionary<(Type Section, int Index), TraitsData> _traits = [];
    private readonly Dictionary<Type, TraitsData> _blocks = [];
    private readonly Dictionary<(Type Section, int Index), TraitsData> _shared = [];
    private readonly Dictionary<Type, TraitsData> _sharedBlocks = [];
    private readonly HashSet<TraitsData> _placed = new(ReferenceEqualityComparer.Instance); // traits given an entry or a block: each to one (decision 294's Held is its own)
    private readonly HashSet<(Type Section, int Index)> _given = [];
    private readonly HashSet<(Type Section, int Index)> _looked = [];
    private readonly Looks _looks = Looks.Baked();
    private string[] _jobLayers = [];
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
    /// <exception cref="ArgumentException">The keys aren't in ordinal order, or one is there twice, or one isn't an entry's key (snake_case, decision 131).</exception>
    public Id<T>[] Section<T>(string[] keys)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(keys);
        Open();
        if (T.Shape.Single)
            throw new InvalidOperationException($"`{T.Shape.Key}` is one block: give it with Settings.");
        string[] copy = [.. keys];
        Ordered(copy, T.Shape.Key, nameof(keys));
        return [.. ((SectionTable<T>)Table<T>(copy)).Ids]; // a copy: the table's own stays as built
    }

    /// <summary>A keyed trait's keys, in ordinal order: one key object each (decision 106).</summary>
    /// <exception cref="ArgumentException">
    /// The keys aren't in ordinal order, or one is there twice, or one isn't snake_case; a stat's
    /// key is its trait's and its own, two snake_case parts, <c>hunger.value</c> (decision 304).
    /// </exception>
    public TraitKey<T>[] Keys<T>(string[] names)
        where T : struct, ITraitData<T>
    {
        ArgumentNullException.ThrowIfNull(names);
        Open();
        Declared<T>();
        if (T.Shape.KeyedBy is null)
            throw new InvalidOperationException($"`{T.Shape.Key}` holds one value: it has no keys.");
        if (_keys.ContainsKey(typeof(T)))
            throw new InvalidOperationException($"The keys of `{T.Shape.Key}` are given once.");
        string[] copy = [.. names];
        Ordered(copy, T.Shape.Key, nameof(names), stats: typeof(T) == typeof(StatData));
        var objects = new TraitKey<T>[copy.Length];
        for (var i = 0; i < objects.Length; i++)
            objects[i] = new TraitKey<T>(i);
        _keys.Add(typeof(T), new TraitKeys(copy, objects));
        return [.. objects]; // a copy: the data's own stays as built
    }

    /// <summary>One entry, whole: its fields, its <c>is</c> and its traits, as the reader would have read them.</summary>
    /// <exception cref="ArgumentException">The id, or one the entry names, isn't this builder's; the entry is given twice; or its traits were given another entry or a block.</exception>
    public void Entry<T>(Id<T> id, T entry)
        where T : struct, ISectionData<T>
    {
        Open();
        entry = Whole(entry, T.Shape.TypedFields);
        var table = Own(id);
        OwnsIds(in entry, T.Shape.TypedFields, $"{T.Shape.Key}.{table.Keys[id.Index]}");
        // Its traits and its shared block (decision 327), each this builder's and given to it alone.
        TraitsData[] given =
        [
            .. T
                .Shape.TypedFields.AsValueEnumerable()
                .Where(static field => field.HoldsTraits || field.HoldsShared)
                .Select(field => field.TraitsOf(in entry))
                .Where(static t => t is not null)
                .Select(static t => t!), // !: the nulls are left out above
        ];
        foreach (var block in given)
        {
            if (!ReferenceEquals(block.Owner, this))
            {
                throw new ArgumentException(
                    $"`{T.Shape.Key}.{table.Keys[id.Index]}`'s traits aren't this builder's: make them with its Traits.",
                    nameof(entry)
                );
            }
            // Decision 294: an entry's traits hold what it holds, its chain merged: never another's too.
            if (_placed.Contains(block) || given.AsValueEnumerable().Count(b => ReferenceEquals(b, block)) > 1)
            {
                throw new ArgumentException(
                    $"`{T.Shape.Key}.{table.Keys[id.Index]}`'s traits are given already: make each block with its own Traits.",
                    nameof(entry)
                );
            }
        }
        foreach (var field in T.Shape.TypedFields)
        {
            if (field.HoldsShared && field.TraitsOf(in entry) is { } sharedBlock)
                HoldsShareable(sharedBlock, $"`{T.Shape.Key}.{table.Keys[id.Index]}`'s shared block", nameof(entry));
        }
        // Recorded only once every check passed: a refused entry is still not given.
        if (!_given.Add((typeof(T), id.Index)))
        {
            throw new ArgumentException(
                $"The `{T.Shape.Key}` entry {table.Keys[id.Index]} is given twice.",
                nameof(id)
            );
        }
        foreach (var block in given)
            _placed.Add(block);

        var (link, traits, shared) = table.Set(id.Index, in entry);
        if (link is { } at)
            _links[(typeof(T), id.Index)] = (at.Section, at.Index, default);
        if (traits is not null)
            _traits[(typeof(T), id.Index)] = traits;
        if (shared is not null)
            _shared[(typeof(T), id.Index)] = shared;
    }

    /// <summary>The job layers, <c>jobs.layers</c>, top first (decision 513), as the load read them.</summary>
    /// <exception cref="ArgumentException">A layer isn't snake_case, or is given twice.</exception>
    public void JobLayers(IReadOnlyList<string> layers)
    {
        ArgumentNullException.ThrowIfNull(layers);
        Open();
        foreach (var layer in layers)
        {
            if (!DataKeys.IsSnakeCase(layer))
                throw new ArgumentException(DataKeys.Refusal(layer), nameof(layers));
        }
        if (layers.AsValueEnumerable().Distinct().Count() != layers.Count)
            throw new ArgumentException("Each job layer is given once (decision 513).", nameof(layers));
        _jobLayers = [.. layers];
    }

    /// <summary>A section's own block of traits (decision 285), which each of its entries holds.</summary>
    /// <exception cref="ArgumentException">The traits aren't this builder's or were given an entry already, or the section's block is given twice.</exception>
    /// <exception cref="InvalidOperationException">The section isn't the game's, or has no block: one block, named traits, or entries holding no traits.</exception>
    public void Block<T>(TraitBlock traits)
        where T : struct, ISectionData<T>
    {
        Open();
        if (!_shapes.Sections.AsValueEnumerable().Contains(T.Shape))
            throw new InvalidOperationException($"{typeof(T).Name} isn't among the game's sections.");
        if (!T.Shape.HoldsBlock)
        {
            throw new InvalidOperationException(
                $"`{T.Shape.Key}` has no section block (decisions 285 and 291): only a section whose entries hold traits has one, named traits' aside."
            );
        }
        if (traits.Data is not { } data || !ReferenceEquals(data.Owner, this))
        {
            throw new ArgumentException(
                $"`{T.Shape.Key}`'s block isn't this builder's: make it with its Traits.",
                nameof(traits)
            );
        }
        if (_placed.Contains(data))
        {
            throw new ArgumentException(
                $"`{T.Shape.Key}`'s block's traits are given already: make them with their own Traits.",
                nameof(traits)
            );
        }
        if (!_blocks.TryAdd(typeof(T), data))
            throw new ArgumentException($"`{T.Shape.Key}`'s block is given twice.", nameof(traits));
        _placed.Add(data);
    }

    /// <summary>A section's own shared block (decisions 285 and 327), which each of its entries' types holds as its own.</summary>
    /// <exception cref="ArgumentException">The traits aren't this builder's or were given elsewhere already, or the section's shared block is given twice.</exception>
    /// <exception cref="InvalidOperationException">The section isn't the game's, or its entries have no shared side (no <c>Shared</c> field).</exception>
    public void SharedBlock<T>(TraitBlock traits)
        where T : struct, ISectionData<T>
    {
        Open();
        if (!_shapes.Sections.AsValueEnumerable().Contains(T.Shape))
            throw new InvalidOperationException($"{typeof(T).Name} isn't among the game's sections.");
        if (!T.Shape.HoldsShared)
        {
            throw new InvalidOperationException(
                $"`{T.Shape.Key}` has no shared side: its entries declare no `Shared` field (decision 327)."
            );
        }
        if (traits.Data is not { } data || !ReferenceEquals(data.Owner, this))
        {
            throw new ArgumentException(
                $"`{T.Shape.Key}`'s shared block isn't this builder's: make it with its Traits.",
                nameof(traits)
            );
        }
        if (_placed.Contains(data))
        {
            throw new ArgumentException(
                $"`{T.Shape.Key}`'s shared block's traits are given already: make them with their own Traits.",
                nameof(traits)
            );
        }
        HoldsShareable(data, $"`{T.Shape.Key}`'s shared block", nameof(traits));
        if (!_sharedBlocks.TryAdd(typeof(T), data))
            throw new ArgumentException($"`{T.Shape.Key}`'s shared block is given twice.", nameof(traits));
        _placed.Add(data);
    }

    // Decisions 316, 327, 332 and 334: a shared block holds what the reader reads there, its
    // `include`s, `while`s, averages, modifiers and a game's traits a type holds as one, and the
    // tunes of the type's own stats (decision 288), as `GameData`'s own check lets them through.
    private void HoldsShareable(TraitsData shared, string what, string parameter)
    {
        foreach (var shape in _shapes.TraitShapes)
        {
            if (!shape.ReadInShared && shape.Type != typeof(StatData) && shape.Has(shared))
            {
                throw new ArgumentException(
                    $"{what} holds `{shape.Key}`: a shared block holds `include`s, `while`s, averages, modifiers and its own stats' tunes, for now (decision 316).",
                    parameter
                );
            }
        }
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

    /// <summary>An id list's value (decision 249), in the order of the ids.</summary>
    /// <exception cref="ArgumentException">It's empty, or an id isn't this builder's, or is there twice.</exception>
    public IdList<T> IdList<T>(Id<T>[] ids)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(ids);
        Open();
        if (ids.Length == 0)
            throw new ArgumentException($"An id list of `{T.Shape.Key}` names at least one entry.", nameof(ids));
        foreach (var id in ids)
            Own(id);
        Id<T>[] sorted = [.. ids];
        Array.Sort(sorted, static (a, b) => a.Index.CompareTo(b.Index));
        for (var i = 1; i < sorted.Length; i++)
        {
            if (sorted[i] == sorted[i - 1])
                throw new ArgumentException($"An id list of `{T.Shape.Key}` names an entry twice.", nameof(ids));
        }
        return new IdList<T>(sorted);
    }

    /// <summary>An id map's value, in the order of the ids.</summary>
    /// <exception cref="ArgumentException">An id isn't this builder's, or is there twice.</exception>
    public IdMap<T, long> IdMap<T>((Id<T> Id, long Value)[] items)
        where T : struct, ISectionData<T> => new(Sorted(items, "An id map"));

    /// <summary>
    /// A quota's value (decision 502): its counts, in the order of the ids, and its <c>any</c>, null when not written,
    /// so it merges down a chain as the load's does (decision 293).
    /// </summary>
    /// <exception cref="ArgumentException">An id isn't this builder's, or is there twice.</exception>
    public IdQuota<T> IdQuota<T>((Id<T> Id, long Value)[] items, long? any)
        where T : struct, ISectionData<T> => new(Sorted(items, "A quota"), any, _tables.GetValueOrDefault(typeof(T)));

    // The pairs of an id map or a quota, each id this builder's and named once, in the order of the ids.
    private (Id<T> Id, long Value)[] Sorted<T>((Id<T> Id, long Value)[] items, string what)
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
                throw new ArgumentException($"{what} of `{T.Shape.Key}` names an entry twice.", nameof(items));
        }

        return sorted;
    }

    /// <summary>A stat (decisions 276 and 297), by one of this builder's keys of <see cref="StatData"/>: a named trait's own.</summary>
    /// <exception cref="ArgumentException">The key isn't this builder's.</exception>
    public Stat Stat(TraitKey<StatData> key)
    {
        ArgumentNullException.ThrowIfNull(key);
        Open();
        if (
            !_keys.TryGetValue(typeof(StatData), out var keys)
            || key.Index >= keys.Objects.Length
            || !ReferenceEquals(keys.Objects.GetValue(key.Index), key)
        )
        {
            throw new ArgumentException(
                "This key of `stats` isn't this builder's: take it from its Keys.",
                nameof(key)
            );
        }

        var stat = new Stat(keys.Names[key.Index]);
        stat.Resolve(StatData.Trait, key.Index);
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

    /// <summary>An entry's traits.</summary>
    /// <exception cref="ArgumentException">A trait is there twice.</exception>
    public TraitBlock Traits(BakedTrait[] traits) => Traits(traits, [], []);

    /// <summary>An entry's traits and the named traits it includes, with no modifier.</summary>
    /// <exception cref="ArgumentException">A trait is there twice, or a named trait isn't this builder's.</exception>
    public TraitBlock Traits(BakedTrait[] traits, Id<TraitEntry>[] include) => Traits(traits, include, []);

    /// <summary>The scope a section's word names (decision 208): <c>faction</c>, the faction of the subject's chain.</summary>
    /// <exception cref="ArgumentException">No section of the game declares <paramref name="scope"/>.</exception>
    public WhileScope Scope(string scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        Open();
        var section = _shapes.Sections.AsValueEnumerable().FirstOrDefault(s => s.Scope == scope);
        if (section is null)
        {
            throw new ArgumentException(
                $"No section declares the scope `{scope}`: take `WhileScope.Self`, `WhileScope.Type`, a section's scope word, or a template.",
                nameof(scope)
            );
        }

        return Made(_scopes, WhileScope.Relative(section.Type));
    }

    /// <summary>One template, named with its section (decision 205): <c>factions.goblin</c>.</summary>
    /// <exception cref="ArgumentException">The id isn't this builder's, or names a named trait or a gauge.</exception>
    public WhileScope Scope<T>(Id<T> template)
        where T : struct, ISectionData<T>
    {
        Open();
        Template(template, nameof(template));
        return Made(_scopes, WhileScope.Named(typeof(T), template.Index));
    }

    /// <summary>
    /// One effect of the form <typeparamref name="T"/> (decision 341), its fields as given: every
    /// field it holds written, applying to its subject, always.
    /// </summary>
    /// <exception cref="ArgumentException">The form isn't the game's or Loum's, or a field names an id that isn't this builder's.</exception>
    public Effect Effect<T>(T value)
        where T : struct, IEffectData<T> => Effect(value, Held(in value, T.Shape.TypedFields), WhileScope.Self, 100);

    // A value given whole: every field set inside a block given with no bits (one built by hand) counts as written too;
    // the bake's come with theirs (decision 501).
    private static T Whole<T>(T value, IReadOnlyList<FieldShape<T>> fields)
        where T : struct
    {
        foreach (var field in fields)
            field.WriteWhole(ref value);
        return value;
    }

    // The fields a value given whole holds, a bit each.
    private static ulong Held<T>(in T value, IReadOnlyList<FieldShape<T>> fields)
        where T : struct
    {
        ulong written = 0;
        for (var f = 0; f < fields.Count; f++)
        {
            if (fields[f].IsSet(in value))
                written |= 1UL << f;
        }
        return written;
    }

    /// <summary>One effect of the form <typeparamref name="T"/>: <paramref name="written"/> its fields, a bit each, applying at <paramref name="scope"/> <paramref name="chance"/> times in 100.</summary>
    /// <exception cref="ArgumentException">
    /// The form isn't the game's or Loum's or isn't run yet, a field names an id that isn't this
    /// builder's, a required field isn't written, the scope isn't this builder's, or the chance is
    /// outside 0 to 100.
    /// </exception>
    public Effect Effect<T>(T value, ulong written, WhileScope scope, long chance)
        where T : struct, IEffectData<T>
    {
        Open();
        value = Whole(value, T.Shape.TypedFields); // an effect is whole as written (decision 341), a block in it too
        var shape = T.Shape;
        if (!_shapes.Effects.AsValueEnumerable().Contains(shape))
            throw new ArgumentException($"{typeof(T).Name} isn't among the game's effects.", nameof(value));
        if (!shape.Runs)
        {
            throw new ArgumentException(
                $"{shape.Form} isn't run yet: it comes with {EffectShape.Later} (decision 337), as the loader leaves it out.",
                nameof(value)
            );
        }
        OwnsIds(in value, shape.TypedFields, shape.Verb);
        for (var f = 0; f < shape.TypedFields.Count; f++)
        {
            if (shape.TypedFields[f].Required && (written & (1UL << f)) == 0)
                throw new ArgumentException($"`{shape.Verb}` needs `{shape.TypedFields[f].Name}`.", nameof(written));
        }
        if (chance is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(chance), "A chance is a whole percent from 0 to 100.");
        return Made(_effects, (Effect)new Effect<T>(shape, value, written, default, Scoped(scope), chance));
    }

    /// <summary>A hook on entering <paramref name="zone"/> (decisions 248 and 339): <c>on_enter_&lt;zone&gt;</c>.</summary>
    /// <exception cref="ArgumentException">The zone or an effect isn't this builder's. A trait that is no zone is refused by <see cref="Build"/>.</exception>
    public Hook OnEnter(Id<TraitEntry> zone, Effect[] effects) => Zone(zone, HookKind.Enter, effects);

    /// <summary>A hook on leaving <paramref name="zone"/>: <c>on_exit_&lt;zone&gt;</c>.</summary>
    /// <exception cref="ArgumentException">The zone or an effect isn't this builder's. A trait that is no zone is refused by <see cref="Build"/>.</exception>
    public Hook OnExit(Id<TraitEntry> zone, Effect[] effects) => Zone(zone, HookKind.Exit, effects);

    /// <summary>A hook on the declared event <typeparamref name="TEvent"/> (decision 342): <c>on_&lt;name&gt;</c>.</summary>
    /// <exception cref="ArgumentException">The event isn't the game's, or an effect isn't this builder's.</exception>
    public Hook On<TEvent>(Effect[] effects)
        where TEvent : struct, IHookEvent
    {
        Open();
        for (var e = 0; e < _shapes.Events.Count; e++)
        {
            if (_shapes.Events[e].Type == typeof(TEvent))
            {
                return Hooked(
                    new Hook(_shapes.Events[e].Name, default) { Key = new HookKey(HookKind.Declared, e) },
                    effects
                );
            }
        }
        throw new ArgumentException($"{typeof(TEvent).Name} isn't among the game's events.", nameof(effects));
    }

    private Hook Zone(Id<TraitEntry> zone, HookKind kind, Effect[] effects)
    {
        Open();
        Own(zone);
        var key = _tables[typeof(TraitEntry)].Keys[zone.Index];
        var name = $"{(kind == HookKind.Enter ? Hook.Enter : Hook.Exit)}{key}";
        return Hooked(new Hook(name, default) { Key = new HookKey(kind, zone.Index) }, effects);
    }

    private Hook Hooked(Hook hook, Effect[] effects)
    {
        ArgumentNullException.ThrowIfNull(effects);
        foreach (var effect in effects)
        {
            if (effect is null || !_effects.Contains(effect))
            {
                throw new ArgumentException(
                    "An effect isn't this builder's: make it with its Effect.",
                    nameof(effects)
                );
            }
            hook.Effects.Add(effect);
        }
        return Made(_hooks, hook);
    }

    /// <summary>A condition's leaf (decision 204): true when <paramref name="scope"/> has <paramref name="trait"/>.</summary>
    /// <exception cref="ArgumentException">The trait or the scope isn't this builder's.</exception>
    public ConditionOp Has(Id<TraitEntry> trait, WhileScope scope)
    {
        Open();
        Own(trait);
        return Made(_ops, new ConditionOp(ConditionCode.Has, Scoped(scope)) { Trait = trait.Index });
    }

    /// <summary>A condition's leaf: true when <paramref name="entry"/> is in <paramref name="scope"/>'s chain (decision 206).</summary>
    /// <exception cref="ArgumentException">The entry or the scope isn't this builder's, or the entry is a named trait or a gauge.</exception>
    public ConditionOp Is<T>(Id<T> entry, WhileScope scope)
        where T : struct, ISectionData<T>
    {
        Open();
        Template(entry, nameof(entry));
        return Made(_ops, new ConditionOp(ConditionCode.Is, Scoped(scope)) { Entry = (typeof(T), entry.Index) });
    }

    /// <summary>A condition's leaf: true when <paramref name="scope"/> is in a range of one gauge's zones, each bound optional.</summary>
    /// <exception cref="ArgumentException">A zone or the scope isn't this builder's, or neither bound is given.</exception>
    public ConditionOp Zones(Id<TraitEntry>? min, Id<TraitEntry>? max, WhileScope scope)
    {
        Open();
        if (min is null && max is null)
            throw new ArgumentException("A range of zones has `min`, `max` or both.", nameof(min));
        if (min is not null)
            Own(min);
        if (max is not null)
            Own(max);
        return Made(
            _ops,
            new ConditionOp(ConditionCode.Zones, Scoped(scope)) { Range = (min?.Index ?? -1, max?.Index ?? -1) }
        );
    }

    /// <summary>A condition's leaf (decision 207): true when the stat's value as read is at least <paramref name="bound"/>, in sim units.</summary>
    /// <exception cref="ArgumentException">The stat or the scope isn't this builder's, or a number is out of range.</exception>
    public ConditionOp AtLeast(Stat stat, long bound, long margin, WhileScope scope) =>
        Threshold(ConditionCode.AtLeast, stat, bound, margin, scope);

    /// <summary>A condition's leaf (decision 207): true when the stat's value as read is below <paramref name="bound"/>, in sim units.</summary>
    /// <exception cref="ArgumentException">The stat or the scope isn't this builder's, or a number is out of range.</exception>
    public ConditionOp Below(Stat stat, long bound, long margin, WhileScope scope) =>
        Threshold(ConditionCode.Below, stat, bound, margin, scope);

    /// <summary>The operation before it, negated.</summary>
    public ConditionOp Not()
    {
        Open();
        return Made(_ops, new ConditionOp(ConditionCode.Not, null));
    }

    /// <summary>True when every one of the <paramref name="count"/> operations' truths before it is.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is below 1.</exception>
    public ConditionOp All(int count) => Combine(ConditionCode.All, count);

    /// <summary>True when any of the <paramref name="count"/> operations' truths before it is.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is below 1.</exception>
    public ConditionOp Any(int count) => Combine(ConditionCode.Any, count);

    /// <summary>One block of a <c>while</c>'s grants (decision 212): what <paramref name="receiver"/> holds while it's true.</summary>
    /// <exception cref="ArgumentException">
    /// The receiver or the grants aren't this builder's, or the grants hold a trait declared in C#
    /// other than a line trait, or a <c>while</c> (decisions 154 and 318: what can be gained in play
    /// is line traits, as modifiers, and named traits).
    /// </exception>
    public WhileGrant Grant(WhileScope receiver, TraitBlock grants)
    {
        Open();
        if (grants.Data is not { Owner: var owner } data || !ReferenceEquals(owner, this))
            throw new ArgumentException("The grants aren't this builder's: make them with its Traits.", nameof(grants));
        if (
            data.Whiles.Count > 0
            || _shapes.TraitShapes.AsValueEnumerable().Any(w => w.Writes(data).AsValueEnumerable().Any())
        )
        {
            throw new ArgumentException(
                "A `while` grants line traits, as modifiers, and named traits (decisions 154 and 318): no other trait declared in C#, no `while`.",
                nameof(grants)
            );
        }

        return Made(_grants, new WhileGrant(Scoped(receiver), data));
    }

    /// <summary>
    /// A <c>while</c> (decision 196): each of <paramref name="grants"/> held by its receiver while
    /// <paramref name="when"/>, in postfix order (decision 204), is true.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// An operation or a block isn't this builder's, there's no block, or the operations don't
    /// leave exactly one truth.
    /// </exception>
    public WhileRule While(ConditionOp[] when, WhileGrant[] grants)
    {
        ArgumentNullException.ThrowIfNull(when);
        ArgumentNullException.ThrowIfNull(grants);
        Open();
        var truths = 0;
        foreach (var op in when)
        {
            if (op is null || !_ops.Contains(op))
            {
                throw new ArgumentException(
                    "An operation isn't this builder's: make it with its Has, Is, Zones…",
                    nameof(when)
                );
            }
            var popped =
                op.IsLeaf ? 0
                : op.Code == ConditionCode.Not ? 1
                : op.Count;
            if (truths < popped)
            {
                throw new ArgumentException(
                    $"`{op.Code}` combines {popped} truth(s), and only {truths} come before it.",
                    nameof(when)
                );
            }
            truths += 1 - popped;
        }
        if (truths != 1)
        {
            throw new ArgumentException(
                $"A condition leaves one truth, not {truths}: combine them with All or Any.",
                nameof(when)
            );
        }
        if (grants.Length == 0)
            throw new ArgumentException("A `while` grants at least one block.", nameof(grants));
        foreach (var grant in grants)
        {
            if (grant is null || !_grants.Contains(grant))
                throw new ArgumentException("A block isn't this builder's: make it with its Grant.", nameof(grants));
        }

        return Made(_whiles, new WhileRule([.. when], [.. grants], default)); // copies: the rule stays as checked
    }

    private ConditionOp Threshold(ConditionCode code, Stat stat, long bound, long margin, WhileScope scope)
    {
        ArgumentNullException.ThrowIfNull(stat);
        Open();
        if (!_stats.Contains(stat))
            throw new ArgumentException("The stat isn't this builder's: make it with its Stat.", nameof(stat));
        if (bound is > Ecs.Limits.Bound or < -Ecs.Limits.Bound || margin is < 0 or > Ecs.Limits.Bound)
        {
            throw new ArgumentException(
                $"A threshold's bound stays within ±{Ecs.Limits.Bound} and its margin within 0 to it (decision 151): {bound}, {margin}.",
                nameof(bound)
            );
        }

        return Made(_ops, new ConditionOp(code, Scoped(scope)) { Threshold = (stat, bound, margin) });
    }

    private ConditionOp Combine(ConditionCode code, int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        Open();
        return Made(_ops, new ConditionOp(code, null) { Count = count });
    }

    // Self and Type are everyone's; any other scope is one this builder made.
    private WhileScope Scoped(WhileScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope != WhileScope.Self && scope != WhileScope.Type && !_scopes.Contains(scope))
            throw new ArgumentException("The scope isn't this builder's: make it with its Scope.", nameof(scope));
        return scope;
    }

    // An entry of a chain (decisions 205 and 206): this builder's, not a named trait.
    private void Template<T>(Id<T> id, string parameter)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(id, parameter);
        Own(id);
        if (typeof(T) == typeof(TraitEntry))
            throw new ArgumentException($"`{T.Shape.Key}` isn't a section of templates a chain holds.", parameter);
    }

    private static TMade Made<TMade>(HashSet<TMade> made, TMade value)
    {
        made.Add(value);
        return value;
    }

    /// <summary>A stat and its part (decision 322), for a field naming one, as a modifier's <c>stat</c>.</summary>
    /// <exception cref="ArgumentException">The stat isn't this builder's.</exception>
    public StatPath StatPath(Stat stat, StatPart part)
    {
        ArgumentNullException.ThrowIfNull(stat);
        Open();
        if (!_stats.Contains(stat))
            throw new ArgumentException("The stat isn't this builder's: make it with its Stat.", nameof(stat));
        return new StatPath(stat, part);
    }

    /// <summary>
    /// An entry's traits, the named traits it includes (decision 165) and its conditional traits
    /// (decision 196), in the order written; its modifiers among its traits, a line trait's
    /// (decision 318).
    /// </summary>
    /// <exception cref="ArgumentException">A trait is there twice, or a named trait or a <c>while</c> isn't this builder's.</exception>
    public TraitBlock Traits(BakedTrait[] traits, Id<TraitEntry>[] include, WhileRule[] whiles) =>
        Traits(traits, include, whiles, []);

    /// <summary>An entry's traits, its named traits, its <c>while</c>s and its hooks (decision 248).</summary>
    /// <exception cref="ArgumentException">A trait is there twice, a part isn't this builder's, or two hooks answer one event.</exception>
    public TraitBlock Traits(BakedTrait[] traits, Id<TraitEntry>[] include, WhileRule[] whiles, Hook[] hooks)
    {
        ArgumentNullException.ThrowIfNull(traits);
        ArgumentNullException.ThrowIfNull(include);
        ArgumentNullException.ThrowIfNull(whiles);
        ArgumentNullException.ThrowIfNull(hooks);
        Open();
        var built = new TraitsData { Owner = this };
        foreach (var hook in hooks)
        {
            if (hook is null || !_hooks.Contains(hook))
            {
                throw new ArgumentException(
                    "A hook isn't this builder's: make it with its OnEnter, OnExit or On.",
                    nameof(hooks)
                );
            }
            if (built.Hooks.AsValueEnumerable().Any(h => h.Event == hook.Event))
            {
                throw new ArgumentException(
                    $"A block answers `{Hook.Prefix}{hook.Event}` once: one hook a key.",
                    nameof(hooks)
                );
            }
            built.Hooks.Add(hook);
        }
        foreach (var rule in whiles)
        {
            if (rule is null || !_whiles.Contains(rule))
                throw new ArgumentException("A `while` isn't this builder's: make it with its While.", nameof(whiles));
        }
        built.Whiles.AddRange(whiles);
        foreach (var trait in include)
        {
            Own(trait);
            built.Includes.Add((trait.Index, default));
        }
        var seen = new HashSet<Type>();
        foreach (var trait in traits)
        {
            ArgumentNullException.ThrowIfNull(trait, nameof(traits));
            if (!ReferenceEquals(trait.Owner, this))
            {
                throw new ArgumentException(
                    $"{trait.Type.Name} isn't this builder's: make it with its Trait, Keyed or Lines.",
                    nameof(traits)
                );
            }

            if (!seen.Add(trait.Type))
                throw new ArgumentException($"An entry's traits name {trait.Type.Name} twice.", nameof(traits));
            trait.AddTo(built);
        }
        return new TraitBlock(built);
    }

    /// <summary>A trait holding one value, written whole: every field it holds counts as written.</summary>
    /// <exception cref="ArgumentException">A field names an id that isn't this builder's.</exception>
    public BakedTrait Trait<T>(T value)
        where T : struct, ITraitData<T>
    {
        value = Whole(value, T.Shape.TypedFields);
        return Trait(value, T.Shape.SetFields(in value));
    }

    /// <summary>
    /// A trait holding one value, with the fields it writes, a bit each in the trait's order (decision
    /// 292): those it doesn't come from further up its chain. A block in it comes with its own, as the bake gives it
    /// (decision 501): one built by hand comes with none, so give such a trait whole.
    /// </summary>
    /// <exception cref="ArgumentException">A field names an id that isn't this builder's, or a bit names no field.</exception>
    public BakedTrait Trait<T>(T value, ulong written)
        where T : struct, ITraitData<T>
    {
        Open();
        Declared<T>();
        if (T.Shape.KeyedBy is not null)
            throw new InvalidOperationException($"`{T.Shape.Key}` is keyed: give it with Keyed.");
        OwnsIds(in value, T.Shape.TypedFields, T.Shape.Key);
        Fields<T>(written, nameof(written));
        return new BakedTrait(
            this,
            typeof(T),
            traits => traits.Add(new TraitValues<T>(keyed: false) { Value = value, Written = written })
        );
    }

    /// <summary>
    /// A keyed trait's values, one per key of this builder, each with the fields it writes (decision 292), a block in one
    /// with its own as the bake gives it (decision 501).
    /// </summary>
    /// <exception cref="ArgumentException">A key isn't this builder's or is there twice, a field names an id that isn't this builder's, or a bit names no field.</exception>
    public BakedTrait Keyed<T>((TraitKey<T> Key, T Data, ulong Written)[] values)
        where T : struct, ITraitData<T>
    {
        ArgumentNullException.ThrowIfNull(values);
        Open();
        Declared<T>();
        var keys = _keys.TryGetValue(typeof(T), out var given)
            ? (TraitKey<T>[])given.Objects
            : throw new InvalidOperationException($"Give the keys of `{T.Shape.Key}` with Keys first.");
        var seen = new HashSet<int>();
        foreach (var (key, data, written) in values)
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
            Fields<T>(written, nameof(values));
        }
        (TraitKey<T> Key, T Data, ulong Written, SourceRange At)[] items =
        [
            .. values.AsValueEnumerable().Select(static v => (v.Key, v.Data, v.Written, default(SourceRange))),
        ];
        return new BakedTrait(
            this,
            typeof(T),
            traits =>
            {
                var trait = new TraitValues<T>(keyed: true);
                trait.SetItems(items);
                traits.Add(trait);
            }
        );
    }

    /// <summary>A line trait's lines (decision 318), in the order given, each with the fields it writes.</summary>
    /// <exception cref="ArgumentException">A field names an id or a stat that isn't this builder's, a bit names no field, or a line leaves out a required field.</exception>
    public BakedTrait Lines<T>((T Data, ulong Written)[] lines)
        where T : struct, ITraitData<T>
    {
        ArgumentNullException.ThrowIfNull(lines);
        // A line is whole as written (decision 318), a block in it too: one built by hand, with no bits, counts what it holds.
        lines = [.. lines.AsValueEnumerable().Select(static l => (Whole(l.Data, T.Shape.TypedFields), l.Written))];
        Open();
        Declared<T>();
        if (!T.Shape.Lines)
        {
            throw new InvalidOperationException(
                $"`{T.Shape.Key}` isn't written as lines: give it with Trait or Keyed."
            );
        }
        if (lines.Length == 0)
        {
            throw new ArgumentException(
                $"`{T.Shape.Key}` takes one line at least: a block writing none holds none of the trait (decision 318).",
                nameof(lines)
            );
        }
        foreach (var (data, written) in lines)
        {
            OwnsIds(in data, T.Shape.TypedFields, T.Shape.Key);
            Fields<T>(written, nameof(lines));
            // A line is whole as written (decision 318): no level above gives what it leaves out.
            for (var f = 0; f < T.Shape.TypedFields.Count; f++)
            {
                var field = T.Shape.TypedFields[f];
                if (field.Required && ((written & (1UL << f)) == 0 || !field.IsSet(in data)))
                {
                    throw new ArgumentException($"A {T.Shape.LineNoun} needs {field.Wanted}.", nameof(lines));
                }
                // A block in it is whole too (decision 501).
                if ((written & (1UL << f)) != 0)
                {
                    field.CheckWhole(
                        in data,
                        T.Shape.Key,
                        default,
                        static (_, path, wanted) =>
                            throw new ArgumentException($"`{path}` needs {wanted}.", nameof(lines))
                    );
                }
            }
        }
        (T Data, ulong Written, SourceRange At)[] given =
        [
            .. lines.AsValueEnumerable().Select(static l => (l.Data, l.Written, default(SourceRange))),
        ];
        return new BakedTrait(
            this,
            typeof(T),
            traits =>
            {
                var trait = new TraitValues<T>(keyed: false);
                trait.Lines.AddRange(given);
                traits.Add(trait);
            }
        );
    }

    // A value's written fields name fields of its trait: a bit past them would be a field that isn't there.
    private static void Fields<T>(ulong written, string parameter)
        where T : struct, ITraitData<T>
    {
        var count = T.Shape.TypedFields.Count;
        if (count < SectionShape.MaxFields && written >> count != 0)
            throw new ArgumentException($"`{T.Shape.Key}` has {count} field(s): a written bit names none.", parameter);
    }

    /// <summary>The data, once: every section the game declares, those given no entries empty.</summary>
    /// <exception cref="InvalidOperationException">
    /// Built twice, an entry not given, includes the loader would refuse (decision 165): two
    /// writing the same field, one coming back to its trait, or a trait brought where it isn't
    /// allowed; or a value no level of an entry's chain gives a required field (decision 292).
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
        var keys = new Dictionary<Type, TraitKeys>();
        foreach (var trait in _shapes.TraitShapes)
            keys.Add(trait.Type, _keys.GetValueOrDefault(trait.Type) ?? trait.NumberKeys([]));
        var sim = (
            (SectionTable<SimSettings>)tables.AsValueEnumerable().First(static t => t.Shape.Type == typeof(SimSettings))
        ).Entries[0];
        var data = new GameData(
            _game,
            _shapes,
            tables,
            keys,
            _links,
            _traits,
            _blocks,
            _shared,
            _sharedBlocks,
            _looks,
            (int)sim.TicksPerSecond
        )
        {
            JobLayers = _jobLayers,
        };
        data.LinkZones(static (_, message) => throw new InvalidOperationException(message));
        data.ExpandIncludes(static (_, message) => throw new InvalidOperationException(message));
        data.CheckBuiltHooks();
        data.SettleStorages(static (_, message) => throw new InvalidOperationException(message));
        return data;
    }

    private void Declared<T>()
        where T : struct, ITraitData<T>
    {
        if (!_shapes.TraitShapes.AsValueEnumerable().Contains(T.Shape))
            throw new InvalidOperationException($"{typeof(T).Name} isn't among the game's traits.");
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

    // Every id a value's fields hold is this builder's: data built from literals never names another
    // load; and what a field bounds stays within them (decision 151).
    private void OwnsIds<T>(in T value, IReadOnlyList<FieldShape<T>> fields, string what)
        where T : struct
    {
        foreach (var field in fields)
        {
            if (field.Refusal(in value) is { } why)
                throw new ArgumentException($"`{what}.{field.Name}`: {why}", nameof(value));
            if (
                !field.IdsOwned(
                    in value,
                    (section, index, id) =>
                        section == typeof(StatData)
                            ? id is Stat stat && _stats.Contains(stat)
                            : _tables.TryGetValue(section, out var table) && table.Owns(index, id)
                )
            )
            {
                throw new ArgumentException(
                    $"`{what}.{field.Name}` names an id or a stat that isn't this builder's.",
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
    // `stats`: a stat's key, `hunger.value`, is two snake_case parts (decision 304).
    private static void Ordered(string[] keys, string of, string parameter, bool stats = false)
    {
        foreach (var key in keys)
        {
            if (key is null)
                throw new ArgumentException($"A key of `{of}` is null.", parameter);
            if (
                stats
                && (
                    key.Split('.') is not [var trait, var stat]
                    || !DataKeys.IsSnakeCase(trait)
                    || !DataKeys.IsSnakeCase(stat)
                )
            )
            {
                throw new ArgumentException(
                    $"A key of `{of}`: `{key}` isn't a stat's: write its trait and its name, `hunger.value` (decision 304).",
                    parameter
                );
            }
            if (!stats && !DataKeys.IsSnakeCase(key))
                throw new ArgumentException($"A key of `{of}`: {DataKeys.Refusal(key)}", parameter);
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

/// <summary>One trait of an entry, as the bake gives it: added to the entry's traits when they're built.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class BakedTrait
{
    /// <summary>A trait made by <paramref name="owner"/>, which alone takes it into an entry's traits.</summary>
    /// <param name="type">The trait's data type, so an entry's traits name it once.</param>
    /// <param name="addTo">Adds the trait's values to an entry's traits.</param>
    internal BakedTrait(GameDataBuilder owner, Type type, Action<TraitsData> addTo)
    {
        Owner = owner;
        Type = type;
        AddTo = addTo;
    }

    /// <summary>The builder that made it.</summary>
    internal GameDataBuilder Owner { get; }

    /// <summary>The trait's data type, <c>NeedData</c>.</summary>
    internal Type Type { get; }

    /// <summary>Adds the trait's values to an entry's traits.</summary>
    internal Action<TraitsData> AddTo { get; }
}
