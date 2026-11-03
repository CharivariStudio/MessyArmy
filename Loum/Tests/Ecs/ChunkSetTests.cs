using Loum.Ecs;
using Loum.Interop;

namespace Loum.Tests.Ecs;

/// <summary>
/// A pass's chunks gathered and kept while their loops run (decisions 183, 185 and 189): every
/// table's rows numbered across the set, a part of a chunk read as a chunk on its rows only, the
/// chunks' memory still Flecs' after the loop moved on, and every loop ended by Clear.
/// </summary>
public sealed class ChunkSetTests
{
    private struct Value
    {
        public int Number;
    }

    private struct Limit
    {
        public int Max;
    }

    // Three tables, one per prefab, of 5, 3 and 4 units: each unit's value is its place in the
    // spawn order, the limit shared by each prefab.
    private static World NewWorld(out Entity[] units)
    {
        var world = new World();
        world.Register<Value>(ComponentKind.State);
        world.Register<Limit>(ComponentKind.SharedFixed);
        units = [];
        var at = 0;
        foreach (var (name, count) in new[] { ("units::goblin", 5), ("units::orc", 3), ("units::troll", 4) })
        {
            var prefab = world.CreatePrefab(name);
            world.Set(prefab, new Limit { Max = count });
            world.Set(prefab, new Value());
            var spawned = new Entity[count];
            world.Spawn(prefab, spawned);
            foreach (var unit in spawned)
                world.Set(unit, new Value { Number = at++ });
            units = [.. units, .. spawned];
        }

        return world;
    }

    private static Query Values(World world) =>
        world.Query().With<Value>(Access.ReadWrite).With<Limit>(Access.Read).Build();

    [Fact]
    public void Every_tables_rows_are_numbered_across_the_set()
    {
        using var world = NewWorld(out _);
        using var query = Values(world);
        var set = new ChunkSet();

        set.Add(query, 7);
        try
        {
            Assert.Equal(3, set.Count);
            Assert.Equal(12, set.Rows);
            Assert.Equal([0L, 5, 8], [set.FirstRow(0), set.FirstRow(1), set.FirstRow(2)]);
            Assert.Equal(
                [0, 0, 1, 1, 2, 2],
                [set.ChunkAt(0), set.ChunkAt(4), set.ChunkAt(5), set.ChunkAt(7), set.ChunkAt(8), set.ChunkAt(11)]
            );
            Assert.Equal(7, set.Tag(2));
        }
        finally
        {
            set.Clear();
        }

        Assert.Equal(0, set.Count);
        Assert.Equal(0, set.Rows);
    }

    [Fact]
    public void A_part_reads_its_rows_only_and_the_shared_value_whole()
    {
        using var world = NewWorld(out var units);
        using var query = Values(world);
        var set = new ChunkSet();

        set.Add(query, 0);
        try
        {
            var part = set.Part(0, 2, 2); // the goblins' rows 2 and 3
            Assert.Equal(2, part.Count);
            Assert.Equal([2, 3], [part.Field<Value>(0)[0].Number, part.Field<Value>(0)[1].Number]);
            Assert.True(part.Entities.SequenceEqual(units.AsSpan(2, 2)));
            Assert.Equal(5, part.Shared<Limit>(1).Max);
            part.Field<Value>(0)[1].Number = 99; // written in place
        }
        finally
        {
            set.Clear();
        }

        Assert.Equal(99, world.Get<Value>(units[3]).Number);
        Assert.Equal(4, world.Get<Value>(units[4]).Number);
    }

    [Fact]
    public void A_kept_chunk_is_written_after_its_loop_moved_on_to_the_next_tables()
    {
        // Decision 185's premise: while the loop runs nothing moves, so the first table's memory
        // is still Flecs' when the loop has handed out every chunk.
        using var world = NewWorld(out var units);
        using var query = Values(world);
        var set = new ChunkSet();

        set.Add(query, 0); // the loop has gone through every table
        try
        {
            foreach (ref var value in set.Part(0, 0, 5).Field<Value>(0))
                value.Number += 1_000;
        }
        finally
        {
            set.Clear();
        }

        Assert.Equal(
            [1_000, 1_004, 5],
            [world.Get<Value>(units[0]).Number, world.Get<Value>(units[4]).Number, world.Get<Value>(units[5]).Number]
        );
    }

    [Fact]
    public void A_part_outside_its_chunk_is_refused()
    {
        using var world = NewWorld(out _);
        using var query = Values(world);
        var set = new ChunkSet();

        set.Add(query, 0);
        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => set.Part(3, 0, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => set.Part(-1, 0, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => set.Part(1, 2, 2)); // the orcs have 3 rows
            Assert.Throws<ArgumentOutOfRangeException>(() => set.Part(1, -1, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => set.Part(1, 0, -1));
            Assert.Throws<ArgumentOutOfRangeException>(() => set.ChunkAt(12));
            Assert.Throws<ArgumentOutOfRangeException>(() => set.ChunkAt(-1));
            Assert.Equal(0, set.Part(1, 3, 0).Count); // no row, at the end: allowed
        }
        finally
        {
            set.Clear();
        }
    }

    [Fact]
    public void A_part_kept_past_Clear_is_refused()
    {
        using var world = NewWorld(out _);
        using var query = Values(world);
        var set = new ChunkSet();
        set.Add(query, 0);
        var part = set.Part(0, 0, 5);

        set.Clear();

        string? message = null;
        try
        {
            _ = part.Count;
        }
        catch (InvalidOperationException error)
        {
            message = error.Message;
        }

        Assert.Equal("A chunk is only read inside its loop: this one's loop has ended.", message);
    }

    [Fact]
    public void Clear_ends_every_loop_so_the_world_changes_again()
    {
        using var world = NewWorld(out var units);
        using var values = Values(world);
        using var limits = world.Query().With<Limit>(Access.Read).Build();
        var set = new ChunkSet();
        set.Add(values, 0);
        set.Add(limits, 1);

        Assert.Equal(24, set.Rows);
        set.Clear();

        world.Delete(units[0]); // would wait while a loop runs
        Assert.False(world.IsAlive(units[0]));
        set.Add(values, 0); // the query's loop can run again
        Assert.Equal(11, set.Rows);
        set.Clear();
    }

    [Fact]
    public void A_query_whose_loop_runs_is_refused_and_the_loops_already_open_still_end()
    {
        using var world = NewWorld(out var units);
        using var values = Values(world);
        var set = new ChunkSet();
        set.Add(values, 0);

        Assert.Throws<LoumNativeException>(() => set.Add(values, 1));
        set.Clear();

        world.Delete(units[0]);
        Assert.False(world.IsAlive(units[0]));
    }

    [Fact]
    public void A_set_grows_to_many_chunks()
    {
        using var world = new World();
        world.Register<Value>(ComponentKind.State);
        for (var t = 0; t < 40; t++)
        {
            var prefab = world.CreatePrefab($"units::kind{t}");
            world.Set(prefab, new Value { Number = t });
            world.Spawn(prefab, new Entity[t + 1]);
        }
        using var query = world.Query().With<Value>(Access.Read).Build();
        var set = new ChunkSet();

        set.Add(query, 0);
        try
        {
            Assert.Equal(40, set.Count);
            Assert.Equal(40 * 41 / 2, set.Rows);
            Assert.Equal(39, set.ChunkAt(set.Rows - 1));
        }
        finally
        {
            set.Clear();
        }
    }

    private struct Mark
    {
        public int Value;
    }

    [Fact]
    public void A_kept_chunk_survives_structural_changes_and_another_loop_until_Clear()
    {
        // Decision 185's contract (loum_ecs.h): no call moves a table while a loop runs, so a kept
        // chunk is read and written after adds, removes, deletes, a new entity and a second loop,
        // and what waited applies once every loop ends.
        using var world = NewWorld(out var units);
        world.Register<Mark>(ComponentKind.State);
        using var values = Values(world);
        using var limits = world.Query().With<Limit>(Access.Read).Build();
        var set = new ChunkSet();

        set.Add(values, 0);
        try
        {
            world.Set(units[1], new Mark { Value = 7 }); // a component it lacks: moves the unit, later
            world.Delete(units[2]);
            var made = world.CreateEntity();
            set.Add(limits, 1); // a second loop, on memory the first iterator freed
            var goblins = set.Part(0, 0, 5).Field<Value>(0);
            Assert.Equal(
                [0, 1, 2, 3, 4],
                [goblins[0].Number, goblins[1].Number, goblins[2].Number, goblins[3].Number, goblins[4].Number]
            );
            foreach (ref var value in goblins)
                value.Number += 100;
            Assert.True(world.IsAlive(made));
        }
        finally
        {
            set.Clear();
        }

        Assert.False(world.IsAlive(units[2]));
        Assert.Equal(7, world.Get<Mark>(units[1]).Value);
        Assert.Equal(
            [100, 101, 103, 104],
            [
                world.Get<Value>(units[0]).Number,
                world.Get<Value>(units[1]).Number,
                world.Get<Value>(units[3]).Number,
                world.Get<Value>(units[4]).Number,
            ]
        );
    }

    [Fact]
    public void A_table_whose_units_all_died_gives_no_chunk()
    {
        // ChunkAt's guard for empty chunks: Flecs skips a table with no row, so none reaches the set.
        using var world = NewWorld(out var units);
        foreach (var orc in units.AsSpan(5, 3))
            world.Delete(orc);
        using var query = Values(world);
        var set = new ChunkSet();

        set.Add(query, 0);
        try
        {
            Assert.Equal(2, set.Count);
            Assert.Equal(9, set.Rows);
            Assert.Equal([0, 1], [set.ChunkAt(4), set.ChunkAt(5)]);
        }
        finally
        {
            set.Clear();
        }
    }
}
