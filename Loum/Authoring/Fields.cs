using System.ComponentModel;
using System.Globalization;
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
}

/// <summary>A field of <typeparamref name="T"/>, with how to read and fill it.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class FieldShape<T> : FieldShape where T : struct
{
    private protected FieldShape(string name, string member, bool required) : base(name, member, required) { }

    /// <summary>Reads <paramref name="value"/> into <paramref name="target"/>; reports what's wrong.</summary>
    /// <param name="key">The field's key as written, where a message about the whole field points.</param>
    /// <param name="value">Never a null value: a field written with nothing is a field not written.</param>
    internal abstract void Read(DataValue key, DataNode value, ref T target, DataReader reader);
}

/// <summary>The fields generated code builds, one factory per kind (decision 88).</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class Field
{
    /// <summary>A whole number in <paramref name="kind"/>, bounded in design units (decision 99).</summary>
    public static FieldShape<T> Number<T>(string name, string member, UnitKind kind, bool required, long min, long max, bool exclusive,
        Setter<T, long> set) where T : struct =>
        new NumberField<T>(name, member, kind, required, new Bounds(min, max, exclusive), set);

    /// <summary>A <see cref="Rate"/>: <c>amount</c> in <paramref name="kind"/>, bounded, every a whole number of ticks.</summary>
    public static FieldShape<T> Rate<T>(string name, string member, UnitKind kind, bool required, long min, long max, bool exclusive,
        Setter<T, Rate> set) where T : struct =>
        new RateField<T>(name, member, kind, required, new Bounds(min, max, exclusive), set);

    /// <summary>An id of an entry of <typeparamref name="TTarget"/>'s section (decision 92).</summary>
    public static FieldShape<T> Id<T, TTarget>(string name, string member, bool required, Setter<T, Id<TTarget>> set)
        where T : struct where TTarget : struct, ISectionData<TTarget> =>
        new IdField<T, TTarget>(name, member, required, chain: false, set);

    /// <summary>The chain: <c>is</c>, an entry of <typeparamref name="TTarget"/>'s section (decision 96).</summary>
    public static FieldShape<T> Is<T, TTarget>(bool required, Setter<T, Id<TTarget>> set)
        where T : struct where TTarget : struct, ISectionData<TTarget> =>
        new IdField<T, TTarget>("is", "Is", required, chain: true, set);

    /// <summary>A map from ids of <typeparamref name="TTarget"/>'s section to whole numbers, bounded (decision 99).</summary>
    public static FieldShape<T> IdMap<T, TTarget>(string name, string member, bool required, long min, long max, bool exclusive,
        Setter<T, IdMap<TTarget, long>> set) where T : struct where TTarget : struct, ISectionData<TTarget> =>
        new IdMapField<T, TTarget>(name, member, required, new Bounds(min, max, exclusive), set);

    /// <summary>The entry's <c>traits:</c>, the words under it (decision 96).</summary>
    public static FieldShape<T> Traits<T>(bool required, Setter<T, Traits> set) where T : struct =>
        new TraitsField<T>(required, set);
}

/// <summary>A field's bounds, in design units; <see cref="long.MinValue"/> and <see cref="long.MaxValue"/> mean none.</summary>
internal readonly record struct Bounds(long Min, long Max, bool Exclusive)
{
    /// <summary>True when <paramref name="value"/>, in design units, is within the bounds.</summary>
    public bool Holds(decimal value) =>
        Exclusive
            ? (Min == long.MinValue || value > Min) && (Max == long.MaxValue || value < Max)
            : value >= Min && value <= Max;

    /// <summary>"between 0 and 100", "more than 0", "at least 1".</summary>
    public string Describe()
    {
        bool low = Min != long.MinValue, high = Max != long.MaxValue;
        string Of(long value) => value.ToString(CultureInfo.InvariantCulture);
        if (low && high) return Exclusive ? $"strictly between {Of(Min)} and {Of(Max)}" : $"between {Of(Min)} and {Of(Max)}";
        if (low) return Exclusive ? $"more than {Of(Min)}" : $"at least {Of(Min)}";
        return Exclusive ? $"less than {Of(Max)}" : $"at most {Of(Max)}";
    }
}

/// <summary>A whole number of sim units, from a number in design units.</summary>
internal sealed class NumberField<T>(string name, string member, UnitKind kind, bool required, Bounds bounds, Setter<T, long> set)
    : FieldShape<T>(name, member, required) where T : struct
{
    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (reader.Number(Name, value, kind, bounds) is { } number) set(ref target, number);
    }
}

/// <summary>A <see cref="Rate"/>, from <c>{ amount, every }</c>.</summary>
internal sealed class RateField<T>(string name, string member, UnitKind kind, bool required, Bounds bounds, Setter<T, Rate> set)
    : FieldShape<T>(name, member, required) where T : struct
{
    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (value is not DataMap map)
        {
            reader.Diagnostics.Error(value.Range, $"`{Name}` is a rate: `{{ amount: 1, every: 10s }}`.");
            return;
        }
        reader.ReportUnknown(map, ["amount", "every"], reader.Subject);   // already ends with the field's name
        long? amount = null, every = null;
        if (map.Get("amount") is { } amountNode) amount = reader.Number("amount", amountNode, kind, bounds);
        else reader.Diagnostics.Error(key.Range, $"`{Name}` needs `amount`.");
        if (map.Get("every") is { } everyNode) every = reader.Duration("every", everyNode);
        else reader.Diagnostics.Error(key.Range, $"`{Name}` needs `every`.");
        if (amount is { } a && every is { } e) set(ref target, new Rate(a, e));
    }
}

/// <summary>An id of an entry of <typeparamref name="TTarget"/>'s section; with <c>chain</c>, the entry's <c>is</c>.</summary>
internal sealed class IdField<T, TTarget>(string name, string member, bool required, bool chain, Setter<T, Id<TTarget>> set)
    : FieldShape<T>(name, member, required) where T : struct where TTarget : struct, ISectionData<TTarget>
{
    internal override Type Target => typeof(TTarget);

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (reader.Resolve<TTarget>(Name, value) is not { } id) return;
        set(ref target, id);
        if (chain) reader.Link(typeof(TTarget), id.Index, value.Range);
    }
}

/// <summary>A map from ids of <typeparamref name="TTarget"/>'s section to whole numbers.</summary>
internal sealed class IdMapField<T, TTarget>(string name, string member, bool required, Bounds bounds, Setter<T, IdMap<TTarget, long>> set)
    : FieldShape<T>(name, member, required) where T : struct where TTarget : struct, ISectionData<TTarget>
{
    internal override Type Target => typeof(TTarget);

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
            var resolved = reader.Resolve<TTarget>(Name, id);
            var number = reader.Number(id.Text, count, UnitKind.Integer, bounds);
            if (resolved is not { } entry || number is not { } n) continue;
            items.Add((entry, n));
            reader.Record(Member, entry.Index, id.Range);
        }
        items.Sort(static (a, b) => a.Id.Index.CompareTo(b.Id.Index));   // ids are unique: a map's keys are
        set(ref target, new IdMap<TTarget, long>([.. items]));
    }
}

/// <summary>An entry's <c>traits:</c>: the words under it.</summary>
internal sealed class TraitsField<T>(bool required, Setter<T, Traits> set) : FieldShape<T>("traits", "Traits", required) where T : struct
{
    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        var traits = new TraitsData();
        reader.ReadTraits(value, traits);
        set(ref target, new Traits(traits));
    }
}
