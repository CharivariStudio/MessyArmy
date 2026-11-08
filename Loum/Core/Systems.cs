using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// A system: builds its queries once, in its constructor from a <see cref="SystemSetup"/>, then
/// runs once per tick, in the order the game added it (decision 62). It holds only what it built
/// at setup (queries, ids, its random stream, its event readers): the sim's state lives in Flecs
/// components, and a reader's place is the sim's (decision 162). A field of its that could change
/// between two ticks is a compile error (LOUM2003, decision 394), since a load would lose it, unless
/// <see cref="NotSimStateAttribute"/> says it isn't sim state.
/// </summary>
public interface ISystem
{
    /// <summary>One tick of the system's work: no allocation (CSharpRules X5).</summary>
    void Run(in Tick tick);
}

/// <summary>
/// Says a system's field isn't sim state, so a load losing it loses nothing (decision 394): a buffer,
/// empty between ticks, or a table fixed at setup. What it holds is never read in a later tick as
/// something an earlier one left; if it were, it would belong in a component.
/// </summary>
/// <param name="why">What it holds, for whoever reviews it: <c>scratch</c>, <c>fixed at setup</c>.</param>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Parameter, Inherited = false)]
public sealed class NotSimStateAttribute(string why) : Attribute
{
    /// <summary>What it holds.</summary>
    public string Why { get; } = why;
}

/// <summary>The tick being run: made by the sim only.</summary>
public readonly struct Tick
{
    internal Tick(long number) => Number = number;

    /// <summary>The tick's number: 1 for the first <see cref="Sim.Step"/>.</summary>
    public long Number { get; }
}

/// <summary>
/// What a system gets when it's made: the world for its queries, its random stream, the entities
/// of the data's keys and entries, the fixed targets of its queries, and readers of the sim's events.
/// </summary>
public sealed class SystemSetup
{
    private readonly SimContent _content;
    private readonly SimEvents _events;
    private readonly string _system;

    internal SystemSetup(World world, SimRandom random, SimContent content, SimEvents events, string system)
    {
        World = world;
        Random = random;
        _content = content;
        _events = events;
        _system = system;
    }

    /// <summary>The sim's world, to build the system's queries (<c>NeedsQuery.Build(setup.World)</c>).</summary>
    public World World { get; }

    /// <summary>The system's own stream: seeded from the sim's seed and the system's type.</summary>
    public SimRandom Random { get; }

    /// <summary>
    /// The entity of a keyed trait's key (<c>hunger</c>), the target of its pairs: what a query with a
    /// fixed target is built with (decision 46), <c>NeedQuery.Build(setup.World, need: setup.KeyOf(hunger))</c>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The key comes from another load of the data.</exception>
    public Entity KeyOf<T>(TraitKey<T> key)
        where T : struct, ITraitData<T>
    {
        ArgumentNullException.ThrowIfNull(key);
        return _content.KeyOf(key);
    }

    /// <summary>
    /// The entity of a gauge (decisions 286 and 304), a stat with zones, one of <c>data.Gauges</c>:
    /// the target of its <see cref="GaugeZone"/> pairs, what a zone query is built with,
    /// <c>ZoneQuery.Build(setup.World, gauge: setup.GaugeOf(data.Stat(Stats.Hunger.Value)))</c>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="stat"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The key comes from another load of the data.</exception>
    /// <exception cref="ArgumentException">The stat has no zones.</exception>
    public Entity GaugeOf(TraitKey<StatData> stat)
    {
        ArgumentNullException.ThrowIfNull(stat);
        return _content.GaugeOf(stat);
    }

    /// <summary>
    /// The companion of an entry units spawn from or inherit (decisions 228 and 244): the entity
    /// holding the template's state in play, its <see cref="TemplateAverage"/>s among them.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The id comes from another load of the data, or its entry has no companion.</exception>
    public Entity CompanionOf<T>(Id<T> id)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(id);
        return _content.CompanionOf(id);
    }

    /// <summary>The entry a companion is of, as the data names it, <c>factions.skeleton</c>; null for another entity.</summary>
    public string? CompanionName(Entity companion) => _content.CompanionName(companion);

    /// <summary>
    /// An effect as the data writes it, by its number in an <see cref="EffectApplied"/>:
    /// <c>add: { stat: happiness.value, amount: -10 }</c> (decision 325's text).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">No effect of the data has that number.</exception>
    public string EffectText(EffectRef effect) =>
        _content.Hooks is { } hooks && !effect.IsNone && effect.Index < hooks.Effects.Length
            ? hooks.Effects[effect.Index].Text
            : throw new ArgumentOutOfRangeException(nameof(effect), "No effect of the data has that number.");

    /// <summary>
    /// True for an effect that changes a stat's value by an amount, the one-shot <c>add</c>: its
    /// <see cref="EffectApplied.Amount"/> is what it added. A named traits' <c>add</c> or
    /// <c>remove</c> (decision 249) has none: 0.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">No effect of the data has that number.</exception>
    public bool EffectHasAmount(EffectRef effect) =>
        _content.Hooks is { } hooks && !effect.IsNone && effect.Index < hooks.Effects.Length
            ? hooks.Effects[effect.Index].Kind == EffectKind.Amount
            : throw new ArgumentOutOfRangeException(nameof(effect), "No effect of the data has that number.");

    /// <summary>
    /// A reader of the sim's events of kind <typeparamref name="T"/> (decision 162), such as
    /// <see cref="ZoneChanged"/>: made at setup, read in <c>Run</c>, it sees what's published from
    /// now on, each event once.
    /// </summary>
    /// <exception cref="InvalidOperationException">The sim has no events of that kind.</exception>
    public EventReader<T> Events<T>()
        where T : unmanaged => _events.Reader<T>(_system);

    /// <summary>
    /// What raises a declared event (decision 342), <typeparamref name="T"/> marked
    /// <c>[HookEvent]</c>: made at setup, published in <c>Run</c>, its hooks fired on its subject
    /// by the effects pass in the same tick.
    /// </summary>
    /// <exception cref="InvalidOperationException">The event isn't declared in the data's game.</exception>
    public EventPublisher<T> Publisher<T>()
        where T : unmanaged, IHookEvent => new(_events.Of<T>());
}

/// <summary>Publishes a declared event (decision 342): its hooks fire on its subject this tick.</summary>
public sealed class EventPublisher<T>
    where T : unmanaged, IHookEvent
{
    private readonly Events<T> _stream;

    internal EventPublisher(Events<T> stream) => _stream = stream;

    /// <summary>Raises <paramref name="happened"/>, on the sim's thread.</summary>
    public void Publish(in T happened) => _stream.Publish(happened);
}
