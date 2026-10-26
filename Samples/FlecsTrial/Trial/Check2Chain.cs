using Flecs.NET.Core;
using Messy.Core.Defs;
using Messy.Core.Sim;

namespace Messy.FlecsTrial;

/// <summary>
/// 2. The IsA chain with our stacking rule: every effective stat of every instance must equal what
/// the current SimWorld computes, before and after modifiers change at faction, family and
/// instance level.
/// </summary>
public static class Check2Chain
{
    public static Report Run(GameDefs defs)
    {
        var report = new Report("2. IsA chain + Stacking.Apply");
        using var world = World.Create();
        var content = new Content(world, defs);
        var oracle = new SimWorld(defs, 1);

        var pairs = new List<(Entity Flecs, SimEntity Oracle)>();
        foreach (var def in defs.Units)
            for (var i = 0; i < 3; i++)
                pairs.Add((content.Spawn(def.Index), oracle.Spawn(def)));

        var compared = Compare(content, oracle, pairs, report, "authored modifiers");

        // A faction-wide change: one write on the faction prefab, every unit below sees it.
        var attack = new StatPath("combatant", "attack");
        var speed = new StatPath("mobile", "speed");
        var stat = content.Stats.ContainsKey(attack) ? attack : content.PathOf[content.StatsInOrder[0].Id];
        var faction = defs.Units[0].Faction;
        Content.AddMod(content.Factions[faction.Index], content.Stats[stat], 3, 20);
        oracle.Faction(faction).Modifiers.Add(new Modifier(oracle.StatIds[stat], 3, 20,
            new ModifierSource(ModifierOrigin.Effect, 1)));
        compared += Compare(content, oracle, pairs, report, "faction modifier");

        // A family malus below -100% (clamped by the rule) and one instance's own modifier.
        var family = defs.Factions[faction.Index].Family;
        var other = content.Stats.ContainsKey(speed) ? speed : stat;
        Content.AddMod(content.Families[family.Index], content.Stats[other], -1, -150);
        oracle.Families[family.Index].Modifiers.Add(new Modifier(oracle.StatIds[other], -1, -150,
            new ModifierSource(ModifierOrigin.Effect, 2)));
        Content.AddMod(pairs[0].Flecs, content.Stats[stat], 7, 0);
        pairs[0].Oracle.Modifiers.Add(new Modifier(oracle.StatIds[stat], 7, 0, new ModifierSource(ModifierOrigin.Effect, 3)));
        compared += Compare(content, oracle, pairs, report, "family and instance modifiers");

        // An instance created after the faction change gets it too.
        pairs.Add((content.Spawn(defs.Units[0].Index), oracle.Spawn(defs.Units[0])));
        compared += Compare(content, oracle, pairs, report, "unit spawned later");

        report.Note($"{compared} effective values compared with SimWorld; faction change = 1 write on the prefab");
        return report;
    }

    private static int Compare(Content content, SimWorld oracle, List<(Entity Flecs, SimEntity Oracle)> pairs,
        Report report, string step)
    {
        var count = 0;
        foreach (var (e, o) in pairs)
        foreach (var id in o.StatIds)
        {
            var path = oracle.StatIds.PathOf(id);
            var flecs = Content.Effective(e, content.Stats[path]);
            var expected = o.Effective(id);
            report.Expect(flecs == expected, $"{step}: {o} {path} Flecs {flecs} vs SimWorld {expected}");
            count++;
        }
        return count;
    }
}
