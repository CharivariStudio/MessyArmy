using Messy.Authoring;
using Messy.Core.Defs;
using Messy.Core.Sim;
using Messy.Tests.Authoring;

namespace Messy.Tests.Sim;

/// <summary>Runs the shared machinery over the real Core/GD.yaml.</summary>
public class GameDataSimTests
{
    private static readonly Lazy<GameDefs> Defs = new(() =>
        Baker.Bake(File.ReadAllText(GameDataFileTests.GdYamlPath)).Defs!);

    private static SimWorld Populated(ulong seed)
    {
        var world = new SimWorld(Defs.Value, seed);
        foreach (var unit in world.Defs.Units)
            for (var i = 0; i < 3; i++)
                world.Spawn(unit);
        foreach (var building in world.Defs.Buildings) world.Spawn(building);
        foreach (var mapObject in world.Defs.MapObjects) world.Spawn(mapObject);
        return world;
    }

    [Fact]
    public void Every_definition_spawns_and_ticks()
    {
        var world = Populated(1);
        for (var i = 0; i < 200; i++) world.Step();
        Assert.Equal(200, world.Tick);
        Assert.Equal(0, world.Events.Dropped);
    }

    [Fact]
    public void The_same_seed_gives_the_same_world()
    {
        static string Snapshot(SimWorld world) => string.Join(";", world.Entities.SelectMany(e =>
            e.StatIds.OrderBy(s => s.Value).Select(s => $"{e.Id}:{s.Value}={e.Effective(s)}")));

        var a = Populated(99);
        var b = Populated(99);
        foreach (var world in new[] { a, b })
        {
            var units = world.Entities.Where(e => e.Kind == HostKind.Unit).ToList();
            for (var i = 0; i < 100; i++)
            {
                // Something that uses randomness: die events with random bone drops and faction modifiers.
                if (i % 10 == 0 && units.Count > 0)
                {
                    var unit = units[world.Random("test").Next(units.Count)];
                    world.Events.Raise(new EventKey(EventKind.Die), unit);
                }
                world.Step();
            }
        }
        Assert.Equal(Snapshot(a), Snapshot(b));
    }
}
