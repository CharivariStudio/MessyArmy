using Messy.Authoring;
using Messy.Core.Defs;
using Messy.Core.Sim;

namespace Messy.Tests.Sim;

/// <summary>A small data file that exercises the shared sim machinery, baked once.</summary>
internal static class SimTestData
{
    public const string Yaml = """
        sim: { ticks_per_second: 20 }
        start: { factions: [orc] }
        states:
          mood:
            stat: needs.happiness
            margin: 2
            levels: { furious: 0, neutral: 40, happy: 90 }
          hunger_level:
            stat: needs.hunger
            margin: 2
            levels: { starving: 0, fed: 50 }
            while:
              - when: { level: starving }
                grants:
                  modifiers: [ { stat: needs.happiness, flat: -20 } ]
        families:
          brute:
            name: Brute
            description: ""
            icon: ""
            color: "#A05A3C"
            traits:
              modifiers: [ { stat: combatant.attack, percent: 10 } ]
        factions:
          orc:
            name: Orc
            description: ""
            icon: ""
            color: "#8C3C3C"
            is: brute
            traits:
              on_die:
                - add: { stat: combatant.attack, flat: 1, scope: faction }
              on_faction_enter_happy:
                - add: { stat: needs.hunger, amount: -10, scope: faction }
          goblin: { name: Goblin, description: "", icon: "", color: "#5A8C3C", is: brute, traits: {} }
        units:
          orc:
            name: Orc
            description: ""
            icon: ""
            is: orc
            traits:
              combatant: { attack: 10 }
              needs:
                happiness: { start: 50 }
                hunger: { start: 100 }
              on_enter_starving:
                - leave: {}
                - add: { stat: needs.happiness, amount: 1, chance: 0 }
          goblin:
            name: Goblin
            description: ""
            icon: ""
            is: goblin
            traits:
              combatant: { attack: 10 }
              needs: { happiness: { start: 50 } }
        buildings:
          shrine:
            name: ""
            description: ""
            icon: ""
            faction: orc
            traits:
              while:
                - when: { level: happy, scope: faction }
                  scope: faction
                  grants:
                    modifiers: [ { stat: combatant.attack, flat: 5 } ]
        """;

    private static readonly Lazy<GameDefs> Baked = new(() =>
    {
        var result = Baker.Bake(Yaml);
        Assert.True(result.Defs is not null, string.Join("\n", result.Diagnostics.Errors));
        return result.Defs!;
    });

    public static GameDefs Defs => Baked.Value;

    public static SimWorld NewWorld(ulong seed = 1) => new(Defs, seed);

    public static SimEntity Spawn(this SimWorld world, string unit) => world.Spawn(world.Defs.Find<UnitDef>(unit)!);

    public static StatId Stat(this SimWorld world, string trait, string field) => world.StatIds[trait, field];

    public static long Get(this SimEntity entity, SimWorld world, string trait, string field) =>
        entity.Effective(world.StatIds[trait, field]);

    public static void SetRaw(this SimEntity entity, SimWorld world, string trait, string field, long value) =>
        entity.Stat(world.StatIds[trait, field])!.Set(value);

    public static ushort State(this SimWorld world, string key) => world.Defs.Find<StateDef>(key)!.Index;
}
