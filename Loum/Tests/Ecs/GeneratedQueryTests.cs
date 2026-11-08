using Loum.Ecs;

namespace Loum.Tests.Ecs;

// Queries of the test assembly, over the components of GeneratedComponentsTests.cs: Loum.Generators
// writes their Build, loop and typed chunk (decisions 46 to 48).

[Write<Hunger>("$need"), Read<HungerLimits>("$need")]
public readonly partial struct NeedsQuery;

[Read<Hunger>("food")]
public readonly partial struct FoodQuery;

[Read<Speed>, Read<Facing>(Optional = true)]
public readonly partial struct MovingQuery;

[Read<Speed>, With<Asleep>]
public readonly partial struct SleepersQuery;

[Read<Speed>, Without<Asleep>]
public readonly partial struct AwakeQuery;

[Read<Hunger>("food", Name = "Food"), Read<Hunger>("drink", Name = "Drink")]
public readonly partial struct MealQuery;

[Read<Speed>, Read<FactionMorale>(Optional = true)]
public readonly partial struct MoraleQuery;

[Read<Hunger>("food"), Without<Hunger>("drink")]
public readonly partial struct FedNotWateredQuery;

[Write<Hunger>("$need"), Read<HungerLimits>("$need", Optional = true)]
public readonly partial struct MaybeLimitedQuery;

[Read<Hunger>("food"), Read<HungerLimits>("food")]
public readonly partial struct FoodWithLimitsQuery;

[Write<StatQ>]
internal readonly partial struct RatesQuery; // the engine's: only it marks a [Derived] (LOUM1006)

/// <summary>Generated queries on real worlds: each term gives the chunk what its kind says.</summary>
public class GeneratedQueryTests
{
    private static World NewWorld()
    {
        var world = new World();
        Loum.Tests.LoumComponents.Register(world);
        return world;
    }

    [Fact]
    public void A_derived_component_is_written_through_its_span_as_a_state_is()
    {
        using var world = new World();
        Loum.LoumComponents.Register(world);
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, new StatQ { Value = 3 });
        var unit = world.Spawn(goblin);
        var rates = RatesQuery.Build(world);

        foreach (var chunk in rates)
        {
            foreach (ref var rate in chunk.StatQ)
                rate.Value += 4;
        }

        Assert.Equal(7, world.Get<StatQ>(unit).Value);
        Assert.Equal(3, world.Get<StatQ>(goblin).Value); // its own copy
    }

    [Fact]
    public void A_variable_gives_one_chunk_per_target_with_its_values_and_shared_limits()
    {
        using var world = NewWorld();
        var hunger = world.CreateEntity();
        var thirst = world.CreateEntity();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, hunger, new HungerLimits { Max = 1_000 });
        world.Set(goblin, thirst, new HungerLimits { Max = 2_000 });
        world.Set(goblin, hunger, new Hunger { Value = 10 });
        world.Set(goblin, thirst, new Hunger { Value = 20 });
        Span<Entity> goblins = stackalloc Entity[3];
        world.Spawn(goblin, goblins);
        var needs = NeedsQuery.Build(world);

        var seen = new Dictionary<Entity, long>();
        foreach (var chunk in needs)
        {
            foreach (ref var value in chunk.Hunger)
                value.Value += chunk.HungerLimits.Max; // written in place
            seen[chunk.Need] = chunk.Count;
        }

        Assert.Equal(new Dictionary<Entity, long> { [hunger] = 3, [thirst] = 3 }, seen);
        Assert.Equal(1_010, world.Get<Hunger>(goblins[0], hunger).Value);
        Assert.Equal(2_020, world.Get<Hunger>(goblins[2], thirst).Value);
    }

    [Fact]
    public void A_fixed_target_is_given_to_Build()
    {
        using var world = NewWorld();
        var food = world.CreateEntity();
        var water = world.CreateEntity();
        var unit = world.CreateEntity();
        world.Set(unit, food, new Hunger { Value = 7 });
        world.Set(world.CreateEntity(), water, new Hunger { Value = 9 });
        var query = FoodQuery.Build(world, food: food);

        var values = new List<long>();
        foreach (var chunk in query)
            values.AddRange(chunk.Hunger.AsValueEnumerable().Select(h => h.Value).ToArray());

        Assert.Equal([7], values);
    }

    [Fact]
    public void An_optional_term_says_whether_its_chunk_has_it()
    {
        using var world = NewWorld();
        var plain = world.CreateEntity();
        world.Set(plain, new Speed { MilliTilesPerTick = 1 });
        var turned = world.CreateEntity();
        world.Set(turned, new Speed { MilliTilesPerTick = 2 });
        world.Set(turned, new Facing(0, 1));
        var query = MovingQuery.Build(world);

        var withFacing = 0;
        var without = 0;
        foreach (var chunk in query)
        {
            if (chunk.HasFacing)
            {
                withFacing += chunk.Facing.Length;
            }
            else
            {
                Assert.True(chunk.Facing.IsEmpty);
                without += chunk.Count;
            }
        }

        Assert.Equal((1, 1), (withFacing, without));
    }

    [Fact]
    public void With_and_without_filter_on_a_tag()
    {
        using var world = NewWorld();
        var awake = world.CreateEntity();
        world.Set(awake, new Speed());
        var asleep = world.CreateEntity();
        world.Set(asleep, new Speed());
        world.Add<Asleep>(asleep);

        Assert.Equal(1, SleepersQuery.Build(world).Count());
        Assert.Equal(1, AwakeQuery.Build(world).Count());
        foreach (var chunk in SleepersQuery.Build(world))
            Assert.Equal(asleep, chunk.Entities[0]);
    }

    [Fact]
    public void Named_terms_read_the_same_component_twice()
    {
        using var world = NewWorld();
        var food = world.CreateEntity();
        var drink = world.CreateEntity();
        var unit = world.CreateEntity();
        world.Set(unit, food, new Hunger { Value = 3 });
        world.Set(unit, drink, new Hunger { Value = 4 });

        var rows = 0;
        foreach (var chunk in MealQuery.Build(world, food, drink))
        {
            Assert.Equal((3L, 4L), (chunk.Food[0].Value, chunk.Drink[0].Value));
            rows += chunk.Count;
        }

        Assert.Equal(1, rows);
    }

    [Fact]
    public void An_optional_shared_term_is_one_value_when_its_prefab_has_it()
    {
        using var world = NewWorld();
        world.Set(world.CreateEntity(), new Speed()); // no prefab, no morale
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, new Speed());
        world.Set(goblin, new FactionMorale { Bonus = 5 });
        world.Spawn(goblin);

        var (with, without) = (0, 0);
        foreach (var chunk in MoraleQuery.Build(world))
        {
            if (!chunk.HasFactionMorale)
            {
                without += chunk.Count;
                continue;
            }
            Assert.Equal(5, chunk.FactionMorale.Bonus);
            with += chunk.Count;
        }

        Assert.Equal((1, 1), (with, without));
    }

    [Fact]
    public void Without_a_fixed_target_leaves_out_who_has_that_pair()
    {
        using var world = NewWorld();
        var food = world.CreateEntity();
        var drink = world.CreateEntity();
        var fed = world.CreateEntity();
        world.Set(fed, food, new Hunger());
        var both = world.CreateEntity();
        world.Set(both, food, new Hunger());
        world.Set(both, drink, new Hunger());

        var query = FedNotWateredQuery.Build(world, food, drink);

        Assert.Equal(1, query.Count());
        foreach (var chunk in query)
            Assert.Equal(fed, chunk.Entities[0]);
    }

    [Fact]
    public void An_optional_term_may_share_a_variable_a_written_term_binds()
    {
        using var world = NewWorld();
        var hunger = world.CreateEntity();
        var limited = world.CreatePrefab("units::limited");
        world.Set(limited, hunger, new HungerLimits { Max = 9 });
        world.Set(limited, hunger, new Hunger());
        world.Spawn(limited);
        world.Set(world.CreateEntity(), hunger, new Hunger()); // no limits

        var (with, without) = (0, 0);
        foreach (var chunk in MaybeLimitedQuery.Build(world))
        {
            Assert.Equal(hunger, chunk.Need);
            if (chunk.HasHungerLimits)
                with += chunk.Count;
            else
                without += chunk.Count;
        }

        Assert.Equal((1, 1), (with, without));
    }

    [Fact]
    public void Two_terms_share_one_fixed_target()
    {
        using var world = NewWorld();
        var food = world.CreateEntity();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, food, new HungerLimits { Max = 3 });
        world.Set(goblin, food, new Hunger { Value = 1 });
        world.Spawn(goblin);

        var rows = 0;
        foreach (var chunk in FoodWithLimitsQuery.Build(world, food)) // one parameter for both
        {
            Assert.Equal((1L, 3L), (chunk.Hunger[0].Value, chunk.HungerLimits.Max));
            rows += chunk.Count;
        }

        Assert.Equal(1, rows);
    }

    [Fact]
    public void A_default_enumerator_or_chunk_says_where_they_come_from()
    {
        var enumerator = Assert.Throws<InvalidOperationException>(DefaultEnumerator);
        Assert.Contains("comes from its foreach", enumerator.Message);
        var chunk = Assert.Throws<InvalidOperationException>(DefaultChunk);
        Assert.Contains("comes from a query's loop", chunk.Message);
    }

    private static void DefaultEnumerator() => default(Query.Enumerator).MoveNext();

    private static void DefaultChunk() => _ = default(Query.Chunk).Count;

    [Fact]
    public void A_query_that_was_never_built_says_so()
    {
        var query = default(NeedsQuery);

        var error = Assert.Throws<InvalidOperationException>(() => query.Count());
        Assert.Contains("wasn't made by NeedsQuery.Build", error.Message);
        query.Dispose(); // nothing to free: fine
    }
}
