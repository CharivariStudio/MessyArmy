using System.Diagnostics;
using Flecs.NET.Core;
using Messy.Core.Defs;

namespace Messy.FlecsTrial;

/// <summary>
/// 1. Stats defined at runtime from GD.yaml: stat entities made from data, copied into instances by
/// the unit prefab, queried and changed per stat, plus a speed comparison with plain arrays.
/// </summary>
public static class Check1Stats
{
    public static Report Run(GameDefs defs)
    {
        var report = new Report("1. Runtime-defined stats");
        using var world = World.Create();
        var content = new Content(world, defs);
        report.Note($"{content.StatsInOrder.Count} stat entities from data: " +
                    string.Join(", ", content.StatsInOrder.Select(s => content.PathOf[s.Id].ToString())));

        const int perDef = 5;
        var instances = new List<(Entity E, UnitDef Def)>();
        foreach (var def in defs.Units)
            for (var i = 0; i < perDef; i++)
                instances.Add((content.Spawn(def.Index), def));

        // Each instance owns its own copy of every stat of its prefab.
        foreach (var (e, def) in instances)
        foreach (var stat in content.StatsInOrder)
        {
            var prefab = content.Units[def.Index];
            if (!prefab.Owns<StatV>(stat.Id)) continue;
            report.Expect(e.Owns<StatV>(stat.Id), $"{def.Key} instance owns {content.PathOf[stat.Id]}");
            report.Expect(e.Get<StatV>(stat.Id).Raw == prefab.Get<StatV>(stat.Id).Raw, "copied start value");
            report.Expect(!e.Owns<Mod>(stat.Id), "modifiers are shared, not copied");
        }

        // Changing one instance leaves the prefab and the others alone.
        var hunger = content.Stats.GetValueOrDefault(new StatPath("needs", "hunger"));
        if (hunger.Id != 0)
        {
            var (first, _) = instances.First(x => x.E.Owns<StatV>(hunger.Id));
            var (second, _) = instances.Where(x => x.E.Owns<StatV>(hunger.Id)).Skip(1).First();
            first.GetMut<StatV>(hunger.Id).Raw -= 1234;
            report.Expect(second.Get<StatV>(hunger.Id).Raw != first.Get<StatV>(hunger.Id).Raw,
                "per-instance state is independent");
            first.GetMut<StatV>(hunger.Id).Raw += 1234;
        }

        // A query per runtime stat: needs decay for 1000 ticks, compared with the arithmetic.
        var needStats = content.StatsInOrder.Where(s => content.PathOf[s.Id].IsNeed).ToList();
        var queries = needStats.Select(s => world.QueryBuilder<StatV>().TermAt(0).Second(s.Id).Build()).ToList();
        for (var q = 0; q < needStats.Count; q++)
        {
            var expected = instances.Count(x => content.Units[x.Def.Index].Owns<StatV>(needStats[q].Id));
            report.Expect(queries[q].Count() == expected,
                $"query on {content.PathOf[needStats[q].Id]} finds {expected} (got {queries[q].Count()})");
        }

        const int ticks = 1000;
        for (var tick = 1; tick <= ticks; tick++)
            for (var q = 0; q < needStats.Count; q++)
            {
                var stat = needStats[q].Id;
                queries[q].Each((Entity e, ref StatV v) =>
                {
                    if (content.Decay.TryGetValue((e.Get<UnitRef>().Index, stat), out var rate) && tick % rate.EveryTicks == 0)
                        v.Raw = Math.Clamp(v.Raw - rate.Amount, v.Min, v.Max);
                });
            }

        foreach (var (e, def) in instances)
        foreach (var stat in needStats)
        {
            if (!e.Owns<StatV>(stat.Id)) continue;
            var start = content.Units[def.Index].Get<StatV>(stat.Id);
            var want = content.Decay.TryGetValue((def.Index, stat.Id), out var r)
                ? Math.Clamp(start.Raw - r.Amount * (ticks / r.EveryTicks), start.Min, start.Max)
                : start.Raw;
            report.Expect(e.Get<StatV>(stat.Id).Raw == want, $"{def.Key} {content.PathOf[stat.Id]} after decay");
        }
        report.Note($"needs decay: {needStats.Count} need queries x {ticks} ticks over {instances.Count} units, values match");

        foreach (var q in queries) q.Dispose();
        Bench(defs, report);
        return report;
    }

    // Same work, two layouts: Flecs pair queries vs one long[] column per stat (own storage).
    private static void Bench(GameDefs defs, Report report)
    {
        const int count = 10_000, ticks = 200;
        using var world = World.Create();
        var content = new Content(world, defs);
        for (var i = 0; i < count; i++) content.Spawn((ushort)(i % defs.Units.Count));
        var needStats = content.StatsInOrder.Where(s => content.PathOf[s.Id].IsNeed).ToList();
        var queries = needStats.Select(s => world.QueryBuilder<StatV>().TermAt(0).Second(s.Id).Build()).ToList();

        var sw = Stopwatch.StartNew();
        for (var tick = 1; tick <= ticks; tick++)
            foreach (var q in queries)
                q.Each((ref StatV v) => v.Raw = Math.Clamp(v.Raw - 1, v.Min, v.Max));
        var flecs = sw.Elapsed.TotalMicroseconds / ticks;

        // Flecs' fastest path: one span per table instead of a callback per entity.
        sw.Restart();
        for (var tick = 1; tick <= ticks; tick++)
            foreach (var q in queries)
                q.Iter((Iter _, Span<StatV> span) =>
                {
                    for (var i = 0; i < span.Length; i++)
                        span[i].Raw = Math.Clamp(span[i].Raw - 1, span[i].Min, span[i].Max);
                });
        var flecsSpan = sw.Elapsed.TotalMicroseconds / ticks;

        var columns = needStats.Select(_ => new long[count]).ToArray();
        var has = needStats.Select(_ => new bool[count]).ToArray();
        for (var s = 0; s < needStats.Count; s++)
            for (var i = 0; i < count; i++)
            {
                has[s][i] = content.Units[i % defs.Units.Count].Owns<StatV>(needStats[s].Id);
                columns[s][i] = 10_000;
            }
        sw.Restart();
        for (var tick = 1; tick <= ticks; tick++)
            for (var s = 0; s < columns.Length; s++)
            {
                var column = columns[s];
                var present = has[s];
                for (var i = 0; i < column.Length; i++)
                    if (present[i]) column[i] = Math.Clamp(column[i] - 1, 0, 10_000);
            }
        var arrays = sw.Elapsed.TotalMicroseconds / ticks;

        report.Note($"speed, {count} units, every need stat once per tick: Flecs Each {flecs:F0} us/tick, " +
                    $"Flecs spans {flecsSpan:F0} us/tick, plain arrays {arrays:F0} us/tick");
        foreach (var q in queries) q.Dispose();
    }
}
