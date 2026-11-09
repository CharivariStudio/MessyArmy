using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// An effect that applied (decisions 248, 338 and 348): its subject, the effect by its number among
/// the data's, and the amount it added, drawn when ranged (decision 340). Published by the effects
/// pass when a one-shot reached a holder of its stat, and when a traits' effect is applied at the end
/// of the pass, on the unit or the type's companion it changed (decision 347), for what shows them
/// (<c>run --events</c>), after the tick's zone events. A read sorts each tick's by
/// <see cref="Unit"/>, a type's first (decision 405), since a hook on a unit fires in any order.
/// </summary>
/// <param name="Subject">Whom the hook fired on: a unit, or a type's companion.</param>
/// <param name="Unit">The unit's stable id, for a presenter; <c>default</c> for a type's.</param>
/// <param name="Effect">Its place among the data's effects: its text is <c>SystemSetup.EffectText</c>.</param>
/// <param name="Amount">
/// What a one-shot added, in sim units: the amount written, or the one drawn; 0 for a traits'
/// effect (<c>SystemSetup.EffectHasAmount</c>).
/// </param>
[SavedEvent]
public readonly record struct EffectApplied(Entity Subject, SimId Unit, EffectRef Effect, long Amount);

/// <summary>
/// A tick's <see cref="EffectApplied"/> by unit (decision 405). D5: stable, so one unit's keep the
/// order it fired them in, the same in every history, and a type's, all 0, the order they fired in,
/// since whatever aims at a type from a unit is fired sorted.
/// </summary>
internal readonly struct EffectAppliedBySimId : IEventKey<EffectApplied>
{
    /// <inheritdoc/>
    public ulong Of(in EffectApplied value) => (ulong)value.Unit.Value;
}

/// <summary>
/// The effects pass (decisions 248, 252, 270, 271 and 337 to 343), on the sim's thread after the
/// threshold passes and before the <c>while</c>s: each zone event of the tick, placements and
/// losses included (decision 339), then each declared event, runs the hooks its subject holds, in
/// their carriers' order (decision 270): a unit's template and own bits, a type's <c>shared</c>
/// blocks then its live traits. A unit's own bits are read made whole, as the while service makes
/// them later in the tick: each zone with what it includes, each change seen on its own (an exit
/// in the zone left, an enter in the zone entered), so a zone's own hooks fire on it; never on a
/// type, which reacts through its <c>shared</c> blocks (decision 343). Each effect draws from one
/// ChaCha8 block keyed by its seed, line, subject and tick (decision 340), and applies at its
/// scope: a unit's stat, or at a type where the stat lives (decision 338), its own or every unit
/// below once, the owner nearest it taking it instead of the units below that owner. A linked stat
/// asleep on a unit (decision 305) takes nothing. A named traits' <c>add</c> or <c>remove</c> is
/// noted in the pass's order and applied once the pass's last hook has run (decision 347): a unit's
/// effect bits and its own bits made whole, marked for the <c>while</c> service; a type's effect
/// and removed bits, its <c>Live</c> rebuilt by the types' side (decisions 346 and 348). A few
/// events a tick: no pass over the units unless an effect aims at a type. The zone events and each
/// declared event are read as published and those a hook answers kept (decision 405): a unit's own
/// keep their order, and if none aims at something shared nothing else can matter, since a hook on
/// the unit itself reads nothing of another unit, so nothing is sorted. If one does, the zone events
/// are sorted by <see cref="SimId"/> pass by pass, and a declared event by its subject's. Holds no
/// sim state: what it changes is the stats' own columns and the traits' bits, saved with them.
/// </summary>
internal sealed class EffectsSystem : ISystem
{
    private readonly World _world;
    private readonly HookTable _hooks;
    private readonly TraitBits _bits;
    private readonly WhileService _whiles;
    private readonly StatMarks _marks;
    private readonly StackCounts? _stacks; // decision 351: null when no effect adds a trait
    private readonly Companions _companions;
    private readonly TypeStats? _typeStats;
    private readonly IReadOnlyList<SimContent.GaugeInfo> _gauges;
    private readonly ulong _seed;
    private readonly Events<ZoneChanged> _zoneEvents;
    private readonly EventReader<ZoneChanged> _zones;
    private readonly EventReader<TemplateZoneChanged> _types;
    private readonly Events<EffectApplied> _applied;

    [NotSimState("a count for tests and benchmarks, never saved")]
    private readonly EventSortCount _sorts;

    // Its readers' places are keyed by its type (decision 162), as a game's system's are.
    private static readonly string SystemName = typeof(EffectsSystem).FullName!; // !: a concrete type's

    [NotSimState("fixed at setup")]
    private readonly IDeclared[] _declared;

    [NotSimState("fixed at setup")]
    private readonly Dictionary<Entity, Query> _units; // by stat a one-shot names: its holders, looked up only (D2)

    // By linked stat: the trait whose bit says a unit holds it (decision 305); looked up only (D2).
    [NotSimState("fixed at setup")]
    private readonly Dictionary<Entity, int> _heldBy;

    // S1: scratch only.
    [NotSimState("scratch")]
    private readonly ulong[] _words; // a subject's carriers

    [NotSimState("scratch")]
    private readonly ulong[] _template; // a unit's template bits

    [NotSimState("scratch")]
    private readonly ulong[] _own; // its own bits as stored

    [NotSimState("scratch")]
    private readonly ulong[] _view; // its own bits in the zone of the change

    [NotSimState("scratch")]
    private readonly ulong[] _holds;

    [NotSimState("scratch")]
    private readonly ulong[] _effects; // the traits effects gave it, or a type

    [NotSimState("scratch")]
    private readonly ulong[] _removed; // what effects took from a type's `shared` includes

    [NotSimState("scratch")]
    private readonly ulong[] _whole; // its view made whole

    // S1: the tick's traits' effects, noted in the pass's order and applied at its end (decision
    // 347): empty between ticks, grown once, never per tick.
    [NotSimState("scratch: empty between ticks")]
    private readonly List<(Entity Subject, SimId Unit, int Place, CompiledEffect Effect)> _noted = new(64);

    [NotSimState("scratch")]
    private readonly ulong[] _live;

    [NotSimState("scratch")]
    private readonly bool[] _below; // by companion place: a unit type reached by the current one-shot

    [NotSimState("scratch")]
    private readonly bool[] _owners; // by companion place: an owner below taking it, reached once

    [NotSimState("scratch")]
    private readonly uint[] _block = new uint[16];

    // S1: the tick's zone events a hook answers (decision 405), each pass's start among them:
    // meaningless between ticks, grown once, never per tick.
    [NotSimState("scratch")]
    private ZoneChanged[] _keptZones = new ZoneChanged[64];

    [NotSimState("scratch")]
    private readonly List<int> _keptPasses;

    [NotSimState("scratch")]
    private ZoneChanged[] _sortingZones = [];

    // S1: one declared kind's subjects a hook answers (decision 405), likewise.
    [NotSimState("scratch")]
    private Subject[] _keptSubjects = new Subject[16];

    [NotSimState("scratch: zero between ticks")]
    private int _keptSubjectCount;

    [NotSimState("scratch: false between ticks")]
    private bool _keptAimsAtShared;

    [NotSimState("scratch")]
    private Subject[] _sortingSubjects = [];

    // A declared event's subject as it's fired: its SimId, 0 for what the sim doesn't number.
    private readonly record struct Subject(Entity Entity, SimId Id);

    // D5: a tie, one subject twice or two with no SimId, keeps its game's order.
    private readonly struct SubjectBySimId : IEventKey<Subject>
    {
        public ulong Of(in Subject value) => (ulong)value.Id.Value;
    }

    public EffectsSystem(
        World world,
        HookTable hooks,
        TraitBits bits,
        WhileService whiles,
        StatMarks marks,
        StackCounts? stacks,
        Companions companions,
        TypeStats? typeStats,
        IReadOnlyList<SimContent.GaugeInfo> gauges,
        IReadOnlyList<SimContent.LinkedStat> linked,
        ulong seed,
        SimEvents events,
        IReadOnlyList<HookEventShape> declared
    )
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(whiles);
        ArgumentNullException.ThrowIfNull(marks);
        ArgumentNullException.ThrowIfNull(events);
        _world = world;
        _hooks = hooks;
        _bits = bits;
        _whiles = whiles;
        _marks = marks;
        _stacks = stacks;
        _companions = companions;
        _typeStats = typeStats;
        _gauges = gauges;
        _seed = seed;
        _zoneEvents = events.Of<ZoneChanged>();
        _zones = events.Reader<ZoneChanged>(SystemName);
        _types = events.Reader<TemplateZoneChanged>(SystemName);
        _applied = events.Of<EffectApplied>();
        _applied.ReservePasses(1);
        _sorts = events.Sorts;
        _keptPasses = new List<int>(gauges.Count * 2);
        var readers = new Readers(events);
        for (var e = 0; e < declared.Count; e++)
            declared[e].Accept(readers, e);
        _declared = [.. readers.Made];
        _heldBy = [];
        foreach (var stat in linked)
            _heldBy[stat.Stat] = stat.Trait;
        _units = [];
        foreach (var stat in hooks.TypeStats)
        {
            _units[stat] = world
                .Query()
                .With<StatValue>(stat, Access.ReadWrite) // 0
                .With<StatMin>(stat, Access.Read) // 1
                .With<StatMax>(stat, Access.Read) // 2
                .With<SimId>(Access.Read) // 3: units only, never a companion (decision 334)
                .With<OwnPrefab>(Access.Read) // 4: on the prefab
                .With(bits.Own, Access.Read) // 5: whether a linked stat is held
                .With(bits.Template, Access.Read) // 6: on the prefab
                .Build();
        }
        _words = new ulong[bits.Template.Words];
        _template = new ulong[bits.Template.Words];
        _own = new ulong[bits.Own.Words];
        _view = new ulong[bits.Own.Words];
        _holds = new ulong[bits.Holds.Words];
        _effects = new ulong[bits.Effects.Words];
        _removed = new ulong[companions.Removed.Words];
        _whole = new ulong[bits.Own.Words];
        _live = new ulong[companions.Live.Words];
        _below = new bool[hooks.Companions.Length];
        _owners = new bool[hooks.Companions.Length];
    }

    public void Run(in Tick tick)
    {
        var now = tick.Number;
        var published = _applied.End;
        var kept = KeepZones();
        foreach (ref readonly var change in _keptZones.AsSpan(0, kept))
        {
            // Decision 339: each side in its zone, the exit in the one left, the enter in the one
            // entered, whatever else the gauge did this tick (placed, then moved).
            var gauge = change.Gauge.Index;
            var zones = _gauges[gauge].ZoneTraits;
            if (!change.From.IsNone)
            {
                var from = zones[change.From.Index];
                Fire(change.Entity, change.Unit, new HookKey(HookKind.Exit, from), now, gauge, from);
            }
            if (!change.To.IsNone)
            {
                var to = zones[change.To.Index];
                Fire(change.Entity, change.Unit, new HookKey(HookKind.Enter, to), now, gauge, to);
            }
        }
        foreach (var change in _types.Read())
        {
            // A type's hooks only: its `shared` blocks' and its traits', never the zone's (decision 343).
            var zones = _gauges[change.Gauge.Index].ZoneTraits;
            if (!change.From.IsNone)
                FireType(change.Template, new HookKey(HookKind.Exit, zones[change.From.Index]), now);
            if (!change.To.IsNone)
                FireType(change.Template, new HookKey(HookKind.Enter, zones[change.To.Index]), now);
        }
        foreach (var declared in _declared)
            declared.Fire(this, now);
        Settle();
        _applied.EndPass(published);
    }

    // Decision 405: the zone events a hook answers, as published, each pass's in a run of its own;
    // when one aims at something shared, each run sorted by SimId, which is what a read of the stream
    // gives (passes in the order they ran). A unit changes zone once a pass, so its own events keep
    // their order either way. Returns how many.
    private int KeepZones()
    {
        var count = 0;
        var shared = false;
        _keptPasses.Clear();
        foreach (var pass in _zones.ReadPasses())
        {
            _keptPasses.Add(count);
            foreach (ref readonly var change in _zoneEvents.In(pass))
            {
                var zones = _gauges[change.Gauge.Index].ZoneTraits;
                var exit = Answering(HookKind.Exit, change.From, zones);
                var enter = Answering(HookKind.Enter, change.To, zones);
                if (exit is null && enter is null)
                    continue; // no hook answers it: most events
                shared |= exit?.AimsAtShared == true || enter?.AimsAtShared == true;
                if (count == _keptZones.Length)
                    Array.Resize(ref _keptZones, count * 2);
                _keptZones[count++] = change;
            }
        }
        if (!shared)
            return count;
        for (var p = 0; p < _keptPasses.Count; p++)
        {
            var start = _keptPasses[p];
            var end = p + 1 < _keptPasses.Count ? _keptPasses[p + 1] : count;
            if (end - start >= 2)
            {
                _sorts.Add(
                    EventSort.By<ZoneChanged, ZoneChangedBySimId>(
                        _keptZones.AsSpan(start, end - start),
                        ref _sortingZones
                    )
                );
            }
        }
        return count;
    }

    // The hooks answering one side of a zone change; null for none, or no zone on that side.
    private HookTable.HookSet? Answering(HookKind kind, ZoneRef zone, int[] zones) =>
        !zone.IsNone && _hooks.Events.TryGetValue(new HookKey(kind, zones[zone.Index]), out var set) ? set : null;

    // A declared event (decision 342) on its subject, noted when a hook may answer it: a type's
    // companion, or an entity holding traits; one gone, or holding none, has no hook to fire. A type
    // is always shared: what it does reaches every unit below it.
    private void KeepDeclared(Entity subject, int index)
    {
        if (!_hooks.Events.TryGetValue(new HookKey(HookKind.Declared, index), out var set))
            return;
        SimId id = default;
        if (_hooks.Places.ContainsKey(subject))
        {
            _keptAimsAtShared = true;
        }
        else if (_world.IsAlive(subject) && _world.HasWords(subject, _bits.Own))
        {
            _keptAimsAtShared |= set.AimsAtShared;
            id = _world.Has<SimId>(subject) ? _world.Get<SimId>(subject) : default;
        }
        else
        {
            return;
        }
        if (_keptSubjectCount == _keptSubjects.Length)
            Array.Resize(ref _keptSubjects, _keptSubjectCount * 2);
        _keptSubjects[_keptSubjectCount++] = new Subject(subject, id);
    }

    // Decision 405: one declared kind's subjects kept, by SimId when one aims at something shared, a
    // type's first, each answered by its own hooks, a type's or a unit's.
    private void FireKept(int index, long tick)
    {
        var kept = _keptSubjects.AsSpan(0, _keptSubjectCount);
        if (_keptAimsAtShared && kept.Length >= 2)
            _sorts.Add(EventSort.By<Subject, SubjectBySimId>(kept, ref _sortingSubjects));
        _keptSubjectCount = 0;
        _keptAimsAtShared = false;
        var key = new HookKey(HookKind.Declared, index);
        foreach (ref readonly var subject in kept)
        {
            if (_hooks.Places.ContainsKey(subject.Entity))
                FireType(subject.Entity, key, tick);
            else
                Fire(subject.Entity, subject.Id, key, tick);
        }
    }

    // A unit's hooks for the event: those its template and own bits carry (decision 270), in bit
    // order, its own made whole as the while service makes them only later in the tick (each zone
    // with what it includes, what its holding `while`s grant), `gauge` in `zone`'s trait for a
    // zone's event, as stored for -1.
    private void Fire(Entity unit, SimId id, HookKey key, long tick, int gauge = -1, int zone = -1)
    {
        if (!_hooks.Events.TryGetValue(key, out var set))
            return; // no hook answers it: most events
        _world.GetWords(unit, _bits.Template, _template);
        _world.GetWords(unit, _bits.Own, _own);
        _own.AsSpan().CopyTo(_view);
        if (gauge >= 0)
        {
            foreach (var trait in _gauges[gauge].ZoneTraits)
                TraitBits.Clear(_view, trait);
            TraitBits.Set(_view, zone);
        }
        Sources(unit);
        _whiles.Whole(_view, _holds, _effects, _whole);
        _template.AsSpan().CopyTo(_words);
        for (var w = 0; w < _whole.Length; w++)
            _words[w] |= _whole[w];
        var subject = (ulong)id.Value;
        for (var w = 0; w < _words.Length; w++)
        {
            for (var bits = _words[w] & set.Carriers[w]; bits != 0; bits &= bits - 1)
            {
                foreach (
                    var effect in set.ByCarrier[(w << 6) + System.Numerics.BitOperations.TrailingZeroCount(bits)] ?? []
                )
                {
                    Apply(effect, unit, id, subject, -1, tick);
                }
            }
        }
    }

    // A type's hooks for the event (decision 271): its `shared` blocks', then those of the named
    // traits it holds through `shared` (decision 331); never a zone's own, nor what it includes
    // (decision 343): a unit's, reaching each unit once.
    private void FireType(Entity companion, HookKey key, long tick)
    {
        if (!_hooks.Events.TryGetValue(key, out var set) || !_hooks.Places.TryGetValue(companion, out var place))
            return;
        var subject = _hooks.Subjects[place];
        foreach (var effect in set.ByCompanion[place] ?? [])
            Apply(effect, companion, default, subject, place, tick);
        _world.GetWords(companion, _companions.Live, _live);
        for (var w = 0; w < _live.Length; w++)
        {
            for (var bits = _live[w] & set.Carriers[w]; bits != 0; bits &= bits - 1)
            {
                foreach (
                    var effect in set.ByCarrier[(w << 6) + System.Numerics.BitOperations.TrailingZeroCount(bits)] ?? []
                )
                {
                    Apply(effect, companion, default, subject, place, tick);
                }
            }
        }
    }

    // A unit's `while`s holding and the traits effects gave it, the sources beside its zones its own
    // bits are made whole from; none for an entity holding traits without them.
    private void Sources(Entity unit)
    {
        if (_world.HasWords(unit, _bits.Holds))
            _world.GetWords(unit, _bits.Holds, _holds);
        else
            _holds.AsSpan().Clear();
        if (_world.HasWords(unit, _bits.Effects))
            _world.GetWords(unit, _bits.Effects, _effects);
        else
            _effects.AsSpan().Clear();
    }

    // One effect on its subject (`place` its companion's for a type, -1 for a unit): its draws, then
    // the stat at its scope, published when it reached a holder; a traits' effect noted, for the end
    // of the pass (decision 347).
    private void Apply(CompiledEffect effect, Entity subject, SimId id, ulong key, int place, long tick)
    {
        var draws = new Draws(_seed, effect.Line ^ (key * 0x9E3779B97F4A7C15UL), tick, _block);
        if (effect.Chance < 100 && !draws.Chance(effect.Chance))
            return;
        var amount = effect.Min == effect.Max ? effect.Min : draws.Range(effect.Min, effect.Max);
        var at = effect.Scope switch
        {
            WhileScope.ScopeKind.Self => place,
            WhileScope.ScopeKind.Type => place >= 0 ? place : TypeOf(subject),
            WhileScope.ScopeKind.Named => effect.Named,
            _ => Level(place >= 0 ? place : TypeOf(subject), effect.Section!), // !: a relative scope has its section
        };
        // At -1, a scope the subject's chain lacks (decision 241): nothing there.
        if (effect.Kind != EffectKind.Amount)
        {
            if (effect.Scope == WhileScope.ScopeKind.Self && place < 0)
                _noted.Add((subject, id, -1, effect));
            else if (at >= 0)
                _noted.Add((_hooks.Companions[at], default, at, effect));
            return;
        }
        var reached =
            effect.Scope == WhileScope.ScopeKind.Self && place < 0
                ? AddTo(subject, effect.Stat, amount, _template, _own)
                : at >= 0 && AddAt(at, effect.Stat, amount);
        if (reached)
            _applied.Publish(new EffectApplied(subject, id, new EffectRef(effect.Number), amount));
    }

    private int TypeOf(Entity unit) => _hooks.TypeOf.GetValueOrDefault(_world.Get<OwnPrefab>(unit).Prefab, -1);

    // Decision 347: the tick's traits' effects, in the pass's order, the later one winning at one
    // level (decision 250); each published as it's applied.
    private void Settle()
    {
        foreach (var (subject, id, place, effect) in _noted)
        {
            var add = effect.Kind == EffectKind.AddTraits;
            if (place >= 0)
            {
                // A type's own (decisions 346 and 348): the types' side rebuilds its Live this tick,
                // and its sums from its stacks (decision 351).
                for (var i = 0; i < effect.Traits.Length; i++)
                {
                    var trait = effect.Traits[i];
                    _world.GetWords(subject, _companions.Effects, _effects);
                    _world.GetWords(subject, _companions.Removed, _removed);
                    if (add)
                    {
                        TraitBits.Set(_effects, trait);
                        TraitBits.Clear(_removed, trait);
                    }
                    else
                    {
                        TraitBits.Clear(_effects, trait);
                        TraitBits.Set(_removed, trait);
                    }
                    _world.SetWords(subject, _companions.Effects, _effects);
                    _world.SetWords(subject, _companions.Removed, _removed);
                    if (add)
                        _ = Stack(subject, effect.Sources[i], trait);
                    else
                        _ = Unstack(subject, trait);
                }
            }
            else
            {
                if (!_world.IsAlive(subject) || !_world.HasWords(subject, _bits.Effects))
                    continue; // gone, or holding no traits: nothing to give
                Sources(subject);
                var stacked = false;
                for (var i = 0; i < effect.Traits.Length; i++)
                {
                    var trait = effect.Traits[i];
                    if (add)
                    {
                        TraitBits.Set(_effects, trait);
                        stacked |= Stack(subject, effect.Sources[i], trait);
                    }
                    else
                    {
                        TraitBits.Clear(_effects, trait); // only what effects gave a unit (decision 250)
                        stacked |= Unstack(subject, trait);
                    }
                }
                _world.SetWords(subject, _bits.Effects, _effects);
                // Its own bits whole from their sources now (decision 175), so the while service sees
                // what flipped this tick (decisions 216 and 252) and starts a linked stat (decision 305);
                // marked, its sums computed again with its stacks.
                _world.GetWords(subject, _bits.Own, _own);
                _whiles.Whole(_own, _holds, _effects, _whole);
                var flipped = !_whole.AsSpan().SequenceEqual(_own);
                if (flipped)
                    _world.SetWords(subject, _bits.Own, _whole);
                if (flipped || stacked)
                    Mark(subject);
            }
            _applied.Publish(new EffectApplied(subject, id, new EffectRef(effect.Number), 0));
        }
        _noted.Clear();
    }

    // Decisions 264, 350 and 354: one more stack from the line's source, unless the entity's own
    // stacks reach the trait's cap; what else holds it is the sums' to bound (decision 353), so a
    // stack is never lost when another source goes. True when it counted.
    private bool Stack(Entity subject, Entity source, int trait)
    {
        if (_stacks is not { } counts)
            return false;
        var cap = counts.Caps[trait];
        if (cap > 0 && counts.Of(subject, trait) >= cap)
            return false; // at its cap: the effect still gives it (decision 348), no stack more
        _world.Set(subject, source, new Stacks { Count = counts.From(subject, source) + 1 });
        return true;
    }

    // Decision 264: a `remove` takes every stack, each source's (decision 350). True when one had any.
    private bool Unstack(Entity subject, int trait)
    {
        if (_stacks is not { } counts)
            return false;
        var any = false;
        foreach (var source in counts.SourcesOf(trait))
        {
            if (!_world.Has<Stacks>(subject, source))
                continue;
            _world.Remove<Stacks>(subject, source);
            any = true;
        }
        return any;
    }

    // Marks a unit for the while service and the stats' second pass (decision 181), counted once;
    // one with no stat holds no mark, so the service visits every unit this tick instead.
    private void Mark(Entity unit)
    {
        if (!_world.Has<StatsDirty>(unit))
        {
            _whiles.VisitEvery();
            return;
        }
        if (_world.Get<StatsDirty>(unit).Value)
            return;
        _world.Set(unit, new StatsDirty { Value = true });
        _marks.Count++;
    }

    // The level of `section` in the chain of the companion at `place`; -1 for none.
    private int Level(int place, Type section)
    {
        if (place < 0)
            return -1;
        foreach (var level in _hooks.Chains[place])
        {
            if (_hooks.Sections[level] == section)
                return level;
        }
        return -1;
    }

    // An entity's own stat, kept within its limits: a unit's, `template` and `own` its bits as
    // stored; a type's own, both empty. False when it has none. Decision 305: a unit's linked stat
    // asleep takes nothing; awake is its trait stored now, never the view a hook reads, so a trait
    // coming with the event (a zone's include holding stats, once decision 154 allows it) starts its
    // stat later in the tick, at its start, the one-shot taking nothing.
    private bool AddTo(Entity entity, Entity stat, long amount, ReadOnlySpan<ulong> template, ReadOnlySpan<ulong> own)
    {
        if (!_world.Has<StatValue>(entity, stat))
            return false;
        if (
            !template.IsEmpty
            && _heldBy.TryGetValue(stat, out var trait)
            && !TraitBits.Test(template, trait)
            && !TraitBits.Test(own, trait)
        )
        {
            return false;
        }
        var value = _world.Get<StatValue>(entity, stat).Value;
        var next = Math.Clamp(
            value + amount,
            _world.Get<StatMin>(entity, stat).Value,
            _world.Get<StatMax>(entity, stat).Value
        );
        _world.Set(entity, stat, new StatValue { Value = (int)next });
        return true;
    }

    // Decision 338: at a type, its own stat when it holds it; else every unit below holding the
    // stat, once each, the owner nearest the type on the way down taking it instead of the units
    // below that owner (decision 332's rule). True when it reached one.
    private bool AddAt(int place, Entity stat, long amount)
    {
        if (_typeStats?.Owns(_world, place, stat) == true)
            return AddTo(_hooks.Companions[place], stat, amount, [], []);
        if (!_units.TryGetValue(stat, out var units))
            return false; // no one-shot names it: none here
        var any = false;
        foreach (var type in _hooks.UnitTypesBelow[place])
        {
            if (Owner(type, place, stat) is var owner and >= 0)
                _owners[owner] = true; // reached once, whatever the unit types below it
            else
                _below[type] = true;
        }
        foreach (var chunk in units)
        {
            if (!_hooks.TypeOf.TryGetValue(chunk.Shared<OwnPrefab>(4).Prefab, out var type) || !_below[type])
                continue;
            var values = chunk.Ints<StatValue>(0);
            var min = chunk.Ints<StatMin>(1);
            var max = chunk.Ints<StatMax>(2);
            var linked = _heldBy.TryGetValue(stat, out var trait) ? trait : -1;
            var asleep = linked >= 0 && !TraitBits.Test(chunk.SharedWords(6, _bits.Template), linked);
            var own = chunk.Words(5, _bits.Own);
            for (var i = 0; i < values.Length; i++)
            {
                if (asleep && !TraitBits.Test(own.Slice(i * _bits.Own.Words, _bits.Own.Words), linked))
                    continue; // decision 305: a linked stat asleep takes nothing
                values[i] = (int)Math.Clamp(values[i] + amount, min[i], max[i]);
                any = true;
            }
        }
        foreach (var type in _hooks.UnitTypesBelow[place])
            _below[type] = false;
        for (var level = 0; level < _owners.Length; level++) // D2: the companions' order
        {
            if (!_owners[level])
                continue;
            _owners[level] = false;
            any |= AddTo(_hooks.Companions[level], stat, amount, [], []);
        }
        return any;
    }

    // The level below `place` in `type`'s chain owning the stat now, the nearest `place` first
    // (decision 332's rule: a line acts on the next owner down); -1 for none.
    private int Owner(int type, int place, Entity stat)
    {
        if (_typeStats is null)
            return -1;
        var chain = _hooks.Chains[type];
        for (var k = Array.IndexOf(chain, place) - 1; k >= 0; k--)
        {
            if (_typeStats.Owns(_world, chain[k], stat))
                return chain[k];
        }
        return -1;
    }

    /// <summary>
    /// Lemire's method on one word (decision 340): its value in [0, <paramref name="range"/>), or
    /// false when the word is one of the few that would bias it and the next must be read.
    /// </summary>
    internal static bool Scaled(uint word, uint range, out uint value)
    {
        var m = (ulong)word * range;
        value = (uint)(m >> 32);
        var low = (uint)m;
        return low >= range || low >= unchecked(0u - range) % range;
    }

    /// <summary>A firing's draws (decision 340): the words of its blocks, read in order, each draw unbiased.</summary>
    private ref struct Draws
    {
        private const int Blocks = 4; // a firing's room: 64 words
        private readonly ulong _seed;
        private readonly ulong _stream;
        private readonly ulong _first;
        private readonly Span<uint> _words;
        private int _next;

        public Draws(ulong seed, ulong stream, long tick, Span<uint> words)
        {
            _seed = seed;
            _stream = stream;
            _first = (ulong)tick * Blocks;
            _words = words;
            _next = 0;
        }

        private uint Next()
        {
            if (_next % 16 == 0)
            {
                if (_next == Blocks * 16)
                    throw new InvalidOperationException("A firing drew past its blocks.");
                SimRandom.Block(_seed, _stream, _first + (ulong)(_next / 16), _words);
            }
            return _words[_next++ % 16];
        }

        // A value in [0, range) with no bias, a word refused now and then.
        private ulong Below(ulong range)
        {
            if (range <= 1)
                return 0;
            if (range > uint.MaxValue)
                return (((ulong)Next() << 32) | Next()) % range; // past 2^32 sim units: no stat's range
            uint value;
            while (!Scaled(Next(), (uint)range, out value)) { }
            return value;
        }

        public bool Chance(long percent) => percent >= 100 || (percent > 0 && (long)Below(100) < percent);

        public long Range(long min, long max) => min + (long)Below((ulong)(max - min) + 1);
    }

    // A declared event's reader (decision 342), made through the event's struct with no reflection.
    private interface IDeclared
    {
        void Fire(EffectsSystem system, long tick);
    }

    private sealed class Declared<T> : IDeclared
        where T : unmanaged, IHookEvent
    {
        private readonly EventReader<T> _reader;
        private readonly int _index;

        public Declared(EventReader<T> reader, int index)
        {
            _reader = reader;
            _index = index;
        }

        public void Fire(EffectsSystem system, long tick)
        {
            foreach (var happened in _reader.ReadAsPublished())
                system.KeepDeclared(happened.Subject, _index);
            system.FireKept(_index, tick);
        }
    }

    private sealed class Readers : IHookEventVisitor
    {
        private readonly SimEvents _events;

        public Readers(SimEvents events) => _events = events;

        public List<IDeclared> Made { get; } = [];

        public void Visit<T>(int index)
            where T : unmanaged, IHookEvent => Made.Add(new Declared<T>(_events.Reader<T>(SystemName), index));
    }
}
