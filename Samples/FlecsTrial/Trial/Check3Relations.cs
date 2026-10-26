using Flecs.NET.Core;
using Messy.Core.Defs;

namespace Messy.FlecsTrial;

/// <summary>
/// 3. Relations cleaned up on deletion: (WorksAt, building) disappears from workers when the
/// building goes, an observer sees every removal (so the sim can react: the worker goes idle), and
/// ChildOf deletes children with their parent. Also: deleting during a query, deferred.
/// </summary>
public static class Check3Relations
{
    public static Report Run(GameDefs defs)
    {
        var report = new Report("3. Relations and cleanup");
        using var world = World.Create();
        var content = new Content(world, defs);

        var removed = new List<int>();
        using var observer = world.Observer()
            .With<WorksAt>(Ecs.Wildcard)
            .Event(Ecs.OnRemove)
            .Each((Entity e) => removed.Add(e.Get<SimId>().Value));

        var forge = world.Entity("forge").Add<Building>();
        var mine = world.Entity("mine").Add<Building>();
        var aura = world.Entity().ChildOf(mine);
        var workers = new List<Entity>();
        for (var i = 0; i < 6; i++)
        {
            var w = content.Spawn((ushort)(i % defs.Units.Count)).Set(new SimId { Value = i + 1 });
            w.Add<WorksAt>(i < 3 ? forge.Id : mine.Id);
            workers.Add(w);
        }

        using var atForge = world.QueryBuilder().With<WorksAt>(forge.Id).Build();
        using var atMine = world.QueryBuilder().With<WorksAt>(mine.Id).Build();
        report.Expect(atForge.Count() == 3 && atMine.Count() == 3, "3 workers at each building");

        forge.Destruct();
        report.Expect(workers.Take(3).All(w => w.IsAlive() && !w.Has<WorksAt>(Ecs.Wildcard)),
            "forge deleted: its workers are alive and no longer work anywhere");
        report.Expect(removed.Order().SequenceEqual([1, 2, 3]), $"observer saw workers 1,2,3 leave (saw {string.Join(",", removed)})");

        workers[3].Destruct();
        report.Expect(atMine.Count() == 2, "a dead worker no longer counts at the mine");
        report.Expect(removed.Contains(4), "observer saw the dead worker's relation go");

        mine.Destruct();
        report.Expect(!aura.IsAlive(), "ChildOf: the mine's aura child is deleted with it");

        // Deleting while iterating must be deferred; Flecs applies it at the end.
        using var all = world.QueryBuilder().With<SimId>().Build();
        world.DeferBegin();
        all.Each((Entity e) => { if (e.Get<SimId>().Value % 2 == 0) e.Destruct(); });
        world.DeferEnd();
        report.Expect(all.Count() == 3, $"deferred deletes during a query applied after it (left {all.Count()})");

        report.Note($"observer removals seen in order: {string.Join(",", removed)}");
        return report;
    }
}
