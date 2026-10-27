using Messy.Core.Defs;

namespace Messy.Core.Sim;

/// <summary>
/// An event: `Key` happened to `Subject`. The `on_<event>` lists are looked up along `Handlers`'
/// chain; usually the subject itself, but a resource's `eaten` runs on the eater.
/// </summary>
public readonly record struct SimEvent(EventKey Key, SimHost Handlers, SimHost Subject);

/// <summary>
/// Events raised during a tick, run in order when the tick drains them. Effects may raise more
/// events; they run in the same drain, up to <see cref="MaxPerTick"/> to stop runaway loops.
/// Listeners (request triggers...) see every event, in the order they were added.
/// </summary>
public sealed class EventQueue
{
    public const int MaxPerTick = 10_000;

    private readonly Queue<SimEvent> _queue = new();
    private readonly List<Action<SimWorld, SimEvent>> _listeners = new();

    public int Pending => _queue.Count;

    /// <summary>Events dropped because a tick raised more than <see cref="MaxPerTick"/>.</summary>
    public long Dropped { get; private set; }

    public void Raise(EventKey key, SimHost subject) => _queue.Enqueue(new SimEvent(key, subject, subject));

    public void Raise(EventKey key, SimHost handlers, SimHost subject) =>
        _queue.Enqueue(new SimEvent(key, handlers, subject));

    public void Listen(Action<SimWorld, SimEvent> listener) => _listeners.Add(listener);

    internal void Drain(SimWorld world)
    {
        var processed = 0;
        while (_queue.Count > 0)
        {
            if (processed++ == MaxPerTick)
            {
                Dropped += _queue.Count;
                _queue.Clear();
                return;
            }
            var e = _queue.Dequeue();
            for (var h = e.Handlers; h is not null; h = h.Parent)
                if (h.Authored.Events.TryGetValue(e.Key, out var effects))
                    world.Effects.Run(effects, e.Subject);
            foreach (var listener in _listeners) listener(world, e);
        }
    }
}

public readonly record struct EffectContext(SimWorld World, SimHost Subject);

/// <summary>
/// Runs effect lists. Core handles `add` on stats and modifiers; other systems register handlers
/// for the effects they own (drop, kill, offer...). Effects nobody handles yet are kept in
/// <see cref="Unhandled"/> so tests and the Runner can see them.
/// </summary>
public sealed class EffectRunner
{
    private readonly SimWorld _world;
    private readonly Dictionary<Type, Action<EffectDef, EffectContext>> _handlers = new();
    private readonly List<(EffectDef Effect, SimHost Subject)> _unhandled = new();
    private int _nextModifierId = 1;

    internal EffectRunner(SimWorld world)
    {
        _world = world;
        Handle<AddToStat>(AddToStat);
        Handle<AddModifier>(AddModifier);
    }

    public IReadOnlyList<(EffectDef Effect, SimHost Subject)> Unhandled => _unhandled;

    public void Handle<T>(Action<T, EffectContext> handler) where T : EffectDef =>
        _handlers[typeof(T)] = (effect, context) => handler((T)effect, context);

    public void Run(IReadOnlyList<EffectDef> effects, SimHost subject)
    {
        var random = _world.Random("effects");
        foreach (var effect in effects)
        {
            if (!random.Chance(effect.Chance)) continue;
            if (_handlers.TryGetValue(effect.GetType(), out var handler))
                handler(effect, new EffectContext(_world, subject));
            else
                _unhandled.Add((effect, subject));
        }
    }

    /// <summary>Rolls an amount: fixed, or random in its range from the effects stream.</summary>
    public long Roll(Amount amount) =>
        amount.IsFixed ? amount.Min : _world.Random("effects").Range(amount.Min, amount.Max);

    // A one-shot change of the current value. On a faction or the camp: each of its units.
    private void AddToStat(AddToStat effect, EffectContext context)
    {
        var stat = _world.StatIds[effect.Stat];
        var amount = Roll(effect.Amount);
        var host = _world.ScopeHost(context.Subject, effect.Scope);
        if (host is SimEntity entity)
            entity.Stat(stat)?.Change(amount);
        else
            foreach (var unit in _world.UnitsOf(host))
                unit.Stat(stat)?.Change(amount);
    }

    // A permanent modifier on the scope's host. On a faction it reaches all its units, later
    // recruits included, because units read their faction's modifiers.
    private void AddModifier(AddModifier effect, EffectContext context)
    {
        var m = effect.Modifier;
        var host = _world.ScopeHost(context.Subject, effect.Scope);
        host.Modifiers.Add(new Modifier(_world.StatIds[m.Stat], m.Flat, m.Percent,
            new ModifierSource(ModifierOrigin.Effect, _nextModifierId++)));
    }
}
