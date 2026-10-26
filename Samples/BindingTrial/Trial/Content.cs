using Messy.Core.Defs;
using Messy.Core.Sim;
using Messy.Ecs;

namespace Messy.BindingTrial;

/// <summary>
/// GameDefs turned into Flecs through Messy.Ecs: one entity per stat path and a prefab chain
/// camp &lt;- family &lt;- faction &lt;- unit. Modifiers are (Mod, stat) pairs shared through IsA;
/// stats are (StatV, stat) pairs on unit prefabs, copied into each instance.
/// </summary>
public sealed class Content
{
    public Content(World world, GameDefs defs)
    {
        World = world;
        Defs = defs;
        world.Component<StatV>();
        world.Component<Mod>();
        world.Component<SimId>();
        world.Component<UnitRef>();
        world.Component<Pos>();
        world.Component<Goal>();
        world.Component<Food>();
        world.Tag<Building>();
        world.Tag<WorksAt>();
        world.Wrap(world.Id<Mod>()).Add(world.Pair(world.OnInstantiate, world.Inherit));
        world.Wrap(world.Id<WorksAt>()).Add(world.Pair(world.OnDeleteTarget, world.Remove));

        var oracle = new SimWorld(defs, 1);
        var templates = defs.Units.Select(u => oracle.Spawn(u)).ToList();
        var paths = templates.SelectMany(t => t.StatIds.Select(id => oracle.StatIds.PathOf(id)))
            .Distinct().OrderBy(p => p.ToString(), StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var stat = StatFor(path);
            StatsInOrder.Add(stat);
        }

        Camp = world.Prefab("camp");
        Families = defs.Families.Select(f => Host(world.Prefab($"family_{f.Key}"), Camp, f)).ToArray();
        Factions = defs.Factions.Select(f => Host(world.Prefab($"faction_{f.Key}"), Families[f.Family.Index], f)).ToArray();
        Units = new Entity[defs.Units.Count];
        for (var i = 0; i < defs.Units.Count; i++)
        {
            var def = defs.Units[i];
            var prefab = Host(world.Prefab($"unit_{def.Key}"), Factions[def.Faction.Index], def);
            var template = templates[i];
            foreach (var id in template.StatIds)
            {
                var v = template.Stat(id)!;
                prefab.Set(new StatV { Raw = v.Raw, Min = v.Min, Max = v.Max, Gauge = v.IsGauge ? (byte)1 : (byte)0 },
                    Stats[oracle.StatIds.PathOf(id)].Id);
            }
            prefab.Set(new UnitRef { Index = (ushort)i });
            Units[i] = prefab;
        }

        foreach (var def in defs.Units)
            if (def.Traits.Get<NeedsDef>() is { } needs)
                foreach (var need in needs.Items)
                    if (need.Decay is { } rate)
                        Decay[(def.Index, Stats[new StatPath("needs", need.Need)].Id)] = rate;
    }

    public World World { get; }
    public GameDefs Defs { get; }
    public Dictionary<StatPath, Entity> Stats { get; } = new();

    /// <summary>Instance stats sorted by path: the order checksums and saves use.</summary>
    public List<Entity> StatsInOrder { get; } = new();

    public Dictionary<ulong, StatPath> PathOf { get; } = new();
    public Dictionary<(ushort Unit, ulong Stat), RateDef> Decay { get; } = new();
    public Entity Camp { get; }
    public Entity[] Families { get; }
    public Entity[] Factions { get; }
    public Entity[] Units { get; }

    public Entity Spawn(ushort unit) => World.Entity().IsA(Units[unit]);

    /// <summary>The same rule as SimEntity.Effective: raw stacked with the modifiers of the IsA chain.</summary>
    public long Effective(Entity e, Entity stat)
    {
        if (!e.Has<StatV>(stat.Id)) return 0;
        var v = e.Get<StatV>(stat.Id);
        long flat = 0, percent = 0;
        for (var h = e; !h.IsNull; h = h.Target(World.IsA))
        {
            if (!h.Owns<Mod>(stat.Id)) continue;
            var m = h.Get<Mod>(stat.Id);
            flat += m.Flat;
            percent += m.Percent;
        }
        var result = Stacking.Apply(v.Raw, flat, percent);
        return v.Gauge == 1 ? Math.Clamp(result, v.Min, v.Max) : result;
    }

    /// <summary>Adds to a host's summed modifier on a stat: one write reaches every instance below.</summary>
    public static void AddMod(Entity host, Entity stat, long flat, long percent)
    {
        if (host.Owns<Mod>(stat.Id))
        {
            ref var m = ref host.GetMut<Mod>(stat.Id);
            m.Flat += flat;
            m.Percent += percent;
        }
        else
            host.Set(new Mod { Flat = flat, Percent = percent }, stat.Id);
    }

    private Entity Host(Entity prefab, Entity parent, HostDef def)
    {
        prefab.IsA(parent);
        if (def.Traits.Get<ModifiersDef>() is { } modifiers)
            foreach (var m in modifiers.Items)
                AddMod(prefab, StatFor(m.Stat), m.Flat, m.Percent);
        return prefab;
    }

    // No dots in names (Flecs reads them as path separators).
    private Entity StatFor(StatPath path)
    {
        if (Stats.TryGetValue(path, out var stat)) return stat;
        stat = World.Entity($"stat_{path.Trait}_{path.Field}");
        Stats[path] = stat;
        PathOf[stat.Id] = path;
        return stat;
    }
}
