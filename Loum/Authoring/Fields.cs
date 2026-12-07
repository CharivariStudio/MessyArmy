using System.ComponentModel;
using System.Globalization;
using Loum.Ecs;
using Loum.Values;
using Masks = Loum.Values.TileMasks;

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

    /// <summary>The field's key in the data, <c>ticks_per_second</c>; a choice's member in snake_case, <c>amount</c>, never written.</summary>
    public string Name { get; }

    /// <summary>The keys the data writes it with: its name, or each of a choice's (decision 324), <c>flat</c> and <c>percent</c>.</summary>
    internal virtual IReadOnlyList<string> Names => [Name];

    /// <summary>What a value missing it is told to write: <c>`stat`</c>, or a choice's <c>`flat` or `percent`</c>.</summary>
    internal string Wanted =>
        Names.Count == 1
            ? $"`{Names[0]}`"
            : $"{string.Join(", ", Names.AsValueEnumerable().Take(Names.Count - 1).Select(static n => $"`{n}`").ToArray())} or `{Names[^1]}`";

    /// <summary>The C# member it fills, <c>TicksPerSecond</c>: what <see cref="DataCheck"/> is given.</summary>
    public string Member { get; }

    /// <summary>True unless its type is nullable (decision 90).</summary>
    public bool Required { get; }

    /// <summary>The entry type an id, id list, id map or quota field points to; null for other fields.</summary>
    internal virtual Type? Target => null;

    /// <summary>What the field holds, in the designer's words, for the language server's hover (decision 81).</summary>
    internal abstract string Kind { get; }

    /// <summary>The keys written inside the field's value, for completion: <c>amount</c> and <c>every</c> for a rate; none for other fields.</summary>
    internal virtual IReadOnlyList<string> SubKeys => [];

    /// <summary>What completion and hover say of <paramref name="key"/>, one of <see cref="SubKeys"/>: by default, the field's kind.</summary>
    internal virtual string SubKeyDetail(string key) => $"part of `{Name}`: {Kind}";

    /// <summary>True for a quota (decision 502): <see cref="Target"/>'s section then reserves <c>any</c>, the quota's own key.</summary>
    internal virtual bool IsQuota => false;

    /// <summary>A block's own struct and fields (decision 501), for completion and hover inside it; null for other fields.</summary>
    internal virtual (Type Type, IReadOnlyList<FieldShape> Fields)? Inner => null;

    /// <summary>True for a stat (<c>hunger</c>), whose values completion offers from the data.</summary>
    internal virtual bool IsStat => false;

    /// <summary>True for a stat with its part (decision 322), <c>hunger.value.decay</c>: completion offers the parts too.</summary>
    internal virtual bool TakesParts => false;

    /// <summary>True for an entry's <c>traits:</c>, a block of traits.</summary>
    internal virtual bool HoldsTraits => false;

    /// <summary>True for an entry's <c>shared:</c>, its type's own block (decisions 271 and 327).</summary>
    internal virtual bool HoldsShared => false;

    /// <summary>The words the field takes as its value, an enum's: empty for any other field.</summary>
    internal virtual IReadOnlyList<string> Values => [];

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

    /// <summary>
    /// True when unbinding <paramref name="source"/> would leave a required field unset: this one, or one inside a
    /// block at any depth (decision 501). What leaves a line or an effect out whole (decision 306).
    /// </summary>
    internal virtual bool UnbindsRequired(in T source)
    {
        var copy = source;
        return Required && Unbind(ref copy);
    }

    /// <summary>
    /// For a value the bake's builder is given whole: marks every field set inside the field's value as written, a
    /// block's (decision 501); nothing for another kind, whose value carries no such mark.
    /// </summary>
    internal virtual void WriteWhole(ref T target) { }

    /// <summary>
    /// The paths of the fields written inside the field's value, from it (<c>families</c>, <c>tier.level</c>): a block's
    /// (decision 501), so two includes collide on a field inside it, never on the block (decision 298); null for another
    /// kind, or when it isn't set.
    /// </summary>
    internal virtual List<string>? WrittenInside(in T source) => null;

    /// <summary>The field as people read it in a line or an effect (decision 325): <c>flat: 5</c>, a line each of its dump.</summary>
    internal virtual List<string> Texts(in T source, GameData data)
    {
        var dump = new DataDump(data, design: true);
        Dump(in source, "", dump);
        List<string> texts = [];
        foreach (var text in dump.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries))
            texts.Add(text[1..]); // `.flat: 5` → `flat: 5`
        return texts;
    }

    /// <summary>The fields <paramref name="written"/> says of <paramref name="value"/>, as people read them (decision 325).</summary>
    internal static List<string> TextsOf(in T value, ulong written, IReadOnlyList<FieldShape<T>> fields, GameData data)
    {
        List<string> texts = [];
        for (var f = 0; f < fields.Count; f++)
        {
            if ((written & (1UL << f)) != 0)
                texts.AddRange(fields[f].Texts(in value, data));
        }
        return texts;
    }

    /// <summary>
    /// Once an entry's traits are merged, reports through <paramref name="missing"/> each required field missing inside
    /// the field's value, under <paramref name="path"/>: a block's (decision 501); nothing for another kind.
    /// </summary>
    internal virtual void CheckWhole(
        in T source,
        string path,
        SourceRange at,
        Action<SourceRange, string, string> missing
    ) { }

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

    /// <summary>
    /// For the bake's builder: why the value given in sim units is past the field's bounds, or null
    /// when it isn't or the field doesn't say (decision 151). A choice's amount, for now.
    /// </summary>
    internal virtual string? Refusal(in T source) => null;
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

    /// <summary>
    /// An <see cref="Values.Amount"/> in <paramref name="kind"/>: a number, or <c>{ min, max }</c> drawn
    /// each time (decision 340), each bounded.
    /// </summary>
    public static FieldShape<T> Amount<T>(
        string name,
        string member,
        UnitKind kind,
        bool required,
        long min,
        long max,
        bool exclusive,
        Setter<T, Amount> set,
        Getter<T, Amount?> get
    )
        where T : struct => new AmountField<T>(name, member, kind, required, new Bounds(min, max, exclusive), set, get);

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

    /// <summary>
    /// A count of units per id of <typeparamref name="TTarget"/>'s section, and <c>any</c>, units of any entry on top
    /// (decision 502): <c>{ mage: 2, any: 3 }</c>, or a number for <c>{ any: 3 }</c>, each count bounded (decision 99).
    /// </summary>
    public static FieldShape<T> IdQuota<T, TTarget>(
        string name,
        string member,
        bool required,
        long min,
        long max,
        bool exclusive,
        Setter<T, IdQuota<TTarget>> set,
        Getter<T, IdQuota<TTarget>?> get
    )
        where T : struct
        where TTarget : struct, ISectionData<TTarget> =>
        new IdQuotaField<T, TTarget>(name, member, required, new Bounds(min, max, exclusive), set, get);

    /// <summary>A list of ids of <typeparamref name="TTarget"/>'s section, at least one, each once (decision 249): <c>traits: [riot]</c>.</summary>
    public static FieldShape<T> IdList<T, TTarget>(
        string name,
        string member,
        bool required,
        Setter<T, IdList<TTarget>> set,
        Getter<T, IdList<TTarget>?> get
    )
        where T : struct
        where TTarget : struct, ISectionData<TTarget> => new IdListField<T, TTarget>(name, member, required, set, get);

    /// <summary>A stat and its part, <c>hunger.value.decay</c> (decision 322): resolved once every key is known.</summary>
    public static FieldShape<T> StatPath<T>(
        string name,
        string member,
        bool required,
        Setter<T, StatPath> set,
        Getter<T, StatPath?> get
    )
        where T : struct => new StatPathField<T>(name, member, required, set, get);

    /// <summary>
    /// One key among several (decisions 323 and 324): <paramref name="keys"/>, each with its kind
    /// and its unit, the one written read into a <see cref="Choice{TKind, TValue}"/>.
    /// </summary>
    public static FieldShape<T> Choice<T, TKind>(
        string name,
        string member,
        bool required,
        ChoiceKey<TKind>[] keys,
        Setter<T, Choice<TKind, long>> set,
        Getter<T, Choice<TKind, long>?> get
    )
        where T : struct
        where TKind : struct, Enum => new ChoiceField<T, TKind>(name, member, required, keys, set, get);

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

    /// <summary>
    /// A name the designer picks, one word in snake_case, <c>moves: walk</c> (decision 425): what it names is the
    /// game's to check, against whatever else names it.
    /// </summary>
    public static FieldShape<T> Name<T>(
        string name,
        string member,
        bool required,
        Setter<T, string> set,
        Getter<T, string?> get
    )
        where T : struct => new NameField<T>(name, member, required, set, get);

    /// <summary>A tile from another, written <c>[x, y]</c> in whole tiles: a footprint's <c>from</c> (decision 437).</summary>
    public static FieldShape<T> TileOffset<T>(
        string name,
        string member,
        bool required,
        Setter<T, TileOffset> set,
        Getter<T, TileOffset?> get
    )
        where T : struct => new TileOffsetField<T>(name, member, required, set, get);

    /// <summary>
    /// Rows of sub-tiles, each <c>x</c> blocked or <c>.</c> free: a footprint's <c>rows</c> (decisions 437 and 444), read
    /// against a tile's sub-tiles by the game's own check, the reader not knowing how many a tile has.
    /// </summary>
    public static FieldShape<T> TileRows<T>(
        string name,
        string member,
        bool required,
        Setter<T, TileRows> set,
        Getter<T, TileRows?> get
    )
        where T : struct => new TextRowsField<T, TileRows>(name, member, required, set, get);

    /// <summary>
    /// A footprint drawn as whole tiles, each <c>#</c> covered or <c>.</c> free: a building's <c>footprint</c> trait's
    /// <c>tiles</c> (decisions 500 and 503), at least one tile covered and at most <see cref="TileGrid.MaxSide"/> a
    /// side.
    /// </summary>
    public static FieldShape<T> TileGrid<T>(
        string name,
        string member,
        bool required,
        Setter<T, TileGrid> set,
        Getter<T, TileGrid?> get
    )
        where T : struct => new TextRowsField<T, TileGrid>(name, member, required, set, get);

    /// <summary>
    /// An element's shapes, each a list of rings, each a list of <c>[x, y]</c> whole milli-tiles from its origin: a
    /// footprint's <c>shapes</c> (decision 444).
    /// </summary>
    public static FieldShape<T> Shapes<T>(
        string name,
        string member,
        bool required,
        Setter<T, Shapes> set,
        Getter<T, Shapes?> get
    )
        where T : struct => new ShapesField<T>(name, member, required, set, get);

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
        where T : struct => new TraitsField<T>(required, shared: false, set, get);

    /// <summary>The entry's <c>shared:</c>, its type's own block, one for the type (decisions 271 and 327).</summary>
    public static FieldShape<T> Shared<T>(bool required, Setter<T, TraitBlock> set, Getter<T, TraitBlock?> get)
        where T : struct => new TraitsField<T>(required, shared: true, set, get);

    /// <summary>A block of its own fields (decision 501): <c>requires: { families: ..., resources: ... }</c>.</summary>
    public static FieldShape<T> Block<T, TBlock>(
        string name,
        string member,
        bool required,
        Setter<T, TBlock?> set,
        Getter<T, TBlock?> get
    )
        where T : struct
        where TBlock : struct, IBlockData<TBlock> => new BlockField<T, TBlock>(name, member, required, set, get);

    /// <summary>One of <typeparamref name="TEnum"/>'s members, written by its name in snake_case: <c>by: units</c>.</summary>
    public static FieldShape<T> Enum<T, TEnum>(
        string name,
        string member,
        bool required,
        (string Key, TEnum Value)[] values,
        Setter<T, TEnum> set,
        Getter<T, TEnum?> get
    )
        where T : struct
        where TEnum : struct, System.Enum => new EnumField<T, TEnum>(name, member, required, values, set, get);
}

/// <summary>A field's bounds, in design units; <see cref="long.MinValue"/> and <see cref="long.MaxValue"/> mean none.</summary>
internal readonly record struct Bounds(long Min, long Max, bool Exclusive)
{
    /// <summary>True when <paramref name="value"/>, in design units, is within the bounds.</summary>
    public bool Holds(decimal value) =>
        Exclusive
            ? (Min == long.MinValue || value > Min) && (Max == long.MaxValue || value < Max)
            : (Min == long.MinValue || value >= Min) && (Max == long.MaxValue || value <= Max);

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

/// <summary>A name, one unquoted word in snake_case: a kind of movement, <c>moves: walk</c> (decision 425).</summary>
internal sealed class NameField<T>(
    string name,
    string member,
    bool required,
    Setter<T, string> set,
    Getter<T, string?> get
) : FieldShape<T>(name, member, required)
    where T : struct
{
    internal override bool IsSet(in T source) => get(in source) is not null;

    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (!targetWrote && get(in source) is { } value)
            set(ref target, value);
    }

    internal override string Kind => "a name, one word in snake_case";

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (value is DataValue { IsNull: false, Quoted: false } text && DataKeys.IsSnakeCase(text.Text))
        {
            set(ref target, text.Text);
            return;
        }
        reader.Diagnostics.Error(value.Range, $"`{Name}` is a name, one word in snake_case.");
    }

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is { } value)
            dump.Line($"{path}.{Name}", value);
    }

    internal override string? Code(in T source, ContentCode code) =>
        get(in source) is { } value ? ContentCode.Text(value) : null;

    // Decision 151: what the builder is given is a name the reader would take.
    internal override string? Refusal(in T source) =>
        get(in source) is { } value && !DataKeys.IsSnakeCase(value)
            ? $"`{Name}` holds `{value}`, which isn't a name: one word in snake_case."
            : null;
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

/// <summary>An amount: a number, or a range <c>{ min, max }</c> drawn each time it applies (decision 340).</summary>
internal sealed class AmountField<T>(
    string name,
    string member,
    UnitKind kind,
    bool required,
    Bounds bounds,
    Setter<T, Amount> set,
    Getter<T, Amount?> get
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
        Bounded($"{DesignUnits.Describe(kind)}, or `{{ min, max }}` drawn each time", bounds);

    internal override IReadOnlyList<string> SubKeys => ["min", "max"];

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is not { } amount)
            return;
        if (amount.Ranged)
        {
            dump.Line($"{path}.{Name}.min", dump.Value(amount.Min, kind));
            dump.Line($"{path}.{Name}.max", dump.Value(amount.Max, kind));
        }
        else
        {
            dump.Line($"{path}.{Name}", dump.Value(amount.Min, kind));
        }
    }

    internal override string? Code(in T source, ContentCode code) =>
        get(in source) is { } amount
            ? $"new global::Loum.Values.Amount({ContentCode.Long(amount.Min)}, {ContentCode.Long(amount.Max)})"
            : null;

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (value is not DataMap map)
        {
            if (reader.Number(Name, value, kind, bounds) is { } number)
                set(ref target, global::Loum.Values.Amount.Of(number));
            return;
        }
        reader.ReportUnknown(map, ["min", "max"], reader.Subject);
        long? min = null,
            max = null;
        if (map.Get("min") is { } minNode)
            min = reader.Number("min", minNode, kind, bounds);
        else
            reader.Diagnostics.Error(key.Range, $"`{Name}` as a range needs `min`: `{{ min: 3, max: 6 }}`.");
        if (map.Get("max") is { } maxNode)
            max = reader.Number("max", maxNode, kind, bounds);
        else
            reader.Diagnostics.Error(key.Range, $"`{Name}` as a range needs `max`: `{{ min: 3, max: 6 }}`.");
        if (min is not { } low || max is not { } high)
            return;
        if (high < low)
        {
            reader.Diagnostics.Error(
                value.Range,
                $"`{Name}` runs from `min` to `max`: its `max`, {DesignUnits.Format(high, kind, reader.TicksPerSecond ?? 1)}, is below its `min`, {DesignUnits.Format(low, kind, reader.TicksPerSecond ?? 1)}."
            );
            return;
        }
        set(ref target, new Amount(low, high));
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

    internal override bool IdsOwned(in T source, Func<Type, int, object, bool> owns) =>
        get(in source) is not { } stat || owns(typeof(StatData), stat.Index, stat);

    // Read as a modifier's stat is (decisions 276 and 304), its value only.
    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (value is not DataValue { IsNull: false, Quoted: false } text)
        {
            reader.Diagnostics.Error(value.Range, $"`{Name}` is a stat, by its trait and its name: `hunger.value`.");
            return;
        }
        // Decision 306: an optional field naming no stat is left unset; a required one stays an
        // error, but in a line, which goes whole (decision 318).
        if (reader.StatPath(text, Required ? reader.LineLeftOut : "This field") is not var (stat, part))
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

/// <summary>A list of ids of <typeparamref name="TTarget"/>'s section.</summary>
internal sealed class IdListField<T, TTarget>(
    string name,
    string member,
    bool required,
    Setter<T, IdList<TTarget>> set,
    Getter<T, IdList<TTarget>?> get
) : FieldShape<T>(name, member, required)
    where T : struct
    where TTarget : struct, ISectionData<TTarget>
{
    internal override bool IsSet(in T source) => get(in source) is not null;

    // A list is one value: the nearer's whole (its effects never merge, decision 341).
    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (!targetWrote && get(in source) is { } value)
            set(ref target, value);
    }

    internal override string Kind => $"a list of ids in `{TTarget.Shape.Key}`";

    internal override Type Target => typeof(TTarget);

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is not { } list)
            return;
        var keys = new List<string>();
        foreach (var id in list)
            keys.Add(DataDump.Key(dump.Data.Key(id)));
        dump.Line($"{path}.{Name}", $"[{string.Join(", ", keys)}]");
    }

    internal override string? Code(in T source, ContentCode code)
    {
        if (get(in source) is not { } list)
            return null;
        var ids = new List<string>();
        foreach (var id in list)
            ids.Add(code.Id(id));
        return $"{ContentCode.Builder}.IdList<{ContentCode.TypeName(typeof(TTarget))}>([{string.Join(", ", ids)}])";
    }

    internal override bool IdsOwned(in T source, Func<Type, int, object, bool> owns)
    {
        if (get(in source) is not { } list)
            return true;
        foreach (var id in list)
        {
            if (!owns(typeof(TTarget), id.Index, id))
                return false;
        }
        return true;
    }

    // Decision 249: always a list, `[riot]` for one. A name leading nowhere leaves the line out
    // (decision 306), said; one named twice is an error.
    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (value is not DataList { Items.Count: > 0 } list)
        {
            reader.Diagnostics.Error(
                value.Range,
                $"`{Name}` is a list of ids in `{TTarget.Shape.Key}`, at least one: `{Name}: [a, b]`."
            );
            return;
        }
        var ids = new List<Id<TTarget>>();
        var whole = true;
        foreach (var item in list.Items)
        {
            if (reader.Resolve<TTarget>(Name, item, Required ? reader.LineLeftOut : "This field") is not { } id)
            {
                whole = false;
                continue;
            }
            if (ids.Contains(id))
            {
                reader.Diagnostics.Error(item.Range, $"`{((DataValue)item).Text}` is named twice in `{Name}`.");
                whole = false;
                continue;
            }
            ids.Add(id);
        }
        if (!whole)
            return;
        ids.Sort(static (a, b) => a.Index.CompareTo(b.Index));
        set(ref target, new IdList<TTarget>([.. ids]));
    }
}

/// <summary>
/// The pairs an id map and a quota hold (decision 502), an id of a section and a whole number each, in the order of the
/// ids: read, merged, dumped, baked and owned alike.
/// </summary>
internal static class IdPairs
{
    /// <summary>
    /// Decision 293: <paramref name="near"/>'s pairs, the nearer's value winning, and those of <paramref name="above"/>
    /// naming an id it doesn't, in the ids' order.
    /// </summary>
    public static (Id<TTarget> Id, long Value)[] Merged<TTarget>(
        ReadOnlySpan<(Id<TTarget> Id, long Value)> near,
        ReadOnlySpan<(Id<TTarget> Id, long Value)> above
    )
        where TTarget : struct, ISectionData<TTarget>
    {
        var nearItems = near.ToArray();
        (Id<TTarget> Id, long Value)[] merged =
        [
            .. nearItems,
            .. above
                .ToArray()
                .AsValueEnumerable()
                .Where(item => !nearItems.AsValueEnumerable().Any(n => n.Id.Index == item.Id.Index)),
        ];
        Array.Sort(merged, static (a, b) => a.Id.Index.CompareTo(b.Id.Index));
        return merged;
    }

    /// <summary>
    /// The pair <paramref name="key"/>: <paramref name="count"/> of <paramref name="field"/>, added to
    /// <paramref name="into"/>; a key naming no entry left out alone with a warning (decisions 281 and 306), a count
    /// out of <paramref name="bounds"/> an error.
    /// </summary>
    public static void Read<TTarget>(
        FieldShape field,
        DataValue key,
        DataNode count,
        Bounds bounds,
        List<(Id<TTarget> Id, long Value)> into,
        DataReader reader
    )
        where TTarget : struct, ISectionData<TTarget>
    {
        var resolved = reader.Resolve<TTarget>(field.Name, key, "This key");
        var number = reader.Number(key.Text, count, UnitKind.Integer, bounds);
        if (resolved is not { } entry || number is not { } n)
            return;
        into.Add((entry, n));
        reader.Record(field.Member, entry.Index, key.Range);
    }

    /// <summary>The pairs as lines of the dump, each under <paramref name="path"/> at its entry's key.</summary>
    public static void Dump<TTarget>(ReadOnlySpan<(Id<TTarget> Id, long Value)> items, string path, DataDump dump)
        where TTarget : struct, ISectionData<TTarget>
    {
        foreach (var (id, value) in items)
            dump.Line($"{path}.{DataDump.Key(dump.Data.Key(id))}", DataDump.Number(value));
    }

    /// <summary>The pairs as the bake's array literal, <c>[(families[1], 2L)]</c> (decision 114).</summary>
    public static string Code<TTarget>(ReadOnlySpan<(Id<TTarget> Id, long Value)> items, ContentCode code)
        where TTarget : struct, ISectionData<TTarget>
    {
        var pairs = new List<string>();
        foreach (var (id, value) in items)
            pairs.Add($"({code.Id(id)}, {ContentCode.Long(value)})");
        return $"[{string.Join(", ", pairs)}]";
    }

    /// <summary>For the bake's builder: true when <paramref name="owns"/> accepts every id.</summary>
    public static bool Owned<TTarget>(
        ReadOnlySpan<(Id<TTarget> Id, long Value)> items,
        Func<Type, int, object, bool> owns
    )
        where TTarget : struct, ISectionData<TTarget>
    {
        foreach (var (id, _) in items)
        {
            if (!owns(typeof(TTarget), id.Index, id))
                return false;
        }
        return true;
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
        set(ref target, new IdMap<TTarget, long>(IdPairs.Merged(near.Items, above.Items)));
    }

    internal override string Kind => Bounded($"ids in `{TTarget.Shape.Key}`, each with a whole number", bounds);

    internal override Type Target => typeof(TTarget);

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is not { } map)
            return;
        if (map.Count == 0)
            dump.Line($"{path}.{Name}", "{}");
        IdPairs.Dump(map.Items, $"{path}.{Name}", dump);
    }

    internal override string? Code(in T source, ContentCode code) =>
        get(in source) is { } map
            ? $"{ContentCode.Builder}.IdMap<{ContentCode.TypeName(typeof(TTarget))}>({IdPairs.Code(map.Items, code)})"
            : null;

    internal override bool IdsOwned(in T source, Func<Type, int, object, bool> owns) =>
        get(in source) is not { } map || IdPairs.Owned(map.Items, owns);

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (value is not DataMap map)
        {
            reader.Diagnostics.Error(value.Range, $"`{Name}` is a map of ids to numbers: `{Name}: {{ goblin: 3 }}`.");
            return;
        }
        var items = new List<(Id<TTarget> Id, long Value)>();
        foreach (var (id, count) in map.Pairs)
            IdPairs.Read(this, id, count, bounds, items, reader);
        items.Sort(static (a, b) => a.Id.Index.CompareTo(b.Id.Index)); // ids are unique: a map's keys are
        set(ref target, new IdMap<TTarget, long>([.. items]));
    }
}

/// <summary>
/// A count of units per id of <typeparamref name="TTarget"/>'s section, and <c>any</c> (decision 502): read, merged and
/// written as an id map is, <c>any</c> one more key; a number alone is <c>{ any: n }</c>.
/// </summary>
internal sealed class IdQuotaField<T, TTarget>(
    string name,
    string member,
    bool required,
    Bounds bounds,
    Setter<T, IdQuota<TTarget>> set,
    Getter<T, IdQuota<TTarget>?> get
) : FieldShape<T>(name, member, required)
    where T : struct
    where TTarget : struct, ISectionData<TTarget>
{
    internal override bool IsSet(in T source) => get(in source) is not null;

    // Decision 293: merged id by id as an id map, `any` one more key: the nearer's when it writes one.
    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (get(in source) is not { } above)
            return;
        if (!targetWrote || get(in target) is not { } near)
        {
            set(ref target, above);
            return;
        }
        set(
            ref target,
            new IdQuota<TTarget>(
                IdPairs.Merged(near.Items, above.Items),
                near.AnyWritten ?? above.AnyWritten,
                near.Section ?? above.Section
            )
        );
    }

    internal override string Kind =>
        Bounded(
            $"ids in `{TTarget.Shape.Key}`, each with a count of units, and `{DataReader.Any}`, units of any of them on top; a number alone is `{DataReader.Any}`'s",
            bounds
        );

    internal override Type Target => typeof(TTarget);

    internal override bool IsQuota => true;

    internal override IReadOnlyList<string> SubKeys => [DataReader.Any];

    internal override string SubKeyDetail(string key) =>
        Bounded(
            $"units of any entry of `{TTarget.Shape.Key}`, on top of the named ones' counts (decision 502)",
            bounds
        );

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is not { } quota)
            return;
        if (quota.Count == 0 && quota.AnyWritten is null)
            dump.Line($"{path}.{Name}", "{}");
        IdPairs.Dump(quota.Items, $"{path}.{Name}", dump);
        if (quota.AnyWritten is { } any)
            dump.Line($"{path}.{Name}.{DataReader.Any}", DataDump.Number(any));
    }

    // `any` beside the pairs, `null` when not written, so the builder's quota merges as the load's (decision 293).
    internal override string? Code(in T source, ContentCode code) =>
        get(in source) is { } quota
            ? $"{ContentCode.Builder}.IdQuota<{ContentCode.TypeName(typeof(TTarget))}>({IdPairs.Code(quota.Items, code)}, {(quota.AnyWritten is { } any ? ContentCode.Long(any) : "null")})"
            : null;

    internal override bool IdsOwned(in T source, Func<Type, int, object, bool> owns) =>
        get(in source) is not { } quota || IdPairs.Owned(quota.Items, owns);

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        // A list, or a word meant as one entry (`families: mage`, quoted or not): the short form is a number.
        if (value is DataList || value is DataValue word && !DataReader.TryNumber(word.Text, out _))
        {
            reader.Diagnostics.Error(
                value.Range,
                $"`{Name}` is a map of ids in `{TTarget.Shape.Key}` to counts, `{DataReader.Any}` among them, or a number alone for `{{ {DataReader.Any}: n }}`."
            );
            return;
        }
        if (value is not DataMap map)
        {
            // The short form (decision 502): `families: 3` is `{ any: 3 }`.
            if (reader.Number(Name, value, UnitKind.Integer, bounds) is { } count)
                set(ref target, new IdQuota<TTarget>([], count, reader.Table(typeof(TTarget))));
            return;
        }
        var items = new List<(Id<TTarget> Id, long Value)>();
        long? any = null;
        foreach (var (id, count) in map.Pairs)
        {
            // The quota's own key, never an entry's: `check` refuses an entry keyed so in its section.
            if (id.Text == DataReader.Any)
                any = reader.Number(id.Text, count, UnitKind.Integer, bounds);
            else
                IdPairs.Read(this, id, count, bounds, items, reader);
        }
        items.Sort(static (a, b) => a.Id.Index.CompareTo(b.Id.Index)); // ids are unique: a map's keys are
        set(ref target, new IdQuota<TTarget>([.. items], any, reader.Table(typeof(TTarget))));
    }
}

/// <summary>An entry's <c>traits:</c>: the traits under it.</summary>
internal sealed class TraitsField<T>(bool required, bool shared, Setter<T, TraitBlock> set, Getter<T, TraitBlock?> get)
    : FieldShape<T>(shared ? "shared" : "traits", shared ? "Shared" : "Traits", required)
    where T : struct
{
    internal override bool IsSet(in T source) => get(in source) is not null;

    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (!targetWrote && get(in source) is { } value)
            set(ref target, value);
    }

    internal override string Kind =>
        shared
            ? "the type's own block, one for the type: `shared: { average: [ happiness.value ] }`"
            : "the entry's traits: `traits: { trait: { ... } }`";

    internal override bool HoldsTraits => !shared;

    internal override bool HoldsShared => shared;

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
        if (shared)
            reader.ReadShared(value, traits);
        else
            reader.ReadTraits(value, traits);
        set(ref target, new TraitBlock(traits));
    }
}

/// <summary>
/// A block of its own fields (decision 501), <c>requires: { families: ..., resources: ... }</c>: read with its block's
/// field list, the fields it writes kept in it, a bit each, so two levels writing parts of it merge field by field
/// (decision 292), a map inside it key by key (decision 293).
/// </summary>
internal sealed class BlockField<T, TBlock>(
    string name,
    string member,
    bool required,
    Setter<T, TBlock?> set,
    Getter<T, TBlock?> get
) : FieldShape<T>(name, member, required)
    where T : struct
    where TBlock : struct, IBlockData<TBlock>
{
    private static BlockShape<TBlock> Shape => TBlock.Shape;

    internal override bool IsSet(in T source) => get(in source) is not null;

    internal override string Kind =>
        $"a block: `{Name}: {{ {Shape.Fields.AsValueEnumerable().SelectMany(static f => f.Names).Select(static n => $"{n}: ...").JoinToString(", ")} }}`";

    internal override (Type Type, IReadOnlyList<FieldShape> Fields)? Inner => (typeof(TBlock), Shape.Fields);

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        var block = reader.ReadBlockData(key, value, Shape.Fields, out var written);
        // Decision 306: an optional block whose keys all have no code yet writes nothing, so its chain's value applies.
        // A required one is always set (its getter never gives null): it's a block writing no field, which takes every
        // field from further up in a trait, its required ones refused once merged (CheckWhole) or, whole as written, here.
        if (written == 0)
            return;
        Shape.SetWritten(ref block, written);
        set(ref target, block);
    }

    // As a trait's own merge (decision 292): the nearer keeps each field it writes and takes the others further up.
    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (get(in source) is not { } above)
            return;
        if (!targetWrote || get(in target) is not { } near)
        {
            set(ref target, above);
            return;
        }
        var nearWritten = Shape.Written(in near);
        var aboveWritten = Shape.Written(in above);
        for (var f = 0; f < Shape.Fields.Count; f++)
        {
            var bit = 1UL << f;
            if ((aboveWritten & bit) == 0)
                continue;
            Shape.Fields[f].Merge(ref near, in above, (nearWritten & bit) != 0);
            nearWritten |= bit;
        }
        Shape.SetWritten(ref near, nearWritten);
        set(ref target, near);
    }

    internal override void CheckWhole(
        in T source,
        string path,
        SourceRange at,
        Action<SourceRange, string, string> missing
    )
    {
        if (get(in source) is not { } block)
            return;
        var inside = $"{path}.{Name}";
        var written = Shape.Written(in block);
        for (var f = 0; f < Shape.Fields.Count; f++)
        {
            if (Shape.Fields[f].Required && (written & (1UL << f)) == 0)
                missing(at, inside, Shape.Fields[f].Wanted);
            else if ((written & (1UL << f)) != 0)
                Shape.Fields[f].CheckWhole(in block, inside, at, missing);
        }
    }

    // A stat a field inside names that didn't resolve leaves that field unset and unwritten (decision 306), its chain's
    // value applying, a required one missing said once merged (CheckWhole). An optional block this leaves writing nothing
    // is unset, as if never written; a required one stays, written and empty, as Read leaves it.
    internal override bool Unbind(ref T target)
    {
        if (get(in target) is not { } block)
            return false;
        var before = Shape.Written(in block);
        var written = before;
        for (var f = 0; f < Shape.Fields.Count; f++)
        {
            if (Shape.Fields[f].Unbind(ref block))
                written &= ~(1UL << f);
        }
        if (!Required && before != 0 && written == 0)
        {
            set(ref target, null);
            return true;
        }
        Shape.SetWritten(ref block, written);
        set(ref target, block);
        return false;
    }

    // A line or an effect is whole as written (decision 318): a required field inside its block left unset leaves it out.
    internal override bool UnbindsRequired(in T source)
    {
        if (get(in source) is not { } block)
            return false;
        foreach (var field in Shape.Fields)
        {
            if (field.UnbindsRequired(in block))
                return true;
        }
        return false;
    }

    // A block the bake gives comes with its bits (BlockShape.With), kept; one built by hand comes with none.
    internal override void WriteWhole(ref T target)
    {
        if (get(in target) is not { } block || Shape.Written(in block) != 0)
            return;
        ulong written = 0;
        for (var f = 0; f < Shape.Fields.Count; f++)
        {
            Shape.Fields[f].WriteWhole(ref block);
            if (Shape.Fields[f].IsSet(in block))
                written |= 1UL << f;
        }
        Shape.SetWritten(ref block, written);
        set(ref target, block);
    }

    internal override List<string>? WrittenInside(in T source)
    {
        if (get(in source) is not { } block)
            return null;
        var written = Shape.Written(in block);
        List<string> paths = [];
        for (var f = 0; f < Shape.Fields.Count; f++)
        {
            if ((written & (1UL << f)) == 0)
                continue;
            var field = Shape.Fields[f];
            if (field.WrittenInside(in block) is { } inner)
                paths.AddRange(inner.AsValueEnumerable().Select(p => $"{field.Name}.{p}").ToArray());
            else
                paths.Add(field.Name);
        }
        return paths;
    }

    // Decision 325: on one line, `requires: { families: { mage: 2 }, resources: { wood: 10 } }`.
    internal override List<string> Texts(in T source, GameData data)
    {
        if (get(in source) is not { } block)
            return [];
        var inside = FieldShape<TBlock>.TextsOf(in block, Shape.Written(in block), Shape.Fields, data);
        return [inside.Count == 0 ? $"{Name}: {{}}" : $"{Name}: {{ {inside.AsValueEnumerable().JoinToString(", ")} }}"];
    }

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is not { } block)
            return;
        var inside = $"{path}.{Name}";
        dump.Entry(inside); // written with no field set is still written
        var written = Shape.Written(in block);
        for (var f = 0; f < Shape.Fields.Count; f++)
        {
            if ((written & (1UL << f)) != 0)
                Shape.Fields[f].Dump(in block, inside, dump);
        }
    }

    // Decision 114: the block with the fields it writes, so the bake's builder merges it as the load does.
    internal override string? Code(in T source, ContentCode code)
    {
        if (get(in source) is not { } block)
            return null;
        var mask = string.Create(CultureInfo.InvariantCulture, $"0x{Shape.Written(in block):X}UL");
        return $"global::Loum.Authoring.BlockShape.With({code.Struct(in block, Shape.Fields)}, {mask})";
    }

    internal override bool IdsOwned(in T source, Func<Type, int, object, bool> owns)
    {
        if (get(in source) is not { } block)
            return true;
        foreach (var field in Shape.Fields)
        {
            if (!field.IdsOwned(in block, owns))
                return false;
        }
        return true;
    }

    internal override string? Refusal(in T source)
    {
        if (get(in source) is not { } block)
            return null;
        foreach (var field in Shape.Fields)
        {
            if (field.Refusal(in block) is { } why)
                return $"its `{field.Name}`: {why}";
        }
        return null;
    }
}

/// <summary>One of an enum's members, by its name in snake_case (decision 315): <c>by: units</c>.</summary>
internal sealed class EnumField<T, TEnum>(
    string name,
    string member,
    bool required,
    (string Key, TEnum Value)[] values,
    Setter<T, TEnum> set,
    Getter<T, TEnum?> get
) : FieldShape<T>(name, member, required)
    where T : struct
    where TEnum : struct, System.Enum
{
    internal override bool IsSet(in T source) => get(in source) is not null;

    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (!targetWrote && get(in source) is { } value)
            set(ref target, value);
    }

    internal override string Kind => $"one of {Keys()}";

    internal override IReadOnlyList<string> Values => [.. values.AsValueEnumerable().Select(static v => v.Key)];

    // `templates` or `units`, as a message writes them.
    private string Keys() =>
        values.Length == 1
            ? $"`{values[0].Key}`"
            : $"{string.Join(", ", values.AsValueEnumerable().Take(values.Length - 1).Select(static v => $"`{v.Key}`").ToArray())} or `{values[^1].Key}`";

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (value is DataValue { IsNull: false, Quoted: false } text)
        {
            foreach (var (written, member) in values)
            {
                if (written == text.Text)
                {
                    set(ref target, member);
                    return;
                }
            }
        }
        var keys = values.AsValueEnumerable().Select(static v => v.Key).ToArray();
        var closest = value is DataValue { Quoted: false } other ? Suggestions.Closest(other.Text, keys) : null;
        reader.Diagnostics.Error(
            value.Range,
            closest is null ? $"`{Name}` is {Keys()}." : $"`{Name}` is {Keys()}: did you mean `{closest}`?"
        );
    }

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is { } value)
            dump.Line($"{path}.{Name}", KeyOf(value));
    }

    internal override string? Code(in T source, ContentCode code) =>
        get(in source) is { } value ? $"{ContentCode.TypeName(typeof(TEnum))}.{value}" : null;

    // Decision 151: what the builder is given is one of the members the reader would take.
    internal override string? Refusal(in T source) =>
        get(in source) is { } value
        && !values.AsValueEnumerable().Any(v => EqualityComparer<TEnum>.Default.Equals(v.Value, value))
            ? $"`{Name}` holds {value}, which isn't one of its members: {Keys()}."
            : null;

    // The member's key: one outside the enum is refused by the builder (Refusal).
    private string KeyOf(TEnum value) =>
        values.AsValueEnumerable().First(v => EqualityComparer<TEnum>.Default.Equals(v.Value, value)).Key;
}

/// <summary>
/// A stat and its part (decision 322), <c>hunger.value.decay</c>: a modifier's. Read by the
/// reader's one rule for stat paths (decisions 304, 306 and 308).
/// </summary>
internal sealed class StatPathField<T>(
    string name,
    string member,
    bool required,
    Setter<T, StatPath> set,
    Getter<T, StatPath?> get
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
        "a stat, by its trait and its name, then `.decay`, `.min` or `.max` for a part, as `hunger.value.decay`";

    internal override bool IsStat => true;

    internal override bool TakesParts => true;

    // !: an unset field is null, which its setter takes as any reference.
    internal override bool Unbind(ref T target)
    {
        if (get(in target) is not { Stat.Shape: null })
            return false;
        set(ref target, null!);
        return true;
    }

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is { } written)
            dump.Line($"{path}.{Name}", written.ToString());
    }

    internal override string? Code(in T source, ContentCode code) =>
        get(in source) is { } value ? ContentCode.StatPath(value) : null;

    internal override bool IdsOwned(in T source, Func<Type, int, object, bool> owns) =>
        get(in source) is not { } value || owns(typeof(StatData), value.Stat.Index, value.Stat);

    // In a line, a stat naming none leaves the line out (decision 318); elsewhere it's left unset
    // when optional, an error when required (decision 306).
    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (value is not DataValue { IsNull: false, Quoted: false } text)
        {
            reader.Diagnostics.Error(
                value.Range,
                $"`{Name}` is a stat, by its trait and its name: `hunger.value`, or `hunger.value.decay` for a part."
            );
            return;
        }
        if (reader.StatPath(text, Required ? reader.LineLeftOut : "This field") is var (stat, part))
            set(ref target, new StatPath(stat, part));
    }
}

/// <summary>One key of a choice (decision 324): its text in the data, the kind it stands for, its unit and bounds.</summary>
/// <param name="Key">The key in the data, <c>flat</c>: the enum member's name in snake_case.</param>
/// <param name="Kind">The enum member it stands for.</param>
/// <param name="Unit">How its number converts to sim units.</param>
/// <param name="Min">The smallest value, in design units; <see cref="long.MinValue"/> for none.</param>
/// <param name="Max">The largest value, in design units; <see cref="long.MaxValue"/> for none.</param>
/// <param name="Exclusive">True when the value must be strictly between the bounds.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly record struct ChoiceKey<TKind>(
    string Key,
    TKind Kind,
    UnitKind Unit,
    long Min,
    long Max,
    bool Exclusive
)
    where TKind : struct, Enum;

/// <summary>
/// One key among several, its kind and its number (decisions 323 and 324): a modifier's
/// <c>flat</c> or <c>percent</c>. The reader takes one key; down a chain it's one field, a level
/// writing one key replacing a level above's other.
/// </summary>
internal sealed class ChoiceField<T, TKind>(
    string name,
    string member,
    bool required,
    ChoiceKey<TKind>[] keys,
    Setter<T, Choice<TKind, long>> set,
    Getter<T, Choice<TKind, long>?> get
) : FieldShape<T>(name, member, required)
    where T : struct
    where TKind : struct, Enum
{
    internal override IReadOnlyList<string> Names { get; } = [.. keys.AsValueEnumerable().Select(static k => k.Key)];

    internal override bool IsSet(in T source) => get(in source) is not null;

    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (!targetWrote && get(in source) is { } value)
            set(ref target, value);
    }

    internal override string Kind =>
        "one of: "
        + string.Join(
            "; ",
            keys.AsValueEnumerable()
                .Select(static k =>
                    $"`{k.Key}`, {Bounded(DesignUnits.Describe(k.Unit), new Bounds(k.Min, k.Max, k.Exclusive))}"
                )
                .ToArray()
        );

    // Decision 151: what the builder is given stays within the bounds the reader would hold it to.
    internal override string? Refusal(in T source)
    {
        if (get(in source) is not { } value)
            return null;
        var kind = value.Kind;
        if (
            keys.AsValueEnumerable().FirstOrDefault(k => EqualityComparer<TKind>.Default.Equals(k.Kind, kind))
            is not { Key: not null } at
        )
        {
            return $"`{Name}` holds {kind}, which isn't one of its keys: {Wanted}.";
        }
        if (at.Unit == UnitKind.TilesPerSecond)
            return null; // its sim units hang on the sim's ticks per second
        var bounds = new Bounds(Sim(at.Min, at.Unit), Sim(at.Max, at.Unit), at.Exclusive);
        return bounds.Holds(value.Value)
            ? null
            : $"`{at.Key}` is {value.Value} in sim units: it's {bounds.Describe()} in sim units.";
    }

    // A bound in design units, in sim units; no bound stays none.
    private static long Sim(long bound, UnitKind unit) =>
        bound is long.MinValue or long.MaxValue || !DesignUnits.TryConvert(bound, unit, 1, out var sim) ? bound : sim;

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        var at = keys.AsValueEnumerable().First(k => k.Key == key.Text); // the reader found the field by one of its keys
        if (reader.Number(at.Key, value, at.Unit, new Bounds(at.Min, at.Max, at.Exclusive)) is { } number)
            set(ref target, new Choice<TKind, long>(at.Kind, number));
    }

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is not { } value)
            return;
        var at = keys.AsValueEnumerable().First(k => EqualityComparer<TKind>.Default.Equals(k.Kind, value.Kind));
        dump.Line($"{path}.{at.Key}", dump.Value(value.Value, at.Unit));
    }

    internal override string? Code(in T source, ContentCode code) =>
        get(in source) is { } value
            ? $"new global::Loum.Authoring.Choice<{ContentCode.TypeName(typeof(TKind))}, long>({ContentCode.TypeName(typeof(TKind))}.{value.Kind}, {ContentCode.Long(value.Value)})"
            : null;
}

/// <summary>
/// A tile from another, <c>[x, y]</c> in whole tiles, each from <c>-MaxSide</c> to <c>MaxSide</c> of
/// <see cref="TileMasks"/>: where a footprint's first tile is, from its element's (decision 437).
/// </summary>
internal sealed class TileOffsetField<T>(
    string name,
    string member,
    bool required,
    Setter<T, TileOffset> set,
    Getter<T, TileOffset?> get
) : FieldShape<T>(name, member, required)
    where T : struct
{
    private static readonly Bounds Reach = new(-Masks.MaxSide, Masks.MaxSide, Exclusive: false);

    internal override bool IsSet(in T source) => get(in source) is not null;

    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (!targetWrote && get(in source) is { } value)
            set(ref target, value);
    }

    internal override string Kind => $"a tile from this one, `[x, y]` in whole tiles, each {Reach.Describe()}";

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (value is not DataList { Items.Count: 2 } list)
        {
            reader.Diagnostics.Error(value.Range, $"`{Name}` is a tile, `[x, y]` in whole tiles: `[0, 0]`, `[-1, 2]`.");
            return;
        }
        var x = reader.Number(Name, list.Items[0], UnitKind.Integer, Reach);
        var y = reader.Number(Name, list.Items[1], UnitKind.Integer, Reach);
        if (x is { } tilesX && y is { } tilesY)
            set(ref target, new TileOffset((int)tilesX, (int)tilesY));
    }

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is { } tile)
            dump.Line($"{path}.{Name}", string.Create(CultureInfo.InvariantCulture, $"[{tile.X}, {tile.Y}]"));
    }

    internal override string? Code(in T source, ContentCode code) =>
        get(in source) is { } tile
            ? string.Create(CultureInfo.InvariantCulture, $"new global::Loum.Values.TileOffset({tile.X}, {tile.Y})")
            : null;

    // Decision 151: what the builder is given is a tile the reader would take.
    internal override string? Refusal(in T source) =>
        get(in source) is { } tile && (!Reach.Holds(tile.X) || !Reach.Holds(tile.Y))
            ? $"`{Name}` holds [{tile.X}, {tile.Y}]: each is {Reach.Describe()}."
            : null;
}

/// <summary>
/// A grid written as a list of text rows, every one as long (<see cref="RowsLegend"/>): rows of sub-tiles,
/// <c>[ ".....", "..x..", "....." ]</c> (decisions 437 and 444), whose tiles the game's check reads against the map's
/// (decision 445), or a footprint of whole tiles, <c>[ "##", "#." ]</c> (decision 500). The grid's own type gives its
/// characters, its words and any reading beyond the rows'.
/// </summary>
internal sealed class TextRowsField<T, TRows>(
    string name,
    string member,
    bool required,
    Setter<T, TRows> set,
    Getter<T, TRows?> get
) : FieldShape<T>(name, member, required)
    where T : struct
    where TRows : class, ITextRows<TRows>
{
    internal override bool IsSet(in T source) => get(in source) is not null;

    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (!targetWrote && get(in source) is { } value)
            set(ref target, value);
    }

    internal override string Kind
    {
        get
        {
            var legend = TRows.Legend;
            return $"rows of {legend.Cell}s, each `{legend.On}` {legend.OnWord} or `{legend.Off}` {legend.OffWord}";
        }
    }

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        var legend = TRows.Legend;
        if (value is not DataList list)
        {
            reader.Diagnostics.Error(
                value.Range,
                $"`{Name}` is a list of rows of {legend.Cell}s: `[ \"...\", \".{legend.On}.\", \"...\" ]`."
            );
            return;
        }
        var rows = new string[list.Items.Count];
        for (var i = 0; i < rows.Length; i++)
        {
            // A row read as nothing, where the grid's character starts a YAML comment, says so: `- ##` is a comment.
            if (list.Items[i] is DataValue { IsNull: true } && legend.EmptyRow is { } why)
            {
                reader.Diagnostics.Error(list.Items[i].Range, $"`{Name}`'s row {i + 1} is empty: {why}.");
                return;
            }
            if (list.Items[i] is not DataValue { IsNull: false } row)
            {
                reader.Diagnostics.Error(
                    list.Items[i].Range,
                    $"`{Name}`'s rows are text, each {legend.Cell} `{legend.On}` or `{legend.Off}`: `\".{legend.On}.\"`."
                );
                return;
            }
            rows[i] = row.Text;
        }
        if (TRows.FromRows(rows, out var problem) is { } read)
            set(ref target, read);
        else
            reader.Diagnostics.Error(value.Range, $"`{Name}` {problem}");
    }

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is { } rows)
            dump.Line($"{path}.{Name}", string.Join(' ', rows.Rows));
    }

    // Its rows, as written: an array of numbers would be a blob of the baked assembly's own.
    internal override string? Code(in T source, ContentCode code) =>
        get(in source) is { } rows
            ? $"{ContentCode.TypeName(typeof(TRows))}.Of({string.Join(", ", rows.Rows.AsValueEnumerable().Select(ContentCode.Text).ToArray())})"
            : null;
}

/// <summary>
/// An element's shapes (decision 444): a list of shapes, each a list of rings, each a list of <c>[x, y]</c>, whole
/// milli-tiles from the element's origin, each within <see cref="Footprints.MaxReach"/>:
/// <c>[ [ [ [-100, -100], [100, -100], [0, 100] ] ] ]</c>, one shape of one triangle.
/// </summary>
internal sealed class ShapesField<T>(
    string name,
    string member,
    bool required,
    Setter<T, Shapes> set,
    Getter<T, Shapes?> get
) : FieldShape<T>(name, member, required)
    where T : struct
{
    private static readonly Bounds Reach = new(-Footprints.MaxReach, Footprints.MaxReach, Exclusive: false);

    internal override bool IsSet(in T source) => get(in source) is not null;

    internal override void Merge(ref T target, in T source, bool targetWrote)
    {
        if (!targetWrote && get(in source) is { } value)
            set(ref target, value);
    }

    internal override string Kind =>
        $"shapes, each a list of rings, each a list of `[x, y]` in whole milli-tiles, each {Reach.Describe()}";

    internal override void Read(DataValue key, DataNode value, ref T target, DataReader reader)
    {
        if (value is not DataList shapes)
        {
            Refuse(value, reader);
            return;
        }
        var read = new (int X, int Y)[shapes.Items.Count][][];
        for (var s = 0; s < read.Length; s++)
        {
            if (shapes.Items[s] is not DataList rings)
            {
                Refuse(shapes.Items[s], reader);
                return;
            }
            read[s] = new (int X, int Y)[rings.Items.Count][];
            for (var r = 0; r < rings.Items.Count; r++)
            {
                if (rings.Items[r] is not DataList vertices)
                {
                    Refuse(rings.Items[r], reader);
                    return;
                }
                read[s][r] = new (int X, int Y)[vertices.Items.Count];
                for (var v = 0; v < vertices.Items.Count; v++)
                {
                    if (vertices.Items[v] is not DataList { Items.Count: 2 } vertex)
                    {
                        Refuse(vertices.Items[v], reader);
                        return;
                    }
                    var x = reader.Number(Name, vertex.Items[0], UnitKind.Integer, Reach);
                    var y = reader.Number(Name, vertex.Items[1], UnitKind.Integer, Reach);
                    if (x is not { } vx || y is not { } vy)
                        return;
                    read[s][r][v] = ((int)vx, (int)vy);
                }
            }
        }
        set(ref target, new Shapes(read));
    }

    private void Refuse(DataNode at, DataReader reader) =>
        reader.Diagnostics.Error(
            at.Range,
            $"`{Name}` is a list of shapes, each a list of rings, each a list of `[x, y]` in whole milli-tiles: `[ [ [ [-100, -100], [100, -100], [0, 100] ] ] ]`."
        );

    internal override void Dump(in T source, string path, DataDump dump)
    {
        if (get(in source) is { } shapes)
            dump.Line($"{path}.{Name}", Written(shapes));
    }

    internal override string? Code(in T source, ContentCode code) =>
        get(in source) is { } shapes ? $"new global::Loum.Values.Shapes({Written(shapes, inCode: true)})" : null;

    // The shapes as the data writes them, on one line, `[[[[x, y], ...]]]`; in code, arrays of tuples, which the baked
    // assembly holds as they are (a collection expression of a list would add a type of its own to it).
    private static string Written(Shapes shapes, bool inCode = false)
    {
        const string Vertex = "(int X, int Y)";
        string Open(string rank) => inCode ? $"new {Vertex}{rank} {{ " : "[";
        var close = inCode ? " }" : "]";
        var text = new System.Text.StringBuilder(Open("[][][]"));
        for (var s = 0; s < shapes.Count; s++)
        {
            text.Append(s == 0 ? "" : ", ").Append(Open("[][]"));
            for (var r = 0; r < shapes[s].Count; r++)
            {
                text.Append(r == 0 ? "" : ", ").Append(Open("[]"));
                var ring = shapes[s][r];
                for (var v = 0; v < ring.Count; v++)
                {
                    text.Append(v == 0 ? "" : ", ")
                        .Append(inCode ? '(' : '[')
                        .Append(CultureInfo.InvariantCulture, $"{ring[v].X}, {ring[v].Y}")
                        .Append(inCode ? ')' : ']');
                }
                text.Append(close);
            }
            text.Append(close);
        }
        return text.Append(close).ToString();
    }
}
