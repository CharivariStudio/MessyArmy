using Loum.Authoring;
using Loum.Core;
using Messy.Game.Traits;

namespace Messy.Game.Systems;

/// <summary>
/// Where a need seen to goes for a unit (decision 513): the target it sees to the need at, a building restoring it, and
/// the spot it walks to there; none when there's none to go to. #326's PR 4 picks the best building; until then the
/// game has none, and a test gives one.
/// </summary>
internal delegate (SimId Target, Position Spot)? NeedTarget(SimId unit, Ref<TraitEntry> need);

/// <summary>
/// Messy's need layer (decision 513): when one of a unit's needs enters a zone, the unit checks it. A zone that
/// interrupts what the unit does, the player's order it holds on a layer under the need's (<c>interrupts: order</c>),
/// or its work or nothing at all (<c>interrupts: work</c>), each from where the need's zones say down, or where a trait
/// it holds moves it (<c>interrupts_at</c>), gives it an <see cref="ImproveNeedJob"/> above its task, which pauses under
/// it, and sends it to the need's target (<see cref="NeedTarget"/>) through <see cref="MovementSystem"/>; one need at a
/// time. A zone of that need that no longer interrupts what's under it completes the job, the task resuming and walking
/// its unit back. Added after the walk, which it sends units with. Using the building, and so raising the need, comes
/// with #326's PR 4.
/// </summary>
internal sealed class NeedsSystem : ISystem
{
    private readonly Assigning _assigning;
    private readonly SpawnSystem _spawning;
    private readonly MovementSystem _walking;

    // S1: a seam fixed at setup, pure (#326's PR 4 puts the building picked behind it); it holds no state of its own.
    private readonly NeedTarget _targets;
    private readonly EventReader<ZoneChanged>? _zones; // none when no need's zone interrupts anything
    private readonly int _needLayer; // decision 513: the improve_need job's layer, from its entry
    private readonly int _layers;

    [NotSimState("fixed at setup, by gauge: its need's named trait, none for a gauge nothing interrupts on")]
    private readonly Ref<TraitEntry>[] _needs;

    [NotSimState(
        "fixed at setup, by gauge and level: the highest zone that interrupts it as the need's zones say, -1 none"
    )]
    private readonly ZoneRef[] _from;

    [NotSimState(
        "fixed at setup, by gauge: each trait moving it, in the data's order of traits, the level and its zone"
    )]
    private readonly (Ref<TraitEntry> Trait, Interruption Level, ZoneRef Zone)[][] _moves;

    [NotSimState(
        "derived from the need jobs, filled from them on a sim's first tick (a load's too): each unit seeing to a need, its gauge; looked up only (D2)"
    )]
    private readonly Dictionary<long, int> _seeing = [];

    [NotSimState("whether _seeing was filled from the need jobs, on a sim's first tick")]
    private bool _filled;

    private readonly SeerQuery _seers;

    internal NeedsSystem(SystemSetup setup, MovementSystem walking, NeedTarget? targets = null)
    {
        _walking = walking;
        _targets = targets ?? NoTarget;
        _assigning = setup.Assigning();
        _assigning.Register<ImproveNeedJob>();
        _spawning = setup.SpawnSystem();
        _needLayer = _assigning.LayerOf<ImproveNeedJob>();
        _layers = _assigning.Layers;
        _seers = SeerQuery.Build(setup.World);
        var data = setup.Data;
        var gauges = data.Gauges;
        _needs = new Ref<TraitEntry>[gauges.Length];
        _from = new ZoneRef[gauges.Length * 2]; // none unless a zone says
        _moves = new (Ref<TraitEntry>, Interruption, ZoneRef)[gauges.Length][];
        var any = false;
        for (var gauge = 0; gauge < gauges.Length; gauge++)
        {
            var zones = data.Zones(gauges[gauge])!.Items; // !: a gauge's stat has zones
            for (var zone = 0; zone < zones.Length; zone++)
            {
                if (!data.TryFind<TraitEntry>(zones[zone].Name, out var trait))
                    continue;
                if (data.NamedTrait<InterruptData>(trait) is not { } interrupt)
                    continue;
                for (var level = Interruption.Work; level <= interrupt.Level; level++)
                    _from[Place(gauge, level)] = new ZoneRef(zone); // zones lowest first: the highest one written is where it starts
            }
            _moves[gauge] = [];
            if (!_from[Place(gauge, Interruption.Work)].IsNone)
            {
                any = true;
                _needs[gauge] = NeedOf(data, gauges[gauge]);
            }
        }
        foreach (var trait in data.Ids<TraitEntry>())
        {
            foreach (var (key, moved) in data.NamedTraitItems<InterruptsAtData>(trait))
            {
                var need = data.Key(key);
                var gauge = GaugeOf(data, need);
                if (gauge < 0)
                {
                    throw new InvalidOperationException(
                        $"`traits.{data.Key(trait)}.interrupts_at` moves `{need}`, which is no need: a named trait whose stat has zones (decision 513)."
                    );
                }
                _needs[gauge] = NeedOf(data, gauges[gauge]);
                any = true;
                foreach (
                    var (level, zone) in (ReadOnlySpan<(Interruption, Id<TraitEntry>?)>)
                        [(Interruption.Order, moved.Order), (Interruption.Work, moved.Work)]
                )
                {
                    if (zone is null)
                        continue;
                    var at = ZoneOf(data, gauges[gauge], data.Key(zone));
                    if (at.IsNone)
                    {
                        throw new InvalidOperationException(
                            $"`traits.{data.Key(trait)}.interrupts_at.{need}` names `{data.Key(zone)}`, which is no zone of `{need}` (decision 513)."
                        );
                    }
                    _moves[gauge] = [.. _moves[gauge], (trait.AsRef, level, at)];
                }
            }
        }
        if (any)
            _zones = setup.Events<ZoneChanged>();
    }

    /// <inheritdoc/>
    public void Run(in Tick tick)
    {
        if (_zones is null)
            return;
        if (!_filled)
        {
            Fill(); // a load's need jobs, or none
            _filled = true;
        }
        foreach (ref readonly var changed in _zones.Read())
        {
            var gauge = changed.Gauge.Index;
            if ((uint)gauge >= (uint)_needs.Length || _needs[gauge].IsNone || changed.Unit == default)
                continue;
            if (changed.To.IsNone)
                continue; // its need gone with its trait (decisions 282 and 305): nothing to see to
            if (!_spawning.IsAlive(changed.Unit) || _spawning.DespawnAsked(changed.Unit))
                continue; // gone since its zone changed, or going: nothing to see to
            Check(tick, changed.Unit, gauge, changed.To.Index);
        }
    }

    // A unit's need `gauge` entered `zone`: seen to when it interrupts what the unit does and it sees to none, its job
    // completed when it's the one it sees to and it no longer would.
    private void Check(in Tick tick, SimId unit, int gauge, int zone)
    {
        var level = Doing(unit);
        var interrupts = zone <= From(unit, gauge, level);
        if (_seeing.TryGetValue(unit.Value, out var seen))
        {
            if (!_assigning.Holds<ImproveNeedJob>(unit))
            {
                _seeing.Remove(unit.Value); // ended otherwise: the unit removed and its id never given again
            }
            else
            {
                if (seen == gauge && !interrupts)
                {
                    _assigning.Complete<ImproveNeedJob>(unit);
                    _seeing.Remove(unit.Value);
                }
                return; // one need at a time
            }
        }
        if (!interrupts || _targets(unit, _needs[gauge]) is not { } target)
            return;
        _assigning.Assign(unit, new ImproveNeedJob(target.Target, _needs[gauge]));
        _walking.Send(tick, unit, target.Spot);
        _seeing.Add(unit.Value, gauge);
    }

    // What the unit does, as a need's zones weigh it: the player's order, a job on a layer under the need's; else its
    // work, or nothing, which a need interrupts as it does work. Automatic work comes with #326's PR 5.
    private Interruption Doing(SimId unit)
    {
        for (var layer = _needLayer + 1; layer < _layers; layer++)
        {
            if (!_assigning.Of(unit, layer).IsNone)
                return Interruption.Order;
        }
        return Interruption.Work;
    }

    // The highest zone of `gauge` that interrupts `level` for this unit, -1 none: where the first trait it holds moving
    // it says, else the need's zones; an order interrupted from a zone interrupts work from there too.
    private int From(SimId unit, int gauge, Interruption level)
    {
        var order = (Moved(unit, gauge, Interruption.Order) ?? _from[Place(gauge, Interruption.Order)]).Index;
        if (level == Interruption.Order)
            return order;
        return Math.Max(order, (Moved(unit, gauge, Interruption.Work) ?? _from[Place(gauge, Interruption.Work)]).Index);
    }

    private ZoneRef? Moved(SimId unit, int gauge, Interruption level)
    {
        foreach (var (trait, moved, zone) in _moves[gauge])
        {
            if (moved == level && _spawning.Holds(unit, trait))
                return zone;
        }
        return null;
    }

    // The units seeing to a need, from their jobs: a load's, on its first tick.
    private void Fill()
    {
        foreach (var row in _seers)
        {
            for (var gauge = 0; gauge < _needs.Length; gauge++)
            {
                if (_needs[gauge] == row.ImproveNeedJob.Need)
                    _seeing[row.SimId.Value] = gauge;
            }
        }
    }

    private static int Place(int gauge, Interruption level) => (gauge * 2) + ((int)level - 1);

    private static (SimId, Position)? NoTarget(SimId unit, Ref<TraitEntry> need) => null;

    // The need a gauge is the stat of: its named trait, `sleep` of `sleep.value`.
    private static Ref<TraitEntry> NeedOf(GameData data, TraitKey<StatData> stat)
    {
        var key = data.Key(stat);
        return data.Find<TraitEntry>(key[..key.IndexOf('.', StringComparison.Ordinal)]).AsRef;
    }

    // The gauge of the need `need`, its named trait's stat with zones; -1 for none.
    private static int GaugeOf(GameData data, string need)
    {
        var gauges = data.Gauges;
        for (var gauge = 0; gauge < gauges.Length; gauge++)
        {
            var key = data.Key(gauges[gauge]);
            if (key.StartsWith(need, StringComparison.Ordinal) && key.Length > need.Length && key[need.Length] == '.')
                return gauge;
        }
        return -1;
    }

    // The zone named `name` of the gauge of `stat`, by its place, lowest first; none for none.
    private static ZoneRef ZoneOf(GameData data, TraitKey<StatData> stat, string name)
    {
        var zones = data.Zones(stat)!.Items; // !: a gauge's stat has zones
        for (var zone = 0; zone < zones.Length; zone++)
        {
            if (zones[zone].Name == name)
                return new ZoneRef(zone);
        }
        return default;
    }
}
