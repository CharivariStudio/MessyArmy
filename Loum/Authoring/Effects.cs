using System.ComponentModel;
using Loum.Ecs;
using Loum.Values;

namespace Loum.Authoring;

/// <summary>A struct declared with <see cref="EffectDataAttribute"/>: the generator implements it with its field list.</summary>
public interface IEffectData<T>
    where T : struct, IEffectData<T>
{
    /// <summary>The effect's verb and fields, written by the generator.</summary>
    static abstract EffectShape<T> Shape { get; }
}

/// <summary>
/// An event hooks answer (decision 342), declared with <see cref="HookEventAttribute"/>: published as
/// any event is, its hooks firing on <see cref="Subject"/>.
/// </summary>
public interface IHookEvent
{
    /// <summary>
    /// What the event happened to: a unit, or a type's companion. Its hooks fire when the effects
    /// pass reads the event, the tick it's raised: a subject gone by then, or holding no traits, fires none.
    /// </summary>
    Entity Subject { get; }
}

/// <summary>A declared event (decision 342): its name in the data and its struct; built by generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class HookEventShape
{
    /// <exception cref="ArgumentException"><paramref name="name"/> isn't snake_case, or starts with <c>enter_</c> or <c>exit_</c>, Loum's zone events.</exception>
    private protected HookEventShape(string name, Type type)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!DataKeys.IsSnakeCase(name))
            throw new ArgumentException(DataKeys.Refusal(name), nameof(name));
        if (Hook.ZoneEvent(name) is not null)
        {
            throw new ArgumentException(
                $"`{name}` is a zone's event, Loum's own (decision 342): name a game's event otherwise.",
                nameof(name)
            );
        }
        Name = name;
        Type = type;
    }

    /// <summary>The event's name in the data, written <c>on_&lt;name&gt;</c>.</summary>
    public string Name { get; }

    /// <summary>The struct the sim publishes.</summary>
    public Type Type { get; }

    /// <summary>Hands <paramref name="visitor"/> the event's struct, for the sim to make its stream and read it, with no reflection.</summary>
    internal abstract void Accept(IHookEventVisitor visitor, int index);
}

/// <summary>A declared event published as <typeparamref name="T"/>; built by generated code only.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class HookEventShape<T> : HookEventShape
    where T : unmanaged, IHookEvent
{
    /// <summary>The event <paramref name="name"/>.</summary>
    public HookEventShape(string name)
        : base(name, typeof(T)) { }

    internal override void Accept(IHookEventVisitor visitor, int index) => visitor.Visit<T>(index);
}

/// <summary>What the sim does with each declared event's struct: its stream, its reader.</summary>
internal interface IHookEventVisitor
{
    /// <summary>One declared event, <paramref name="index"/> its place among the data's.</summary>
    void Visit<T>(int index)
        where T : unmanaged, IHookEvent;
}

/// <summary>One form of an effect (decision 341): its verb, its struct and fields, for the reader, <c>check</c> and the language server.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class EffectShape
{
    /// <exception cref="ArgumentException">
    /// <paramref name="verb"/> isn't snake_case, a field is named <c>scope</c> or <c>chance</c>
    /// (every effect's, Loum's), or there are more than <see cref="SectionShape.MaxFields"/> fields.
    /// </exception>
    private protected EffectShape(string verb, Type type, IReadOnlyList<FieldShape> fields)
    {
        ArgumentNullException.ThrowIfNull(verb);
        ArgumentNullException.ThrowIfNull(fields);
        if (!DataKeys.IsSnakeCase(verb))
            throw new ArgumentException(DataKeys.Refusal(verb), nameof(verb));
        if (fields.Count > SectionShape.MaxFields)
        {
            throw new ArgumentException(
                $"`{verb}` declares {fields.Count} fields: at most {SectionShape.MaxFields}.",
                nameof(fields)
            );
        }
        foreach (var field in fields)
        {
            if (field.Names.AsValueEnumerable().Any(static n => n is Scope or Chance))
            {
                throw new ArgumentException(
                    $"`{verb}`'s `{field.Name}`: `scope` and `chance` are every effect's (decision 341), never a field.",
                    nameof(fields)
                );
            }
        }
        Verb = verb;
        Type = type;
        Fields = fields;
    }

    /// <summary>Every effect's key saying where it applies.</summary>
    internal const string Scope = "scope";

    /// <summary>Every effect's key saying how often it happens, a whole percent.</summary>
    internal const string Chance = "chance";

    /// <summary>The effect's verb in the data: <c>add</c>.</summary>
    public string Verb { get; }

    /// <summary>The struct its fields are read into.</summary>
    public Type Type { get; }

    /// <summary>Its fields, in declaration order.</summary>
    public IReadOnlyList<FieldShape> Fields { get; }

    /// <summary>
    /// True for a form Loum's effects pass runs (decision 337: the one-shot <c>add</c> since e1-1a,
    /// the named traits' <c>add</c> and <c>remove</c> since e1-1b, the permanent modifier since
    /// e1-2b); any other, a game's, is read, checked and reported new.
    /// </summary>
    internal bool Runs =>
        Type == typeof(AddAmount)
        || Type == typeof(AddTraits)
        || Type == typeof(RemoveTraits)
        || Type == typeof(AddModifier);

    /// <summary>What a form not run yet waits for, in messages: a game's form, its system.</summary>
    internal const string Later = "its system";

    /// <summary>
    /// True when <paramref name="keys"/>, an effect's written keys less <c>scope</c> and
    /// <c>chance</c>, are this form's: each a key of one of its fields, every required field written.
    /// </summary>
    internal bool Matches(IReadOnlyCollection<string> keys)
    {
        foreach (var key in keys)
        {
            if (!Fields.AsValueEnumerable().Any(f => f.Names.AsValueEnumerable().Contains(key)))
                return false;
        }
        foreach (var field in Fields)
        {
            if (!field.Required)
                continue;
            var written = false;
            foreach (var name in field.Names)
                written |= keys.AsValueEnumerable().Contains(name);
            if (!written)
                return false;
        }
        return true;
    }

    /// <summary>The form as people read it: <c>add: { stat, amount }</c>.</summary>
    internal string Form =>
        $"`{Verb}: {{ {string.Join(", ", Fields.AsValueEnumerable().Where(static f => f.Required).Select(static f => f.Names.Count == 1 ? f.Name : string.Join(" | ", f.Names)).ToArray())} }}`";

    /// <summary>Reads an effect of this form from <paramref name="fields"/>, its keys this form's; null when it's left out, said.</summary>
    internal abstract Effect? Read(
        DataValue verb,
        DataMap fields,
        DataReader reader,
        WhileScope scope,
        long chance,
        SourceRange at
    );
}

/// <summary>The shape of one effect form's struct; built by generated code only.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class EffectShape<T> : EffectShape
    where T : struct, IEffectData<T>
{
    /// <summary>The form of <paramref name="verb"/> with <paramref name="fields"/>.</summary>
    public EffectShape(string verb, IReadOnlyList<FieldShape<T>> fields)
        : base(verb, typeof(T), fields) => TypedFields = fields;

    internal IReadOnlyList<FieldShape<T>> TypedFields { get; }

    internal override Effect? Read(
        DataValue verb,
        DataMap fields,
        DataReader reader,
        WhileScope scope,
        long chance,
        SourceRange at
    )
    {
        var data = reader.ReadLine(verb, fields, TypedFields, Verb, "effect", out var written, out var kept);
        return kept ? new Effect<T>(this, data, written, at, scope, chance) : null;
    }
}

/// <summary>
/// One effect of a hook (decisions 248 and 341), as read: its form, its fields, where it applies and
/// how often. A form's fields are its struct's; <see cref="Scope"/> and <see cref="Chance"/> every effect's.
/// </summary>
public abstract class Effect
{
    private protected Effect(EffectShape shape, ulong written, SourceRange at, WhileScope scope, long chance)
    {
        Shape = shape;
        Written = written;
        At = at;
        Scope = scope;
        Chance = chance;
    }

    /// <summary>The form read.</summary>
    internal EffectShape Shape { get; }

    /// <summary>The fields it writes, a bit each in the form's order.</summary>
    internal ulong Written { get; private protected set; }

    /// <summary>Where it's written: the effect's item in its hook's list.</summary>
    internal SourceRange At { get; }

    /// <summary>Where it applies: its subject (<c>self</c>, the default) or a level of its chain, or a named template.</summary>
    internal WhileScope Scope { get; }

    /// <summary>How often it happens, a whole percent from 0 to 100: 100 unless written (decision 340).</summary>
    internal long Chance { get; }

    /// <summary>Its fields as people read them (decision 325): <c>add: { stat: happiness.value, amount: -10 }</c>, with its scope and chance.</summary>
    internal abstract string Text(GameData data);

    /// <summary>Writes it as lines of the dump under <paramref name="path"/> (decision 119).</summary>
    internal abstract void Dump(string path, DataDump dump);

    /// <summary>The effect as the bake's C#: <c>builder.Effect(...)</c>.</summary>
    internal abstract string Code(ContentCode code);

    /// <summary>Leaves unset each optional field naming a stat that didn't resolve (decision 306); true when a required one didn't: the effect goes whole.</summary>
    internal abstract bool Unbind();

    /// <summary>The stat it names, for the loader's checks; null for a form naming none.</summary>
    internal abstract Stat? StatNamed { get; }

    /// <summary>The named traits it gives (decision 249, <c>add: { traits }</c>); null for another form.</summary>
    internal abstract IdList<TraitEntry>? TraitsAdded { get; }

    /// <summary>The named traits it takes back (<c>remove: { traits }</c>); null for another form.</summary>
    internal abstract IdList<TraitEntry>? TraitsRemoved { get; }
}

/// <summary>An effect of the form <typeparamref name="T"/>.</summary>
internal sealed class Effect<T>(
    EffectShape<T> shape,
    T data,
    ulong written,
    SourceRange at,
    WhileScope scope,
    long chance
) : Effect(shape, written, at, scope, chance)
    where T : struct, IEffectData<T>
{
    private T _data = data;

    /// <summary>Its fields, as read.</summary>
    public T Data => _data;

    private EffectShape<T> Typed { get; } = shape;

    internal override Stat? StatNamed =>
        _data switch // what runs (decision 337)
        {
            AddAmount amount => amount.Stat,
            AddModifier modifier => modifier.Stat.Stat,
            _ => null,
        };

    internal override IdList<TraitEntry>? TraitsAdded => _data is AddTraits add ? add.Traits : null;

    internal override IdList<TraitEntry>? TraitsRemoved => _data is RemoveTraits remove ? remove.Traits : null;

    internal override string Text(GameData data)
    {
        var fields = new List<string>();
        for (var f = 0; f < Typed.TypedFields.Count; f++)
        {
            if ((Written & (1UL << f)) == 0)
                continue;
            var dump = new DataDump(data, design: true);
            Typed.TypedFields[f].Dump(in _data, "", dump);
            foreach (var text in dump.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries))
                fields.Add(text[1..]); // `.amount: -10` → `amount: -10`
        }
        if (Scope.Kind != WhileScope.ScopeKind.Self)
            fields.Add($"{EffectShape.Scope}: {Scope.Text(data)}");
        if (Chance != 100)
            fields.Add($"{EffectShape.Chance}: {DataDump.Number(Chance)}");
        return $"{Shape.Verb}: {{ {string.Join(", ", fields)} }}";
    }

    internal override void Dump(string path, DataDump dump)
    {
        var at = $"{path}.{Shape.Verb}";
        dump.Entry(at);
        for (var f = 0; f < Typed.TypedFields.Count; f++)
        {
            if ((Written & (1UL << f)) != 0)
                Typed.TypedFields[f].Dump(in _data, at, dump);
        }
        if (Scope.Kind != WhileScope.ScopeKind.Self)
            dump.Line($"{at}.{EffectShape.Scope}", Scope.Text(dump.Data));
        if (Chance != 100)
            dump.Line($"{at}.{EffectShape.Chance}", DataDump.Number(Chance));
    }

    internal override string Code(ContentCode code) =>
        $"{ContentCode.Builder}.Effect({code.Struct(in _data, Typed.TypedFields)}, 0x{Written:X}UL, {code.Scope(Scope)}, {ContentCode.Long(Chance)})";

    internal override bool Unbind()
    {
        for (var f = 0; f < Typed.TypedFields.Count; f++)
        {
            var copy = _data;
            if (Typed.TypedFields[f].Required && Typed.TypedFields[f].Unbind(ref copy))
                return true;
        }
        for (var f = 0; f < Typed.TypedFields.Count; f++)
        {
            if (Typed.TypedFields[f].Unbind(ref _data))
                Written &= ~(1UL << f);
        }
        return false;
    }
}

/// <summary>
/// A hook (decisions 248, 270 and 271): <c>on_&lt;event&gt;: [ effects ]</c> in a block of traits,
/// run once, in order, on whoever owns the block when the event happens to it. Its event is resolved
/// once every zone is known: Loum's <c>enter_&lt;zone&gt;</c> and <c>exit_&lt;zone&gt;</c>, or a
/// declared event (decision 342).
/// </summary>
public sealed class Hook
{
    internal Hook(string @event, SourceRange at)
    {
        Event = @event;
        At = at;
    }

    /// <summary>The key's prefix: <c>on_</c>. A bare <c>on</c> is YAML 1.1's true, never a key.</summary>
    internal const string Prefix = "on_";

    /// <summary>Loum's zone events' prefixes (decisions 248 and 339).</summary>
    internal const string Enter = "enter_";

    /// <summary>The exit's.</summary>
    internal const string Exit = "exit_";

    /// <summary>The event as written, without <c>on_</c>: <c>enter_starving</c>.</summary>
    internal string Event { get; }

    /// <summary>Where the hook's key is written.</summary>
    internal SourceRange At { get; }

    /// <summary>Its effects, in order; those left out are gone.</summary>
    internal List<Effect> Effects { get; } = [];

    /// <summary>The event resolved (decision 342), set by the loader or the builder; null until then.</summary>
    internal HookKey? Key { get; set; }

    /// <summary>For a zone's event, entering or not and the zone's name: <c>(true, "starving")</c>; null for another.</summary>
    internal static (bool Enters, string Zone)? ZoneEvent(string @event) =>
        @event.StartsWith(Enter, StringComparison.Ordinal) && @event.Length > Enter.Length
            ? (true, @event[Enter.Length..])
        : @event.StartsWith(Exit, StringComparison.Ordinal) && @event.Length > Exit.Length
            ? (false, @event[Exit.Length..])
        : null;
}

/// <summary>What a hook's event is (decision 342): a zone entered or left, by the zone's trait, or a declared event by its place.</summary>
internal readonly record struct HookKey(HookKind Kind, int Index);

/// <summary>The kinds of event a hook answers.</summary>
internal enum HookKind
{
    /// <summary>A zone entered: <c>enter_&lt;zone&gt;</c>, its index the zone's trait.</summary>
    Enter,

    /// <summary>A zone left: <c>exit_&lt;zone&gt;</c>.</summary>
    Exit,

    /// <summary>A declared event, its index its place among the game's events.</summary>
    Declared,
}

/// <summary>
/// The one-shot <c>add</c> (decision 248): <c>add: { stat: happiness.value, amount: -10 }</c> changes the
/// stat's current value once, kept within its limits; it then moves on its own. At a type it changes
/// the stat where it lives (decision 338): the type's own, else every unit below.
/// </summary>
[EffectData("add")]
public partial struct AddAmount
{
    /// <summary>The stat, by its value's name (decision 304).</summary>
    public Stat Stat;

    /// <summary>
    /// How much, in the stat's units: a number, or <c>{ min, max }</c> drawn each time (decision
    /// 340), within what a stat holds either way (decision 151), as a modifier's <c>flat</c> is.
    /// </summary>
    [Decimal(Min = -StatData.BoundWritten, Max = StatData.BoundWritten)]
    public Amount Amount;
}

/// <summary>
/// The permanent modifier (decision 253): <c>add: { stat: combatant.attack, flat: 1 }</c>, each line
/// a hidden trait holding this one modifier, each application one more stack of it on the subject,
/// or at its scope's level (decision 272), never capped (decision 355) and never taken back: nothing
/// names it.
/// </summary>
[EffectData("add")]
public partial struct AddModifier
{
    /// <summary>The stat it modifies, and what of it.</summary>
    public StatPath Stat;

    /// <summary>How much: <c>flat</c> or <c>percent</c>, one of them.</summary>
    public Choice<AmountKind, long> Amount;

    /// <summary>The modifier its line's hidden trait holds, as a <c>modifiers</c> line writes it (the same fields).</summary>
    internal readonly ModifierData Modifier => new() { Stat = Stat, Amount = Amount };
}

/// <summary>
/// Gives named traits (decision 249): <c>add: { traits: [riot] }</c> on the subject, or at its
/// scope's level, each held until an effect takes it, whatever else gives it (decision 348). At a
/// type it's the type's own, every unit below holding it (decisions 272 and 346). Counted at the end
/// of the effects pass (decision 347).
/// </summary>
[EffectData("add")]
public partial struct AddTraits
{
    /// <summary>The named traits, at least one.</summary>
    public IdList<TraitEntry> Traits;
}

/// <summary>
/// Takes named traits back (decisions 249 and 250): <c>remove: { traits: [riot] }</c>, what effects
/// gave the level, and at a type what its <c>shared</c> block includes (decision 346); never a
/// condition's, nor a unit's data.
/// </summary>
[EffectData("remove")]
public partial struct RemoveTraits
{
    /// <summary>The named traits, at least one.</summary>
    public IdList<TraitEntry> Traits;
}
