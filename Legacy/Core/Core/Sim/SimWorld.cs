using Messy.Core.Defs;

namespace Messy.Core.Sim;

/// <summary>A system run once per tick, in the order systems were added.</summary>
public interface ISimSystem
{
    void Update(SimWorld world);
}

/// <summary>
/// The whole simulation: hosts built from <see cref="GameDefs"/>, entities, and the shared
/// machinery (stats, events, effects, conditions, states, `while`). Single-threaded and
/// deterministic: same defs, seed and inputs give the same result on every platform.
/// The fixed-timestep accumulator lives in the engine or Runner; Core only knows <see cref="Step"/>.
/// </summary>
public sealed class SimWorld
{
    private readonly List<SimEntity> _entities = new();
    private readonly List<ISimSystem> _systems = new();
    private readonly Dictionary<string, SimRandom> _random = new();
    private readonly ulong _seed;
    private int _nextEntityId = 1;

    public SimWorld(GameDefs defs, ulong seed)
    {
        Defs = defs;
        _seed = seed;
        Camp = new CampHost();
        Families = defs.Families.Select(f => new FamilyHost(f, Camp)).ToList();
        Factions = defs.Factions.Select(f => new FactionHost(f, Families[f.Family.Index])).ToList();
        Categories = defs.Categories.Select(c => new CategoryHost(c)).ToList();
        Resources = defs.Resources.Select(r => new ResourceHost(r, Categories[r.Category.Index])).ToList();

        foreach (var host in new SimHost[] { Camp }.Concat(Families).Concat(Factions).Concat(Categories).Concat(Resources))
            AddAuthoredModifiers(host);

        Events = new EventQueue();
        Effects = new EffectRunner(this);
        Conditions = new ConditionEvaluator(this);
        States = new StateTracker(this);
        Whiles = new WhileSystem(this);

        foreach (var faction in defs.Start.Factions) Factions[faction.Index].Recruited = true;
    }

    public GameDefs Defs { get; }

    /// <summary>Ticks run so far.</summary>
    public long Tick { get; private set; }

    public int TicksPerSecond => Defs.Sim.TicksPerSecond;

    public StatRegistry StatIds { get; } = new();

    public CampHost Camp { get; }
    public IReadOnlyList<FamilyHost> Families { get; }
    public IReadOnlyList<FactionHost> Factions { get; }
    public IReadOnlyList<CategoryHost> Categories { get; }
    public IReadOnlyList<ResourceHost> Resources { get; }

    /// <summary>Living entities, in spawn order.</summary>
    public IReadOnlyList<SimEntity> Entities => _entities;

    public EventQueue Events { get; }
    public EffectRunner Effects { get; }
    public ConditionEvaluator Conditions { get; }
    public StateTracker States { get; }
    public WhileSystem Whiles { get; }

    /// <summary>Whether a host is in a slot, for `held` conditions. Set by the slots system.</summary>
    public Func<SimHost, bool> IsHeld { get; set; } = _ => false;

    /// <summary>A named random stream, created on first use from the world seed.</summary>
    public SimRandom Random(string stream)
    {
        if (!_random.TryGetValue(stream, out var random))
            _random[stream] = random = new SimRandom(_seed, stream);
        return random;
    }

    public void AddSystem(ISimSystem system) => _systems.Add(system);

    /// <summary>
    /// One tick: systems in order, then states (level events), then queued events and their
    /// effects, then `while` grants. A change made late in a tick is seen by the next one.
    /// </summary>
    public void Step()
    {
        Tick++;
        foreach (var system in _systems) system.Update(this);
        States.Update();
        Events.Drain(this);
        Whiles.Refresh();
    }

    // ---------------------------------------------------------------- entities

    public FactionHost Faction(Id<FactionDef> id) => Factions[id.Index];

    public void Recruit(FactionHost faction) => faction.Recruited = true;

    public SimEntity Spawn(UnitDef def)
    {
        var faction = Factions[def.Faction.Index];
        return Add(new SimEntity(_nextEntityId++, HostKind.Unit, def, faction, faction));
    }

    public SimEntity Spawn(BuildingDef def) =>
        Add(new SimEntity(_nextEntityId++, HostKind.Building, def, null,
            def.Faction is { } owner ? Factions[owner.Index] : null));

    public SimEntity Spawn(MapObjectDef def) =>
        Add(new SimEntity(_nextEntityId++, HostKind.MapObject, def, null, null));

    /// <summary>Takes an entity out of the world. Raise its `die` event first if it died.</summary>
    public void Remove(SimEntity entity)
    {
        if (!entity.Alive) return;
        entity.Alive = false;
        _entities.Remove(entity);
    }

    /// <summary>Living units of a faction, or of every recruited faction for the camp.</summary>
    public IEnumerable<SimEntity> UnitsOf(SimHost scope)
    {
        foreach (var e in _entities)
        {
            if (e.Kind != HostKind.Unit) continue;
            if (scope is CampHost ? e.Faction is { Recruited: true } : e.Faction == scope)
                yield return e;
        }
    }

    /// <summary>The host a `scope` names, seen from `subject`.</summary>
    public SimHost ScopeHost(SimHost subject, ScopeDef scope) => scope.Kind switch
    {
        ScopeKind.Faction => subject.Faction ?? subject,
        ScopeKind.Camp => Camp,
        ScopeKind.NamedFaction => Factions[scope.Faction],
        _ => subject,
    };

    private SimEntity Add(SimEntity entity)
    {
        StatBinding.Bind(entity, StatIds);
        AddAuthoredModifiers(entity);
        _entities.Add(entity);
        return entity;
    }

    private void AddAuthoredModifiers(SimHost host)
    {
        if (host.Authored.Get<ModifiersDef>() is not { } modifiers) return;
        foreach (var m in modifiers.Items)
            host.Modifiers.Add(new Modifier(StatIds[m.Stat], m.Flat, m.Percent,
                new ModifierSource(ModifierOrigin.Def, 0)));
    }
}

/// <summary>Creates an entity's stats from its own authored traits.</summary>
public static class StatBinding
{
    public const long NeedMax = 10_000;

    public static void Bind(SimEntity entity, StatRegistry ids)
    {
        foreach (var trait in entity.Authored.All)
        {
            switch (trait)
            {
                case DestructibleDef d:
                    entity.SetStat(ids["destructible", "health"], new StatValue(d.Health, true, 0, d.Health));
                    entity.SetStat(ids["destructible", "defense"], Attribute(d.Defense));
                    break;
                case CombatantDef c:
                    entity.SetStat(ids["combatant", "attack"], Attribute(c.Attack));
                    break;
                case MobileDef m:
                    entity.SetStat(ids["mobile", "speed"], Attribute(m.Speed));
                    break;
                case BuilderDef b:
                    entity.SetStat(ids["builder", "rate"], Attribute(b.Rate));
                    break;
                case HarvesterDef h:
                    entity.SetStat(ids["harvester", "rate"], Attribute(h.Rate));
                    break;
                case CarrierDef c:
                    entity.SetStat(ids["carrier", "weight"], Attribute(c.Weight));
                    break;
                case RespawnDef r:
                    entity.SetStat(ids["respawn", "max_deaths"], Attribute(r.MaxDeaths));
                    break;
                case NeedsDef needs:
                    foreach (var need in needs.Items)
                        entity.SetStat(ids["needs", need.Need], new StatValue(need.Start, true, 0, NeedMax));
                    break;
                case StorageDef s:
                    if (s.Capacity is { } capacity) entity.SetStat(ids["storage", "capacity"], Attribute(capacity));
                    if (s.GrowsTicks is { } grows) entity.SetStat(ids["storage", "grows"], Attribute(grows));
                    break;
            }
        }
    }

    private static StatValue Attribute(long value) => new(value, false, long.MinValue, long.MaxValue);
}
