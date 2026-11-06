using System.ComponentModel;
using System.Globalization;
using Loum.Ecs;
using Loum.Values;

namespace Loum.Authoring;

/// <summary>One field of a data struct: its key in the data, its member in C#, whether it's required.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class FieldShape
{
    private protected FieldShape(string name, string member, bool required)
    {
        Name = name;
        Member = member;
        Required = required;
    }

    /// <summary>The field's key in the data, <c>ticks_per_second</c>.</summary>
    public string Name { get; }

    /// <summary>The C# member it fills, <c>TicksPerSecond</c>: what <see cref="DataCheck"/> is given.</summary>
    public string Member { get; }

    /// <summary>True unless its type is nullable (decision 90).</summary>
    public bool Required { get; }

    /// <summary>The entry type an id or id map field points to; null for other fields.</summary>
    internal virtual Type? Target => null;

    /// <summary>What the field holds, in the designer's words, for the language server's hover (decision 81).</summary>
    internal abstract string Kind { get; }

    /// <summary>The keys written inside the field's value, for completion: <c>amount</c> and <c>every</c> for a rate; none for other fields.</summary>
    internal virtual IReadOnlyList<string> SubKeys => [];

    /// <summary>True for a stat (<c>hunger</c>), whose values completion offers from the data.</summary>
    internal virtual bool IsStat => false;

    /// <summary>True for an entry's <c>traits:</c>, a block of traits.</summary>
    internal virtual bool HoldsTraits => false;

    /// <summary><paramref name="kind"/>, then its bounds when it has any: "a whole number, at least 1".</summary>
    private protected static string Bounded(string kind, Bounds bounds) =>
        bounds.None ? kind : $"{kind}, {bounds.Describe()}";
}

/// <summary>A field of <typeparamref name="T"/>, with how to read and fill it.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class FieldShape<T> : FieldShape
    where T : struct
{
    private protected FieldShape(string name, string member, bool required)
        : base(name, member, required) { }

    /// <summary>Reads <paramref name="value"/> into <paramref name="target"/>; reports what's wrong.</summary>
    /// <param name="key">The field's key as written, where a message about the whole field points.</param>
    /// <param name="value">Never a null value: a field written with nothing is a field not written.</param>
    internal abstract void Read(DataValue key, DataNode value, ref T target, DataReader reader);

    /// <summary>Leaves the field unset when it names a stat that didn't resolve (decision 306): true when it did; nothing for another kind.</summary>
    internal virtual bool Unbind(ref T target) => false;

    /// <summary>Writes the field's value as lines of the canonical dump (decision 119), under <paramref name="path"/>; nothing when it isn't set.</summary>
    internal abstract void Dump(in T source, string path, DataDump dump);

    /// <summary>The field's value as a C# expression for the bake (decision 114), or null when it isn't set.</summary>
    internal abstract string? Code(in T source, ContentCode code);

    /// <summary>The entry an <c>is</c> field names, for the chain; null for other fields, or when it isn't set.</summary>
    internal virtual (Type Section, int Index)? LinkOf(in T source) => null;

    /// <summary>The traits a <c>traits</c> field holds; null for other fields, or when it isn't set.</summary>
    internal virtual TraitsData? TraitsOf(in T source) => null;

    /// <summary>True when the field holds a value: one written, or a required one given by the bake.</summary>
    internal abstract bool IsSet(in T source);

    /// <summary>
    /// Takes the field from <paramref name="source"/>, written further up, into <paramref name="target"/>
    /// (decisions 278 and 293): whole when <paramref name="target"/> doesn't write it; when both
    /// do, nothing, but a map keyed by ids or names, which takes the keys it doesn't have.
    /// </summary>
    internal abstract void Merge(ref T target, in T source, bool targetWrote);

    /// <summary>
    /// Gives a <c>traits</c> field <paramref name="traits"/>: an entry that writes none still holds
    /// its section's block (decision 285). Nothing for other fields.
    /// </summary>
    internal virtual void SetTraits(ref T target, TraitsData traits) { }

    /// <summary>
    /// For the bake's builder: true when every id the field holds is one <paramref name="owns"/>
    /// accepts (section, index, the id object), so data built from literals never names another load.
    /// </summary>
    internal virtual bool IdsOwned(in T source, Func<Type, int, object, bool> owns) => true;
}

/// <summary>The fields generated code builds, one factory per kind (decision 88).</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class Field
{
    /// <summary>A whole number in <paramref name="kind"/>, bounded in design units (decision 99).</summary>
    public static FieldShape<T> Number<T>(
        string name,
        string member,
        UnitKind kind,
        bool required,
        long min,
        long max,
        bool exclusive,
        Setter<T, long> set,
        Getter<T, long?> get
    )
        where T : struct => new NumberField<T>(name, member, kind, required, new Bounds(min, max, exclusive), set, get);

    /// <summary>A <see cref="Rate"/>: <c>amount</c> in <paramref name="kind"/>, bounded, every a whole number of ticks.</summary>
    public static FieldShape<T> Rate<T>(
        string name,
        string member,
        UnitKind kind,
        bool required,
        long min,
        long max,
        bool exclusive,
        Setter<T, Rate> set,
        Getter<T, Rate?> get
    )
        where T : struct => new RateField<T>(name, member, kind, required, new Bounds(min, max, exclusive), set, get);

    /// <summary>An id of an entry of <typeparamref name="TTarget"/>'s section (decision 92).</summary>
    public static FieldShape<T> Id<T, TTarget>(
        string name,
        string member,
        bool required,
        Setter<T, Id<TTarget>> set,
        Getter<T, Id<TTarget>?> get
    )
        where T : struct
        where TTarget : struct, ISectionData<TTarget> =>
        new IdField<T, TTarget>(name, member, required, chain: false, set, get);

    /// <summary>The chain: <c>is</c>, an entry of <typeparamref name="TTarget"/>'s section (decision 96).</summary>
    public static FieldShape<T> Is<T, TTarget>(bool required, Setter<T, Id<TTarget>> set, Getter<T, Id<TTarget>?> get)
        where T : struct
        where TTarget : struct, ISectionData<TTarget> =>
        new IdField<T, TTarget>("is", "Is", required, chain: true, set, get);

    /// <summary>A map from ids of <typeparamref name="TTarget"/>'s section to whole numbers, bounded (decision 99).</summary>
    public static FieldShape<T> IdMap<T, TTarget>(
        string name,
        string member,
        bool required,
        long min,
        long max,
        bool exclusive,
        Setter<T, IdMap<TTarget, long>> set,
        Getter<T, IdMap<TTarget, long>?> get
    )
        where T : struct
        where TTarget : struct, ISectionData<TTarget> =>
        new IdMapField<T, TTarget>(name, member, required, new Bounds(min, max, exclusive), set, get);

    /// <summary>A stat, by its trait and its name, <c>hunger.value</c> (decision 304): resolved once every key is known.</summary>
    public static FieldShape<T> Stat<T>(
        string name,
        string member,
        bool required,
        Setter<T, Stat> set,
        Getter<T, Stat?> get
    )
        where T : struct => new StatField<T>(name, member, required, set, get);

    /// <summary>Names the designer picks, each with a whole number in <paramref name="kind"/>, bounded, in the data's order.</summary>
    public static FieldShape<T> NameMap<T>(
        string name,
        string member,
        UnitKind kind,
        bool required,
        long min,
        long max,
        bool exclusive,
        Setter<T, NameMap> set,
        Getter<T, NameMap?> get
    )
        where T : struct =>
        new NameMapField<T>(name, member, kind, required, new Bounds(min, max, exclusive), set, get);

    /// <summary>A yes or no, written <c>true</c> or <c>false</c>: a stat's <c>fixed</c> (decision 284).</summary>
    public static FieldShape<T> Bool<T>(
        string name,
        string member,
        bool required,
        Setter<T, bool> set,
        Getter<T, bool?> get
    )
        where T : struct => new BoolField<T>(name, member, required, set, get);

    /// <summary>The entry's <c>traits:</c>, the traits under it (decision 96).</summary>
    public static FieldShape<T> Traits<T>(bool required, Setter<T, TraitBlock> set, Getter<T, TraitBlock?> get)
        where T : struct => new TraitsField<T>(required, set, get);
}

/// <summary>A field's bounds, in design units; <see cref="long.MinValue"/> and <see cref="long.MaxValue"/> mean none.</summary>
internal readonly record struct Bounds(long Min, long Max, bool Exclusive)
{
    /// <summary>True when <paramref name="value"/>, in design units, is within the bounds.</summary>
    public bool Holds(decimal value) =>
        Exclusive
            ? (Min == long.MinValue || value > Min) && (Max == long.MaxValue || value < Max)
            : value >= Min && value <= Max;

    /// <summary>True when neither bound is set: any value holds.</summary>
    public bool None => Min == long.MinValue && Max == long.MaxValue;

    /// <summary>"between 0 and 100", "more than 0", "at least 1", or nothing when there's no bound.</summary>
    public string Describe()
    {
        bool low = Min != long.MinValue,
            high = Max != long.MaxValue;
        string Of(long value) => value.ToString(CultureInfo.InvariantCulture);
        if (low && high)
            return Exclusive ? $"strictly between {Of(Min)} and {Of(Max)}" : $"between {Of(Min)} and {Of(Max)}";
        if (low)
            return Exclusive ? $"more than {Of(Min)}" : $"at least {Of(Min)}";
        if (!high)
            return "";
        return Exclusive ? $"less than {Of(Max)}" : $"at most {Of(Max)}";
    }
}

/// <summary>A whole number of sim units, from a number in design units.</summary>
internal sealed class NumberField<T>(
    string name,
    string member,
    UnitKind kind,
    bool required,
    Bounds bounds,
    Setter<T, long> set,
    Getter<T, long?> get
) : FieldShape<T>(name, member, required)
    where T : struct
{
    internal override bool IsSet(in T source) => get(in source) is not null;

    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (!targetWrote && get(in source) is { } value)
            set(ref target, value);
    }

    internal override string Kind => Bounded(DesignUnits.Describe(kind), bounds);

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (reader.Number(Name, value, kind, bounds) is { } number)
            set(ref target, number);
    }

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is { } number)
            dump.Line($"{path}.{Name}", dump.Value(number, kind));
    }

    internal override string? Code(in T source, ContentCode code) =>
        get(in source) is { } number ? ContentCode.Long(number) : null;
}

/// <summary>A yes or no, from <c>true</c> or <c>false</c>, unquoted.</summary>
internal sealed class BoolField<T>(string name, string member, bool required, Setter<T, bool> set, Getter<T, bool?> get)
    : FieldShape<T>(name, member, required)
    where T : struct
{
    internal override bool IsSet(in T source) => get(in source) is not null;

    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (!targetWrote && get(in source) is { } value)
            set(ref target, value);
    }

    internal override string Kind => "`true` or `false`";

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (value is DataValue { Quoted: false, Text: "true" or "false" } text)
        {
            set(ref target, text.Text == "true");
            return;
        }
        reader.Diagnostics.Error(value.Range, $"`{Name}` is `true` or `false`.");
    }

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is { } flag)
            dump.Line($"{path}.{Name}", flag ? "true" : "false");
    }

    internal override string? Code(in T source, ContentCode code) =>
        get(in source) is { } flag ? (flag ? "true" : "false") : null;
}

/// <summary>A <see cref="Rate"/>, from <c>{ amount, every }</c>.</summary>
internal sealed class RateField<T>(
    string name,
    string member,
    UnitKind kind,
    bool required,
    Bounds bounds,
    Setter<T, Rate> set,
    Getter<T, Rate?> get
) : FieldShape<T>(name, member, required)
    where T : struct
{
    internal override bool IsSet(in T source) => get(in source) is not null;

    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (!targetWrote && get(in source) is { } value)
            set(ref target, value);
    }

    internal override string Kind =>
        Bounded($"a rate, `{{ amount, every }}`: `amount` {DesignUnits.Describe(kind)}", bounds);

    internal override IReadOnlyList<string> SubKeys => ["amount", "every"];

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is { } rate)
            dump.Line($"{path}.{Name}", dump.Rate(rate, kind));
    }

    internal override string? Code(in T source, ContentCode code) =>
        get(in source) is { } rate
            ? $"new global::Loum.Values.Rate({ContentCode.Long(rate.Amount)}, {ContentCode.Long(rate.Every)})"
            : null;

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (value is not DataMap map)
        {
            reader.Diagnostics.Error(value.Range, $"`{Name}` is a rate: `{{ amount: 1, every: 10s }}`.");
            return;
        }
        reader.ReportUnknown(map, ["amount", "every"], reader.Subject); // already ends with the field's name
        long? amount = null,
            every = null;
        if (map.Get("amount") is { } amountNode)
            amount = reader.Number("amount", amountNode, kind, bounds);
        else
            reader.Diagnostics.Error(key.Range, $"`{Name}` needs `amount`.");
        if (map.Get("every") is { } everyNode)
            every = reader.Duration("every", everyNode);
        else
            reader.Diagnostics.Error(key.Range, $"`{Name}` needs `every`.");
        // Decision 151: a stat's 32-bit columns hold a rate up to Limits.Bound, in amount and in ticks;
        // past it, an error here, at its line, rather than when a sim is made. Said in design units
        // (decision 226); a duration is read only with the tick rate, so `every` has one.
        var tps = reader.TicksPerSecond ?? 1;
        if (amount is { } big and (> Limits.Bound or < -Limits.Bound) && map.Get("amount") is { } bigNode)
        {
            reader.Diagnostics.Error(
                bigNode.Range,
                $"`amount` is at most {DesignUnits.Format(Limits.Bound, kind, tps)}, either way (decision 151): this one is {DesignUnits.Format(big, kind, tps)}."
            );
            amount = null;
        }
        if (every is { } e and > Limits.Bound && map.Get("every") is { } longNode)
        {
            reader.Diagnostics.Error(
                longNode.Range,
                $"`every` is at most {DesignUnits.Duration(Limits.Bound, tps)} (decision 151): this one is {DesignUnits.Duration(e, tps)}."
            );
            every = null;
        }
        if (amount is { } a && every is { } ticks)
            set(ref target, new Rate(a, ticks));
    }
}

/// <summary>A stat, by its name, <c>hunger</c>, resolved by the reader once every key is known (decisions 276 and 297).</summary>
internal sealed class StatField<T>(string name, string member, bool required, Setter<T, Stat> set, Getter<T, Stat?> get)
    : FieldShape<T>(name, member, required)
    where T : struct
{
    internal override bool IsSet(in T source) => get(in source) is not null;

    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (!targetWrote && get(in source) is { } value)
            set(ref target, value);
    }

    internal override string Kind => "a stat, by its trait and its name, as `hunger.value`";

    internal override bool IsStat => true;

    // !: an unset field is null, which its setter takes as any reference.
    internal override bool Unbind(ref T target)
    {
        if (get(in target) is not { Shape: null })
            return false;
        set(ref target, null!);
        return true;
    }

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is { } stat)
            dump.Line($"{path}.{Name}", stat.ToString());
    }

    internal override string? Code(in T source, ContentCode code) =>
        get(in source) is { } stat ? ContentCode.Stat(stat) : null;

    // Read as a modifier's stat is (decisions 276 and 304), its value only.
    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (value is not DataValue { IsNull: false, Quoted: false } text)
        {
            reader.Diagnostics.Error(value.Range, $"`{Name}` is a stat, by its trait and its name: `hunger.value`.");
            return;
        }
        // Decision 306: an optional field naming no stat is left unset; a required one stays an error.
        if (reader.StatPath(text, Required ? null : "This field") is not var (stat, part))
            return; // reported: an error, or new
        if (part != StatPart.Value)
        {
            reader.Diagnostics.Error(
                text.Range,
                $"`{Name}` reads a stat's value: write its trait and its name, as `hunger.value`, with no `.decay`, `.min` or `.max`."
            );
            return;
        }
        set(ref target, stat);
    }
}

/// <summary>Names, each with a whole number, in the data's order: a stat's zones' bounds, <c>{ starving: 0, hungry: 20 }</c> once read.</summary>
internal sealed class NameMapField<T>(
    string name,
    string member,
    UnitKind kind,
    bool required,
    Bounds bounds,
    Setter<T, NameMap> set,
    Getter<T, NameMap?> get
) : FieldShape<T>(name, member, required)
    where T : struct
{
    internal override bool IsSet(in T source) => get(in source) is not null;

    // Decision 293: keyed by names, merged name by name, in the order written further up (a name
    // map's order is the data's: a stat's zones rise), each name the nearer writes again taking its
    // value in place, its new names after.
    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (get(in source) is not { } above)
            return;
        if (!targetWrote || get(in target) is not { } near)
        {
            set(ref target, above);
            return;
        }
        var nearer = near.Items.ToArray();
        var further = above.Items.ToArray();
        set(
            ref target,
            new NameMap([
                .. further
                    .AsValueEnumerable()
                    .Select(item =>
                        nearer.AsValueEnumerable().Any(n => n.Name == item.Name)
                            ? nearer.AsValueEnumerable().First(n => n.Name == item.Name)
                            : item
                    ),
                .. nearer.AsValueEnumerable().Where(item => !further.AsValueEnumerable().Any(f => f.Name == item.Name)),
            ])
        );
    }

    internal override string Kind => Bounded($"names, each with {DesignUnits.Describe(kind)}", bounds);

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is not { } map)
            return;
        if (map.Count == 0)
            dump.Line($"{path}.{Name}", "{}");
        foreach (var (key, value) in map)
            dump.Line($"{path}.{Name}.{DataDump.Key(key)}", dump.Value(value, kind));
    }

    internal override string? Code(in T source, ContentCode code)
    {
        if (get(in source) is not { } map)
            return null;
        var items = map
            .Items.ToArray()
            .AsValueEnumerable()
            .Select(static pair => $"({ContentCode.Text(pair.Name)}, {ContentCode.Long(pair.Value)})");
        return $"{ContentCode.Builder}.NameMap([{items.JoinToString(", ")}])";
    }

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (value is not DataMap map)
        {
            reader.Diagnostics.Error(
                value.Range,
                $"`{Name}` is a map of names to numbers: `{{ starving: 0, hungry: 20 }}`."
            );
            return;
        }
        var items = new List<(string, long)>();
        foreach (var (name, node) in map.Pairs)
        {
            if (!DataKeys.IsSnakeCase(name.Text))
            {
                reader.Diagnostics.Error(name.Range, DataKeys.Refusal(name.Text));
                continue;
            }
            if (reader.Number(name.Text, node, kind, bounds) is { } number)
                items.Add((name.Text, number));
        }
        set(ref target, new NameMap([.. items]));
    }
}

/// <summary>An id of an entry of <typeparamref name="TTarget"/>'s section; with <c>chain</c>, the entry's <c>is</c>.</summary>
internal sealed class IdField<T, TTarget>(
    string name,
    string member,
    bool required,
    bool chain,
    Setter<T, Id<TTarget>> set,
    Getter<T, Id<TTarget>?> get
) : FieldShape<T>(name, member, required)
    where T : struct
    where TTarget : struct, ISectionData<TTarget>
{
    internal override bool IsSet(in T source) => get(in source) is not null;

    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (!targetWrote && get(in source) is { } value)
            set(ref target, value);
    }

    internal override string Kind =>
        chain ? $"the entry it is, in `{TTarget.Shape.Key}`" : $"an id in `{TTarget.Shape.Key}`";

    internal override Type Target => typeof(TTarget);

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is { } id)
            dump.Line($"{path}.{Name}", $"{TTarget.Shape.Key}.{DataDump.Key(dump.Data.Key(id))}");
    }

    internal override string? Code(in T source, ContentCode code) => get(in source) is { } id ? code.Id(id) : null;

    internal override (Type Section, int Index)? LinkOf(in T source) =>
        chain && get(in source) is { } id ? (typeof(TTarget), id.Index) : null;

    internal override bool IdsOwned(in T source, Func<Type, int, object, bool> owns) =>
        get(in source) is not { } id || owns(typeof(TTarget), id.Index, id);

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        // Decision 306: an optional field naming no entry is left unset; `is`, or a required one, stays an error.
        if (reader.Resolve<TTarget>(Name, value, chain || Required ? null : "This field") is not { } id)
            return;
        set(ref target, id);
        if (chain)
            reader.Link(typeof(TTarget), id.Index, value.Range);
    }
}

/// <summary>A map from ids of <typeparamref name="TTarget"/>'s section to whole numbers.</summary>
internal sealed class IdMapField<T, TTarget>(
    string name,
    string member,
    bool required,
    Bounds bounds,
    Setter<T, IdMap<TTarget, long>> set,
    Getter<T, IdMap<TTarget, long>?> get
) : FieldShape<T>(name, member, required)
    where T : struct
    where TTarget : struct, ISectionData<TTarget>
{
    internal override bool IsSet(in T source) => get(in source) is not null;

    // Decision 293: keyed by ids, merged id by id, the nearer's value winning, in the ids' order.
    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (get(in source) is not { } above)
            return;
        if (!targetWrote || get(in target) is not { } near)
        {
            set(ref target, above);
            return;
        }
        var nearItems = near.Items.ToArray();
        (Id<TTarget> Id, long Value)[] merged =
        [
            .. nearItems,
            .. above
                .Items.ToArray()
                .AsValueEnumerable()
                .Where(item => !nearItems.AsValueEnumerable().Any(n => n.Id.Index == item.Id.Index)),
        ];
        Array.Sort(merged, static (a, b) => a.Id.Index.CompareTo(b.Id.Index));
        set(ref target, new IdMap<TTarget, long>(merged));
    }

    internal override string Kind => Bounded($"ids in `{TTarget.Shape.Key}`, each with a whole number", bounds);

    internal override Type Target => typeof(TTarget);

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is not { } map)
            return;
        if (map.Count == 0)
            dump.Line($"{path}.{Name}", "{}");
        foreach (var (id, value) in map)
            dump.Line($"{path}.{Name}.{DataDump.Key(dump.Data.Key(id))}", DataDump.Number(value));
    }

    internal override string? Code(in T source, ContentCode code)
    {
        if (get(in source) is not { } map)
            return null;
        var items = new List<string>();
        foreach (var (id, value) in map)
            items.Add($"({code.Id(id)}, {ContentCode.Long(value)})");
        return $"{ContentCode.Builder}.IdMap<{ContentCode.TypeName(typeof(TTarget))}>([{string.Join(", ", items)}])";
    }

    internal override bool IdsOwned(in T source, Func<Type, int, object, bool> owns)
    {
        if (get(in source) is not { } map)
            return true;
        foreach (var (id, _) in map)
        {
            if (!owns(typeof(TTarget), id.Index, id))
                return false;
        }

        return true;
    }

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (value is not DataMap map)
        {
            reader.Diagnostics.Error(value.Range, $"`{Name}` is a map of ids to numbers: `{Name}: {{ goblin: 3 }}`.");
            return;
        }
        var items = new List<(Id<TTarget> Id, long Value)>();
        foreach (var (id, count) in map.Pairs)
        {
            var resolved = reader.Resolve<TTarget>(Name, id, "This key"); // decision 306: the key alone
            var number = reader.Number(id.Text, count, UnitKind.Integer, bounds);
            if (resolved is not { } entry || number is not { } n)
                continue;
            items.Add((entry, n));
            reader.Record(Member, entry.Index, id.Range);
        }
        items.Sort(static (a, b) => a.Id.Index.CompareTo(b.Id.Index)); // ids are unique: a map's keys are
        set(ref target, new IdMap<TTarget, long>([.. items]));
    }
}

/// <summary>An entry's <c>traits:</c>: the traits under it.</summary>
internal sealed class TraitsField<T>(bool required, Setter<T, TraitBlock> set, Getter<T, TraitBlock?> get)
    : FieldShape<T>("traits", "Traits", required)
    where T : struct
{
    internal override bool IsSet(in T source) => get(in source) is not null;

    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (!targetWrote && get(in source) is { } value)
            set(ref target, value);
    }

    internal override string Kind => "the entry's traits: `traits: { trait: { ... } }`";

    internal override bool HoldsTraits => true;

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (TraitsOf(in source) is { } traits)
            dump.Traits(traits, $"{path}.{Name}");
    }

    internal override string? Code(in T source, ContentCode code) =>
        TraitsOf(in source) is { } traits ? code.Traits(traits) : null;

    internal override TraitsData? TraitsOf(in T source) => get(in source)?.Data;

    internal override void SetTraits(ref T target, TraitsData traits) => set(ref target, new TraitBlock(traits));

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        var traits = new TraitsData();
        reader.ReadTraits(value, traits);
        set(ref target, new TraitBlock(traits));
    }
}
