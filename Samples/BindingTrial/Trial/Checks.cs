using System.Diagnostics;
using Messy.Core.Defs;
using Messy.Core.Sim;
using Messy.Ecs;

namespace Messy.BindingTrial;

public static class Checks
{
    // 1. Stats defined at runtime from GD.yaml, owned by instances, decayed through span queries.
    public static Report Stats(GameDefs defs)
    {
        var report = new Report("1. Runtime-defined stats");
        using var world = new World();
        var content = new Content(world, defs);
        report.Note($"{content.StatsInOrder.Count} stat entities from data");

        var instances = new List<(Entity E, UnitDef Def)>();
        foreach (var def in defs.Units)
            for (var i = 0; i < 5; i++)
                instances.Add((content.Spawn(def.Index), def));

        foreach (var (e, def) in instances)
        foreach (var stat in content.StatsInOrder)
        {
            var prefab = content.Units[def.Index];
            if (!prefab.Owns<StatV>(stat.Id)) continue;
            report.Expect(e.Owns<StatV>(stat.Id), $"{def.Key} instance owns {content.PathOf[stat.Id]}");
            report.Expect(e.Get<StatV>(stat.Id).Raw == prefab.Get<StatV>(stat.Id).Raw, "copied start value");
            report.Expect(!e.Owns<Mod>(stat.Id), "modifiers are shared, not copied");
        }

        var hunger = content.Stats[new StatPath("needs", "hunger")];
        var hungry = instances.Where(x => x.E.Owns<StatV>(hunger.Id)).Select(x => x.E).ToList();
        hungry[0].GetMut<StatV>(hunger.Id).Raw -= 1234;
        report.Expect(hungry[1].Get<StatV>(hunger.Id).Raw != hungry[0].Get<StatV>(hunger.Id).Raw, "per-instance state is independent");
        hungry[0].GetMut<StatV>(hunger.Id).Raw += 1234;

        var needs = content.StatsInOrder.Where(s => content.PathOf[s.Id].IsNeed).ToList();
        var queries = needs.Select(s => world.Query(world.Pair<StatV>(s.Id), world.Id<UnitRef>())).ToList();
        for (var q = 0; q < needs.Count; q++)
        {
            var expected = instances.Count(x => content.Units[x.Def.Index].Owns<StatV>(needs[q].Id));
            report.Expect(queries[q].Count() == expected, $"query on {content.PathOf[needs[q].Id]} finds {expected}");
        }

        const int ticks = 1000;
        for (var tick = 1; tick <= ticks; tick++)
            for (var q = 0; q < needs.Count; q++)
                Decay(content, queries[q], needs[q].Id, tick);

        foreach (var (e, def) in instances)
        foreach (var stat in needs)
        {
            if (!e.Owns<StatV>(stat.Id)) continue;
            var start = content.Units[def.Index].Get<StatV>(stat.Id);
            var want = content.Decay.TryGetValue((def.Index, stat.Id), out var r)
                ? Math.Clamp(start.Raw - r.Amount * (ticks / r.EveryTicks), start.Min, start.Max)
                : start.Raw;
            report.Expect(e.Get<StatV>(stat.Id).Raw == want, $"{def.Key} {content.PathOf[stat.Id]} after decay");
        }
        report.Note("needs decay over 1000 ticks through span queries matches the arithmetic");
        foreach (var q in queries) q.Dispose();

        Bench(defs, report);
        return report;
    }

    public static void Decay(Content content, Query query, ulong stat, long tick)
    {
        foreach (var chunk in query)
        {
            var v = chunk.Field<StatV>(0);
            var unit = chunk.Field<UnitRef>(1);
            for (var i = 0; i < chunk.Count; i++)
                if (content.Decay.TryGetValue((unit[i].Index, stat), out var rate) && tick % rate.EveryTicks == 0)
                    v[i].Raw = Math.Clamp(v[i].Raw - rate.Amount, v[i].Min, v[i].Max);
        }
    }

    private static void Bench(GameDefs defs, Report report)
    {
        const int count = 10_000, ticks = 200;
        using var world = new World();
        var content = new Content(world, defs);
        for (var i = 0; i < count; i++) content.Spawn((ushort)(i % defs.Units.Count));
        var needs = content.StatsInOrder.Where(s => content.PathOf[s.Id].IsNeed).ToList();
        var queries = needs.Select(s => world.Query(world.Pair<StatV>(s.Id))).ToList();

        var sw = Stopwatch.StartNew();
        for (var t = 0; t < ticks; t++)
            foreach (var q in queries)
            foreach (var chunk in q)
            {
                var v = chunk.Field<StatV>(0);
                for (var i = 0; i < v.Length; i++) v[i].Raw = Math.Clamp(v[i].Raw - 1, v[i].Min, v[i].Max);
            }
        report.Note($"speed, {count} units, every need once per tick, spans from our binding: " +
                    $"{sw.Elapsed.TotalMicroseconds / ticks:F0} us/tick");
        foreach (var q in queries) q.Dispose();
    }

    // 2. The IsA chain with the stacking rule, compared with SimWorld.
    public static Report Chain(GameDefs defs)
    {
        var report = new Report("2. IsA chain + Stacking.Apply");
        using var world = new World();
        var content = new Content(world, defs);
        var oracle = new SimWorld(defs, 1);
        var pairs = new List<(Entity Flecs, SimEntity Oracle)>();
        foreach (var def in defs.Units)
            for (var i = 0; i < 3; i++)
                pairs.Add((content.Spawn(def.Index), oracle.Spawn(def)));

        var compared = Compare(content, oracle, pairs, report, "authored modifiers");
        var attack = new StatPath("combatant", "attack");
        var speed = new StatPath("mobile", "speed");
        var faction = defs.Units[0].Faction;
        Content.AddMod(content.Factions[faction.Index], content.Stats[attack], 3, 20);
        oracle.Faction(faction).Modifiers.Add(new Modifier(oracle.StatIds[attack], 3, 20, new ModifierSource(ModifierOrigin.Effect, 1)));
        compared += Compare(content, oracle, pairs, report, "faction modifier");

        var family = defs.Factions[faction.Index].Family;
        Content.AddMod(content.Families[family.Index], content.Stats[speed], -1, -150);
        oracle.Families[family.Index].Modifiers.Add(new Modifier(oracle.StatIds[speed], -1, -150, new ModifierSource(ModifierOrigin.Effect, 2)));
        Content.AddMod(pairs[0].Flecs, content.Stats[attack], 7, 0);
        pairs[0].Oracle.Modifiers.Add(new Modifier(oracle.StatIds[attack], 7, 0, new ModifierSource(ModifierOrigin.Effect, 3)));
        compared += Compare(content, oracle, pairs, report, "family and instance modifiers");

        pairs.Add((content.Spawn(defs.Units[0].Index), oracle.Spawn(defs.Units[0])));
        compared += Compare(content, oracle, pairs, report, "unit spawned later");
        report.Note($"{compared} effective values compared with SimWorld");
        return report;
    }

    private static int Compare(Content content, SimWorld oracle, List<(Entity Flecs, SimEntity Oracle)> pairs, Report report, string step)
    {
        var count = 0;
        foreach (var (e, o) in pairs)
        foreach (var id in o.StatIds)
        {
            var path = oracle.StatIds.PathOf(id);
            var got = content.Effective(e, content.Stats[path]);
            report.Expect(got == o.Effective(id), $"{step}: {o} {path} {got} vs {o.Effective(id)}");
            count++;
        }
        return count;
    }

    // 3. Relations cleaned up natively, with no callback into C#.
    public static Report Relations(GameDefs defs)
    {
        var report = new Report("3. Relations and cleanup (no callbacks)");
        using var world = new World();
        var content = new Content(world, defs);
        var worksAt = world.Id<WorksAt>();
        var forge = world.Entity("forge").Add<Building>();
        var mine = world.Entity("mine").Add<Building>();
        var aura = world.Entity().ChildOf(mine);
        var workers = new List<Entity>();
        for (var i = 0; i < 6; i++)
        {
            var w = content.Spawn((ushort)(i % defs.Units.Count)).Set(new SimId { Value = i + 1 });
            w.Add(world.Pair(worksAt, i < 3 ? forge.Id : mine.Id));
            workers.Add(w);
        }
        using var atForge = world.Query(world.Pair(worksAt, forge.Id));
        using var atMine = world.Query(world.Pair(worksAt, mine.Id));
        report.Expect(atForge.Count() == 3 && atMine.Count() == 3, "3 workers at each building");

        forge.Destruct();
        report.Expect(workers.Take(3).All(w => w.IsAlive && !w.Has(world.Pair(worksAt, world.Wildcard))),
            "forge deleted: its workers are alive and no longer work anywhere");
        workers[3].Destruct();
        report.Expect(atMine.Count() == 2, "a dead worker no longer counts at the mine");
        mine.Destruct();
        report.Expect(!aura.IsAlive, "ChildOf: the mine's aura child is deleted with it");

        using var all = world.Query(world.Id<SimId>());
        world.DeferBegin();
        foreach (var chunk in all)
        {
            var ids = chunk.Field<SimId>(0);
            for (var i = 0; i < chunk.Count; i++)
                if (ids[i].Value % 2 == 0) chunk.Entity(i).Destruct();
        }
        world.DeferEnd();
        report.Expect(all.Count() == 3, $"deferred deletes during a query applied after it (left {all.Count()})");
        report.Note("cleanup runs natively (OnDeleteTarget, ChildOf); nothing calls back into C#");
        return report;
    }

    // 4. Save, load, checksum, on the shared sim with a C++ kernel for movement.
    private const ulong Seed = 20261026;
    private const int Half = 500, Full = 1000;

    public static ulong Checksum { get; private set; }

    public static Report SaveLoad(GameDefs defs)
    {
        var report = new Report("4. Save / load / checksum (movement in a C++ kernel)");
        var reference = Straight(defs, false);
        Checksum = reference;
        report.Expect(reference == Straight(defs, false), "two uninterrupted runs give the same checksum");
        report.Expect(reference == 0xFE177CCBAF40B02DUL, $"same checksum as the C# and C++ trials ({reference:X16} vs FE177CCBAF40B02D)");
        report.Note($"reference checksum after {Full} ticks: {reference:X16}");

        foreach (var reverse in new[] { false, true })
        {
            using var first = TrialSim.New(defs, Seed);
            for (var i = 0; i < Half; i++) first.Step();
            var before = first.Checksum();
            var orderBefore = first.IterationOrder(8);
            var data = first.Save();
            using var loaded = TrialSim.Load(defs, data, reverse);
            report.Expect(loaded.Checksum() == before, $"own save{(reverse ? ", reversed" : "")}: same checksum right after load");
            var orderAfter = loaded.IterationOrder(8);
            for (var i = Half; i < Full; i++) loaded.Step();
            report.Expect(loaded.Checksum() == reference, $"own save{(reverse ? ", reversed" : "")}: tick {Full} matches the reference");
            report.Note($"own save{(reverse ? ", reversed" : "")}: {data.Length} bytes; iteration order before {orderBefore} / after {orderAfter}");
        }

        var sensitive = Straight(defs, true);
        using (var first = TrialSim.New(defs, Seed, orderSensitive: true))
        {
            for (var i = 0; i < Half; i++) first.Step();
            using var loaded = TrialSim.Load(defs, first.Save(), reverse: true, orderSensitive: true);
            for (var i = Half; i < Full; i++) loaded.Step();
            report.Note(loaded.Checksum() == sensitive
                ? "trap: draws in Flecs order still matched after a reversed load (layout happened to agree)"
                : "trap confirmed: with draws in Flecs order, a reversed load diverges");
        }
        return report;
    }

    private static ulong Straight(GameDefs defs, bool orderSensitive)
    {
        using var sim = TrialSim.New(defs, Seed, orderSensitive);
        for (var i = 0; i < Full; i++) sim.Step();
        return sim.Checksum();
    }
}
