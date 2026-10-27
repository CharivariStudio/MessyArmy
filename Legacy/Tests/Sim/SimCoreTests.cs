using Messy.Core.Defs;
using Messy.Core.Sim;

namespace Messy.Tests.Sim;

public class SimRandomTests
{
    [Fact]
    public void The_same_seed_and_stream_give_the_same_numbers()
    {
        var a = new SimRandom(42, "director");
        var b = new SimRandom(42, "director");
        for (var i = 0; i < 100; i++) Assert.Equal(a.NextUInt(), b.NextUInt());
    }

    [Fact]
    public void Streams_are_independent()
    {
        var a = new SimRandom(42, "director");
        var b = new SimRandom(42, "effects");
        Assert.NotEqual(Enumerable.Range(0, 8).Select(_ => a.NextUInt()), Enumerable.Range(0, 8).Select(_ => b.NextUInt()));
    }

    [Fact]
    public void Range_is_inclusive_and_stays_in_bounds()
    {
        var random = new SimRandom(7, "test");
        var seen = new HashSet<long>();
        for (var i = 0; i < 1000; i++)
        {
            var v = random.Range(3, 6);
            Assert.InRange(v, 3, 6);
            seen.Add(v);
        }
        Assert.Equal(4, seen.Count);
    }

    [Fact]
    public void Chance_extremes()
    {
        var random = new SimRandom(7, "test");
        for (var i = 0; i < 100; i++)
        {
            Assert.False(random.Chance(0));
            Assert.True(random.Chance(100));
        }
    }
}

public class StackingTests
{
    [Theory]
    [InlineData(10, 0, 10, 11)]
    [InlineData(10, 1, 10, 12)] // 11 * 110 / 100 = 12.1, truncated
    [InlineData(10, 0, -150, 0)] // percent sum clamped to -100
    [InlineData(-7, 0, 50, -10)] // -10.5 truncates toward zero
    [InlineData(5000, -2000, 0, 3000)]
    public void Stacks_flat_then_percent(long value, long flat, long percent, long expected) =>
        Assert.Equal(expected, Stacking.Apply(value, flat, percent));
}

public class SimWorldTests
{
    [Fact]
    public void Start_factions_are_recruited()
    {
        var world = SimTestData.NewWorld();
        Assert.True(world.Factions.Single(f => f.Def.Key == "orc").Recruited);
        Assert.False(world.Factions.Single(f => f.Def.Key == "goblin").Recruited);
    }

    [Fact]
    public void Units_get_stats_from_their_def_and_modifiers_from_their_chain()
    {
        var world = SimTestData.NewWorld();
        var orc = world.Spawn("orc");
        Assert.Equal(11, orc.Get(world, "combatant", "attack")); // 10 + brute's 10 %
        Assert.Equal(5000, orc.Get(world, "needs", "happiness"));
        Assert.Equal(0, orc.Get(world, "mobile", "speed")); // a stat it doesn't have
    }

    [Fact]
    public void Gauges_stay_in_range()
    {
        var world = SimTestData.NewWorld();
        var orc = world.Spawn("orc");
        orc.SetRaw(world, "needs", "hunger", 50_000);
        Assert.Equal(10_000, orc.Get(world, "needs", "hunger"));
        orc.SetRaw(world, "needs", "hunger", -5);
        Assert.Equal(0, orc.Get(world, "needs", "hunger"));
    }

    [Fact]
    public void A_faction_modifier_from_an_event_reaches_present_and_future_units()
    {
        var world = SimTestData.NewWorld();
        var survivor = world.Spawn("orc");
        var dead = world.Spawn("orc");
        world.Events.Raise(new EventKey(EventKind.Die), dead);
        world.Remove(dead);
        world.Step();

        Assert.Equal(12, survivor.Get(world, "combatant", "attack")); // (10 + 1) * 110 %
        Assert.Equal(12, world.Spawn("orc").Get(world, "combatant", "attack"));
    }

    [Fact]
    public void Levels_use_the_margin_on_the_way_down()
    {
        var world = SimTestData.NewWorld();
        var orc = world.Spawn("orc");
        var hunger = world.State("hunger_level");
        world.Step();
        Assert.Equal((byte?)1, world.States.LevelOf(orc, hunger)); // fed

        void At(long value, int expected)
        {
            orc.SetRaw(world, "needs", "hunger", value);
            world.Step();
            Assert.Equal((byte?)expected, world.States.LevelOf(orc, hunger));
        }

        At(4850, 1); // under `fed` (5000) but within the margin (200): stays fed
        At(4700, 0); // starving
        At(4900, 0); // goes back up only at the bound
        At(5000, 1);
    }

    [Fact]
    public void Level_changes_raise_exit_then_enter()
    {
        var world = SimTestData.NewWorld();
        var orc = world.Spawn("orc");
        var events = new List<SimEvent>();
        world.Events.Listen((_, e) => events.Add(e));
        world.Step();
        orc.SetRaw(world, "needs", "hunger", 1000);
        world.Step();

        var mine = events.Where(e => e.Subject == orc && e.Key.Kind is EventKind.Enter or EventKind.Exit).ToList();
        Assert.Equal(2, mine.Count);
        Assert.Equal(EventKind.Exit, mine[0].Key.Kind);
        Assert.Equal("fed", world.Defs.Get(mine[0].Key.Level).Key);
        Assert.Equal("starving", world.Defs.Get(mine[1].Key.Level).Key);
    }

    [Fact]
    public void A_state_while_grants_mood_while_its_level_holds()
    {
        var world = SimTestData.NewWorld();
        var orc = world.Spawn("orc");
        orc.SetRaw(world, "needs", "hunger", 1000);
        world.Step(); // starving from the first update
        Assert.Equal(3000, orc.Get(world, "needs", "happiness")); // 5000 - 2000

        orc.SetRaw(world, "needs", "hunger", 9000);
        world.Step();
        Assert.Equal(5000, orc.Get(world, "needs", "happiness"));
    }

    [Fact]
    public void Faction_levels_average_their_units_and_fire_once_on_the_faction()
    {
        var world = SimTestData.NewWorld();
        var a = world.Spawn("orc");
        var b = world.Spawn("orc");
        world.Step();
        a.SetRaw(world, "needs", "happiness", 10_000);
        b.SetRaw(world, "needs", "happiness", 8_000); // average 9000: happy
        world.Step();

        var orc = world.Factions.Single(f => f.Def.Key == "orc");
        Assert.Equal((byte?)2, world.States.LevelOf(orc, world.State("mood")));
        // on_faction_enter_happy: -10 % hunger to each orc, once
        Assert.Equal(9000, a.Get(world, "needs", "hunger"));
        Assert.Equal(9000, b.Get(world, "needs", "hunger"));
    }

    [Fact]
    public void A_building_while_grants_to_its_owner_faction_while_it_is_happy()
    {
        var world = SimTestData.NewWorld();
        var orc = world.Spawn("orc");
        world.Spawn(world.Defs.Find<BuildingDef>("shrine")!);
        world.Step();
        Assert.Equal(11, orc.Get(world, "combatant", "attack"));

        orc.SetRaw(world, "needs", "happiness", 10_000);
        world.Step(); // faction becomes happy
        world.Step(); // the while sees it
        Assert.Equal(16, orc.Get(world, "combatant", "attack")); // (10 + 5) * 110 / 100 = 16.5, truncated

        orc.SetRaw(world, "needs", "happiness", 1_000);
        world.Step();
        world.Step();
        Assert.Equal(11, orc.Get(world, "combatant", "attack"));
        Assert.Equal(0, world.Whiles.ActiveGrants);
    }

    [Fact]
    public void Conditions_read_recruitment_chains_and_not()
    {
        var world = SimTestData.NewWorld();
        var orc = world.Spawn("orc");
        var brute = new ChainRef(DefKind.Family, world.Defs.Find<FamilyDef>("brute")!.Index);
        var goblinFaction = new Id<FactionDef>(world.Defs.Find<FactionDef>("goblin")!.Index);

        Assert.True(world.Conditions.Evaluate(new IsInChain([brute]), orc));
        Assert.False(world.Conditions.Evaluate(new Recruited([goblinFaction]), orc));
        Assert.True(world.Conditions.Evaluate(new Not(new Recruited([goblinFaction])), orc));
        world.Recruit(world.Faction(goblinFaction));
        Assert.True(world.Conditions.Evaluate(new Recruited([goblinFaction]), orc));
    }

    [Fact]
    public void Effects_without_a_handler_are_kept_and_chance_zero_never_runs()
    {
        var world = SimTestData.NewWorld();
        var orc = world.Spawn("orc");
        world.Step();
        orc.SetRaw(world, "needs", "hunger", 0);
        world.Step();

        var (effect, subject) = Assert.Single(world.Effects.Unhandled);
        Assert.IsType<RemoveTarget>(effect);
        Assert.Same(orc, subject);
        Assert.Equal(3000, orc.Get(world, "needs", "happiness")); // the chance-0 +1 % never ran; -20 % starving
    }
}
