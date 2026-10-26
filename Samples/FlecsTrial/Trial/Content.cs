using Flecs.NET.Core;
using Messy.Core.Defs;
using Messy.Core.Sim;

namespace Messy.FlecsTrial;

/// <summary>
/// GameDefs turned into Flecs: one entity per stat path, and a prefab chain
/// camp &lt;- family &lt;- faction &lt;- unit. Authored modifiers are summed into (Mod, stat) on each
/// prefab and shared with instances (Inherit); stats are (StatV, stat) on the unit prefab and copied
/// into each instance when it's created (the default, Override).
/// With <c>attach</c>, the entities already exist (a world loaded from Flecs JSON): they are only
/// looked up by name.
/// </summary>
public sealed class Content
{
    public Content(World world, GameDefs defs, bool attach = false)
    {
        World = world;
        Defs = defs;
        _attach = attach;
        Reflect(world);
        world.Component<Mod>().Add(Ecs.OnInstantiate, Ecs.Inherit);
        world.Component<WorksAt>().Add(Ecs.OnDeleteTarget, Ecs.Remove);

        // The stats and their starting values come from the current baker and StatBinding, read
        // back through an oracle world: one spawn per unit def.
        var oracle = new SimWorld(defs, 1);
        var templates = defs.Units.Select(u => oracle.Spawn(u)).ToList();
        foreach (var path in AllPaths(oracle, templates).OrderBy(p => p.ToString(), StringComparer.Ordinal))
        {
            var stat = Make($"stat.{path.Trait}.{path.Field}", false);
            Stats[path] = stat;
            StatsInOrder.Add(stat);
            PathOf[stat.Id] = path;
        }

        Camp = Make("camp", true);
        Families = defs.Families.Select(f => Host(Make($"family.{f.Key}", true), Camp, f)).ToArray();
        Factions = defs.Factions.Select(f => Host(Make($"faction.{f.Key}", true), Families[f.Family.Index], f)).ToArray();
        Units = new Entity[defs.Units.Count];
        for (var i = 0; i < defs.Units.Count; i++)
        {
            var def = defs.Units[i];
            var prefab = Host(Make($"unit.{def.Key}", true), Factions[def.Faction.Index], def);
            Units[i] = prefab;
            if (attach) continue;
            var template = templates[i];
            foreach (var id in template.StatIds)
            {
                var v = template.Stat(id)!;
                // Flecs 4.0.4's JSON writer prints long.MinValue as garbage it can't read back;
                // one above it is the same "no minimum" for the sim.
                var min = v.Min == long.MinValue ? long.MinValue + 1 : v.Min;
                prefab.Set(Stats[oracle.StatIds.PathOf(id)].Id,
                    new StatV { Raw = v.Raw, Min = min, Max = v.Max, Gauge = v.IsGauge ? (byte)1 : (byte)0 });
            }
            prefab.Set(new UnitRef { Index = (ushort)i });
        }

        // Needs decay, per unit def and stat, from the data.
        foreach (var def in defs.Units)
            if (def.Traits.Get<NeedsDef>() is { } needs)
                foreach (var need in needs.Items)
                    if (need.Decay is { } rate)
                        Decay[(def.Index, Stats[new StatPath("needs", need.Need)].Id)] = rate;
    }

    private readonly bool _attach;

    public World World { get; }
    public GameDefs Defs { get; }
    public Dictionary<StatPath, Entity> Stats { get; } = new();

    /// <summary>Stat entities sorted by path: the order checksums and saves use.</summary>
    public List<Entity> StatsInOrder { get; } = new();

    public Dictionary<ulong, StatPath> PathOf { get; } = new();
    public Dictionary<(ushort Unit, ulong Stat), RateDef> Decay { get; } = new();
    public Entity Camp { get; }
    public Entity[] Families { get; }
    public Entity[] Factions { get; }
    public Entity[] Units { get; }

    public Entity Spawn(ushort unit) => World.Entity().IsA(Units[unit]);

    /// <summary>The same rule as SimEntity.Effective: raw stacked with the modifiers of the IsA chain.</summary>
    public static long Effective(Entity e, Entity stat)
    {
        if (!e.Has<StatV>(stat.Id)) return 0;
        ref readonly var v = ref e.Get<StatV>(stat.Id);
        long flat = 0, percent = 0;
        for (var h = e; h.Id != 0; h = h.Target(Ecs.IsA))
        {
            if (!h.Owns<Mod>(stat.Id)) continue;
            ref readonly var m = ref h.Get<Mod>(stat.Id);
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
            host.Set(stat.Id, new Mod { Flat = flat, Percent = percent });
    }

    /// <summary>Member layout of every component with data, needed by Flecs JSON (de)serialization.</summary>
    public static void Reflect(World world)
    {
        world.Component<StatV>().Member<long>("Raw").Member<long>("Min").Member<long>("Max").Member<byte>("Gauge");
        world.Component<Mod>().Member<long>("Flat").Member<long>("Percent");
        world.Component<SimId>().Member<int>("Value");
        world.Component<UnitRef>().Member<ushort>("Index");
        world.Component<Pos>().Member<int>("X").Member<int>("Y");
        world.Component<Goal>().Member<int>("X").Member<int>("Y");
        world.Component<Food>().Member<int>("Nutrition");
        world.Component<Building>();
        world.Component<WorksAt>();
    }

    private Entity Make(string name, bool prefab)
    {
        if (_attach)
        {
            var found = World.Lookup(name);
            if (found.Id == 0) throw new InvalidOperationException($"`{name}` not found in the loaded world");
            return found;
        }
        return prefab ? World.Prefab(name) : World.Entity(name);
    }

    private Entity Host(Entity prefab, Entity parent, HostDef def)
    {
        if (_attach) return prefab;
        prefab.IsA(parent);
        if (def.Traits.Get<ModifiersDef>() is { } modifiers)
            foreach (var m in modifiers.Items)
                AddMod(prefab, StatFor(m.Stat), m.Flat, m.Percent);
        return prefab;
    }

    private Entity StatFor(StatPath path)
    {
        if (!Stats.TryGetValue(path, out var stat))
        {
            stat = Make($"stat.{path.Trait}.{path.Field}", false);
            Stats[path] = stat;
            PathOf[stat.Id] = path;
        }
        return stat;
    }

    private static IEnumerable<StatPath> AllPaths(SimWorld oracle, List<SimEntity> templates)
    {
        var paths = new HashSet<StatPath>();
        foreach (var t in templates)
        foreach (var id in t.StatIds)
            paths.Add(oracle.StatIds.PathOf(id));
        return paths;
    }
}
