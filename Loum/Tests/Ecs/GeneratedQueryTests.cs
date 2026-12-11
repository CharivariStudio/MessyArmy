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

[Read<Speed>, Write<Facing>(Optional = true)]
public readonly partial struct TurningQuery;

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

        foreach (var chunk in rates.Chunks)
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
        foreach (var chunk in needs.Chunks)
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
        foreach (var chunk in query.Chunks)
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
        foreach (var chunk in query.Chunks)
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
        foreach (var chunk in SleepersQuery.Build(world).Chunks)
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
        foreach (var chunk in MealQuery.Build(world, food, drink).Chunks)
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
        foreach (var chunk in MoraleQuery.Build(world).Chunks)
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
        foreach (var chunk in query.Chunks)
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
        foreach (var chunk in MaybeLimitedQuery.Build(world).Chunks)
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
        foreach (var chunk in FoodWithLimitsQuery.Build(world, food).Chunks) // one parameter for both
        {
            Assert.Equal((1L, 3L), (chunk.Hunger[0].Value, chunk.HungerLimits.Max));
            rows += chunk.Count;
        }

        Assert.Equal(1, rows);
    }

    // ---------- decision 510: the loop by row

    [Fact]
    public void A_rows_terms_are_its_entitys_a_written_one_in_place_and_a_shared_one_its_prefabs()
    {
        using var world = NewWorld();
        var hunger = world.CreateEntity();
        var thirst = world.CreateEntity();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, hunger, new HungerLimits { Max = 1_000 });
        world.Set(goblin, thirst, new HungerLimits { Max = 2_000 });
        world.Set(goblin, hunger, new Hunger { Value = 10 });
        world.Set(goblin, thirst, new Hunger { Value = 20 });
        var goblins = new Entity[3];
        world.Spawn(goblin, goblins);
        var needs = NeedsQuery.Build(world);

        var seen = new List<(Entity Unit, Entity Need)>();
        foreach (var row in needs)
        {
            row.Hunger.Value += row.HungerLimits.Max; // written in place
            seen.Add((row.Entity, row.Need));
        }

        Assert.Equal(6, seen.Count); // each unit once per value of $need
        foreach (var unit in goblins)
        {
            Assert.Contains((unit, hunger), seen);
            Assert.Contains((unit, thirst), seen);
            Assert.Equal(1_010, world.Get<Hunger>(unit, hunger).Value);
            Assert.Equal(2_020, world.Get<Hunger>(unit, thirst).Value);
        }
    }

    [Fact]
    public void Rows_come_in_the_chunks_order_each_entity_once_past_tables_of_every_size()
    {
        using var world = NewWorld();
        for (var i = 0; i < 5; i++)
            world.Set(world.CreateEntity(), new Speed { MilliTilesPerTick = i });
        for (var i = 0; i < 4; i++)
        {
            var turned = world.CreateEntity(); // an optional term with rows of its own, stepped row by row
            world.Set(turned, new Speed { MilliTilesPerTick = 20 + i });
            world.Set(turned, new Facing(i, -i));
        }
        // A table left empty: the native loop never hands it over (Flecs' cached loops skip empty tables), so the
        // generated loop's skip of a chunk with no row is a guard this can't reach; only a ChunkSet's part has none.
        var gone = world.CreateEntity();
        world.Set(gone, new Speed());
        world.Set(gone, new Accented());
        world.Delete(gone);
        for (var i = 0; i < 3; i++)
        {
            var asleep = world.CreateEntity();
            world.Set(asleep, new Speed { MilliTilesPerTick = 10 + i });
            world.Add<Asleep>(asleep);
        }
        var query = MovingQuery.Build(world);

        var byChunk = new List<(Entity, long, Facing?)>();
        foreach (var chunk in query.Chunks)
        {
            for (var i = 0; i < chunk.Count; i++)
            {
                byChunk.Add(
                    (chunk.Entities[i], chunk.Speed[i].MilliTilesPerTick, chunk.HasFacing ? chunk.Facing[i] : null)
                );
            }
        }
        var byRow = new List<(Entity, long, Facing?)>();
        foreach (var row in query)
            byRow.Add((row.Entity, row.Speed.MilliTilesPerTick, row.HasFacing ? row.Facing : null));

        Assert.Equal(12, byRow.Count);
        Assert.Equal(byChunk, byRow);
        Assert.Equal(query.Count(), byRow.Count);
    }

    [Fact]
    public void A_rows_optional_term_says_whether_it_has_it_and_a_read_without_it_is_refused()
    {
        using var world = NewWorld();
        var plain = world.CreateEntity();
        world.Set(plain, new Speed { MilliTilesPerTick = 1 });
        var turned = world.CreateEntity();
        world.Set(turned, new Speed { MilliTilesPerTick = 2 });
        world.Set(turned, new Facing(0, 1));

        var facings = new List<Facing>();
        var refused = "";
        foreach (var row in MovingQuery.Build(world))
        {
            if (row.HasFacing)
            {
                facings.Add(row.Facing);
                continue;
            }
            Assert.Equal(plain, row.Entity);
            try
            {
                _ = row.Facing;
            }
            catch (InvalidOperationException error)
            {
                refused = error.Message;
            }
        }

        Assert.Equal([new Facing(0, 1)], facings);
        Assert.Equal("This row has no Facing: read it when HasFacing says it has.", refused);
    }

    [Fact]
    public void A_rows_optional_written_term_is_written_in_place_on_the_rows_that_have_it()
    {
        // Decision 510: in a chunk with it, its reference taken and stepped row by row; in one without, none read.
        using var world = NewWorld();
        for (var i = 0; i < 3; i++)
            world.Set(world.CreateEntity(), new Speed { MilliTilesPerTick = i });
        var turned = new Entity[4];
        for (var i = 0; i < turned.Length; i++)
        {
            turned[i] = world.CreateEntity();
            world.Set(turned[i], new Speed { MilliTilesPerTick = 10 + i });
            world.Set(turned[i], new Facing(i, 0));
        }

        var (with, without) = (0, 0);
        foreach (var row in TurningQuery.Build(world))
        {
            if (!row.HasFacing)
            {
                without++;
                continue;
            }
            row.Facing = new Facing(row.Facing.X + row.Speed.MilliTilesPerTick, 1);
            with++;
        }

        Assert.Equal((4, 3), (with, without));
        for (var i = 0; i < turned.Length; i++)
            Assert.Equal(new Facing(i + 10 + i, 1), world.Get<Facing>(turned[i]));
    }

    [Fact]
    public void An_optional_shared_term_is_its_prefabs_one_value_on_each_of_its_rows()
    {
        using var world = NewWorld();
        world.Set(world.CreateEntity(), new Speed()); // no prefab, no morale
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, new Speed());
        world.Set(goblin, new FactionMorale { Bonus = 5 });
        world.Spawn(goblin, new Entity[2]);

        var (with, without) = (0, 0);
        foreach (var row in MoraleQuery.Build(world))
        {
            if (!row.HasFactionMorale)
            {
                without++;
                continue;
            }
            Assert.Equal(5, row.FactionMorale.Bonus);
            with++;
        }

        Assert.Equal((2, 1), (with, without));
    }

    [Fact]
    public void A_rows_fixed_targets_and_filters_are_its_querys()
    {
        using var world = NewWorld();
        var food = world.CreateEntity();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, food, new HungerLimits { Max = 3 });
        world.Set(goblin, food, new Hunger { Value = 1 });
        world.Spawn(goblin);
        var awake = world.CreateEntity();
        world.Set(awake, new Speed());
        var asleep = world.CreateEntity();
        world.Set(asleep, new Speed());
        world.Add<Asleep>(asleep);

        var fed = new List<(long, long)>();
        foreach (var row in FoodWithLimitsQuery.Build(world, food))
            fed.Add((row.Hunger.Value, row.HungerLimits.Max));
        var sleepers = new List<Entity>();
        foreach (var row in SleepersQuery.Build(world))
            sleepers.Add(row.Entity);

        Assert.Equal([(1L, 3L)], fed);
        Assert.Equal([asleep], sleepers);
    }

    [Fact]
    public void A_row_loop_left_early_ends_its_native_loop()
    {
        using var world = NewWorld();
        for (var i = 0; i < 3; i++)
            world.Set(world.CreateEntity(), new Speed { MilliTilesPerTick = 1 });
        var query = MovingQuery.Build(world);

        foreach (var row in query)
        {
            _ = row.Entity;
            break; // two rows left unread
        }
        var speeds = 0L;
        foreach (var row in query) // a second loop of the same query: the first ended
            speeds += row.Speed.MilliTilesPerTick;

        Assert.Equal(3, speeds);
        query.Dispose(); // refused during its own loop: none runs
    }

    [Fact]
    public void A_copy_of_a_row_loop_is_refused_its_next_chunk_once_its_loop_has_ended()
    {
        // By hand, as only a test may (LOUM2002): a row loop checks its loop runs once a chunk, when it takes the next
        // chunk's references, as a chunk loop does on every move; a row within a chunk isn't checked again (decision 510).
        using var world = NewWorld();
        world.Set(world.CreateEntity(), new Speed());
        var turned = world.CreateEntity(); // a second table: a second chunk
        world.Set(turned, new Speed());
        world.Set(turned, new Facing(1, 0));
        var query = MovingQuery.Build(world);

        var loop = query.GetEnumerator();
        Assert.True(loop.MoveNext());
        var copy = loop;
        loop.Dispose();
        var refused = "";
        try
        {
            _ = copy.MoveNext(); // its chunk's last row: the next chunk's, which its ended loop can't give
        }
        catch (InvalidOperationException error)
        {
            refused = error.Message;
        }

        Assert.StartsWith("This enumerator's loop has ended", refused);
        query.Dispose(); // no loop of it runs
    }

    [Fact]
    public void A_default_enumerator_or_chunk_says_where_they_come_from()
    {
        var enumerator = Assert.Throws<InvalidOperationException>(DefaultEnumerator);
        Assert.Contains("comes from its foreach", enumerator.Message);
        var chunk = Assert.Throws<InvalidOperationException>(DefaultChunk);
        Assert.Contains("comes from a query's loop", chunk.Message);
        var chunks = Assert.Throws<InvalidOperationException>(DefaultChunkLoop);
        Assert.Equal("A query's chunk loop comes from query.Chunks, never from default.", chunks.Message);
        var rows = Assert.Throws<InvalidOperationException>(DefaultRowLoop);
        Assert.Equal("A query's row loop comes from its foreach, never from default.", rows.Message);
    }

    private static void DefaultRowLoop() => default(MovingQuery.Enumerator).MoveNext();

    private static void DefaultEnumerator() => default(Query.Enumerator).MoveNext();

    private static void DefaultChunk() => _ = default(Query.Chunk).Count;

    private static void DefaultChunkLoop()
    {
        foreach (var chunk in default(MovingQuery.ChunkLoop))
            _ = chunk.Count;
    }

    [Fact]
    public void A_query_that_was_never_built_says_so()
    {
        var query = default(NeedsQuery);

        var error = Assert.Throws<InvalidOperationException>(() => query.Count());
        Assert.Contains("wasn't made by NeedsQuery.Build", error.Message);
        query.Dispose(); // nothing to free: fine
    }
}
