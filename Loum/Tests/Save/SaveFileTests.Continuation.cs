using System.Buffers.Binary;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;
using Loum.TestSupport;

namespace Loum.Tests.Save;

// Every nest, written: what the two systems below that a continuation catches walk.
[Write<Nest>]
internal readonly partial struct NestsQuery;

/// <summary>
/// s4c's proof (decisions 376, 382, 384, 386, 400 and 402): the round trip, and the continuation, a load ticking beside
/// the sim it was taken from, its every value compared; what it catches, each a test; and broken files through a load.
/// </summary>
public sealed partial class SaveFileTests
{
    private const int After = 40; // ticks a load runs beside its original

    private static void AddSystems(Sim sim) => Beasts.AddSystems(sim, Data);

    // A sim of the test game given `systems`, the game's by default, then 16 cubs spawned by hand, 1 to 16, as a start
    // spawns them: so `systems` can give the cubs' prefab what a build would. Split from 2 rows a worker past one.
    private static Sim Started(int threads, Action<Sim>? systems = null)
    {
        var sim = SimColumns.NewSplit(1, Data, SimStart.Empty, threads, rowsPerWorker: 2);
        (systems ?? AddSystems)(sim);
        var cubs = new Entity[16];
        sim.World.Spawn(
            sim.Content.PrefabOf(Data.Find<BeastEntry>("cub")),
            cubs,
            [.. ValueEnumerable.Range(1, cubs.Length).Select(static id => new SimId(id))]
        );
        var state = sim.State.Read();
        state.NextSimId = cubs.Length + 1;
        sim.State.Write(state);
        return sim;
    }

    // The test game played to a save that meets everything a load puts back: rows out of SimId order, a unit gone and a
    // dead reference to it (decision 400), a live one, a sparse value, a pair a load re-targets, a tag, a value of a type
    // no template gives, a plain entity with a SimId, a shared value changed; then `more`, and a few ticks.
    private static Sim Played(int threads, Action<Sim>? systems = null, Action<Sim>? more = null)
    {
        var sim = Started(threads, systems);
        Steps(sim, 5);
        Mate(sim, 1, Cub(sim, 7)); // dead, below: its nest goes cold and lays nothing
        Mate(sim, 2, Cub(sim, 9)); // alive: warm
        Mate(sim, 4, Cub(sim, 7)); // the same dead mate
        sim.World.Set(Cub(sim, 3), new Scent { Strength = 5 });
        sim.World.Set(Cub(sim, 5), new Grudge { Against = Cub(sim, 11) }); // gone below: dead, in a sparse value
        sim.World.Set(Cub(sim, 6), new Odds { Count = 4 });
        sim.World.Add<Asleep>(Cub(sim, 8));
        sim.World.SetShared(sim.Content.PrefabOf(Data.Find<ClanEntry>("wolves")), new Banner { Color = 11 });
        var plain = sim.World.CreateEntity();
        sim.World.Set(plain, new SimId(99));
        sim.World.Set(plain, new Odds { Count = 7 });
        var state = sim.State.Read();
        state.NextSimId = 100;
        sim.State.Write(state);
        foreach (var id in (long[])[7, 11, 12])
            sim.World.Delete(Cub(sim, id)); // Flecs moves the last rows into the holes: rows out of SimId order
        more?.Invoke(sim);
        Steps(sim, TickWithEvents + 20);
        return sim;
    }

    // ---------- 1 and 3: the continuation, a dead reference among it

    [Fact]
    public void The_test_game_continues_across_a_load_as_saved_and_reversed_at_1_and_4_threads()
    {
        Assert.Empty(SaveKit.Continuation(Data, static threads => Played(threads), AddSystems, After));
    }

    [Fact]
    public void A_unit_spawned_between_two_ticks_continues_across_a_load_taken_before_its_first_tick()
    {
        // Decision 451 (#122): a pup spawned since the last tick, among units already computed, has computed nothing,
        // and the saving sim's checksum is of it so. The load leaves it as saved, still marked, its first tick to
        // compute it, so a strict load is accepted and keeps up with the sim it was taken from.
        Assert.Empty(
            SaveKit.Continuation(
                Data,
                static threads =>
                {
                    var sim = Played(threads);
                    _ = SimUnits.Spawn(sim, Data.Find<BeastEntry>("pup"));
                    return sim;
                },
                AddSystems,
                After
            )
        );
    }

    [Fact]
    public void A_dead_mate_keeps_its_nest_cold_across_a_load_and_a_live_one_warm()
    {
        using var sim = Played(threads: 1);
        _ = Bytes(sim);

        using var loaded = Loaded();
        TickAlike(sim, loaded, After);

        // Decisions 400 and 410, read by the game's system: a widow's nest is cold, the mated one warm, and both stayed.
        Assert.False(loaded.World.Get<Nest>(Cub(loaded, 1)).Warm);
        Assert.True(loaded.World.Get<Nest>(Cub(loaded, 2)).Warm);
        Assert.Equal(sim.World.Get<Nest>(Cub(sim, 1)).Eggs, loaded.World.Get<Nest>(Cub(loaded, 1)).Eggs);
    }

    [Fact]
    public void A_sim_of_every_row_and_a_reversed_load_of_it_hold_every_value_alike()
    {
        using var sim = Played(threads: 1);
        _ = Bytes(sim);
        SaveReversal.Write(InFolder("a.sav"), InFolder("reversed.sav"), Data, AddSystems);

        using var loaded = Loaded("reversed.sav");

        // The cubs' table: spawned 16 down to 1, each cub that changed in play spawned in a table of its own (#94).
        long[] rows = [];
        using (var query = loaded.World.Query().With<SimId>(Access.Read, Source.Self).BuildTransient())
        {
            foreach (var chunk in query)
            {
                if (chunk.Count > rows.Length)
                    rows = [.. chunk.Field<SimId>(0).ToArray().AsValueEnumerable().Select(static i => i.Value)];
            }
        }
        Assert.Equal([16, 15, 14, 13, 10, 9, 5, 4, 3, 2, 1], rows);
        Assert.Empty(EveryColumn.Differences(new EveryColumn(loaded).Read(), new EveryColumn(sim).Read()));
        Assert.Equal(sim.Checksum(), loaded.Checksum());
    }

    // ---------- 2: the round trip

    [Fact]
    public void A_save_loaded_and_saved_again_is_the_same_file()
    {
        using var sim = Played(threads: 1);

        Assert.Empty(SaveKit.RoundTrip(sim, Data, AddSystems));
    }

    [Fact]
    public void A_round_trip_whose_load_is_refused_says_why()
    {
        using var sim = Played(threads: 1);

        var found = Assert.Single(SaveKit.RoundTrip(sim, Data, static _ => { }));

        Assert.StartsWith("loaded: refused, UnmatchedSystem", found, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_whose_load_saves_another_is_told_apart_where_they_part()
    {
        // A dead count no cell reaches loads (its handles made, and unused), and a save of the loaded sim counts none.
        var path = ForgedHeader(h => h with { DeadCount = SaveLoader.DeadCells(h) });
        using var loaded = Loaded("forged.sav");

        var apart = SaveKit.Again(loaded, path, _folder.FullName);

        Assert.NotNull(apart);
        Assert.StartsWith(
            "saved again, its file parts from the one it was loaded from at byte ",
            apart,
            StringComparison.Ordinal
        );
        File.Copy(InFolder("again.sav"), InFolder("first.sav"));
        Assert.Null(SaveKit.Again(loaded, InFolder("first.sav"), _folder.FullName)); // saved twice, alike
    }

    // ---------- what the continuation catches, each alone

    // The continuation of a sim given `systems` and played, `more` done to it before its last ticks.
    private static IReadOnlyList<string> ContinuationWith(Action<Sim> more, Action<Sim>? systems = null) =>
        SaveKit.Continuation(Data, threads => Played(threads, systems, more), systems ?? AddSystems, After);

    // The game's systems, and a reach of 1 on the cubs' prefab before any spawns, as a build of a game giving one would.
    private static void Reaching(Sim sim)
    {
        AddSystems(sim);
        sim.World.Set(sim.Content.PrefabOf(Data.Find<BeastEntry>("cub")), new Reach { Tiles = 1 });
    }

    [Fact]
    public void A_fixed_value_set_in_play_is_caught_right_after_the_load()
    {
        // Decision 382's line: a [Fixed] is the build's, which a save doesn't hold. Loum's own World.Set reaches it, and
        // nothing else sees it: the unit's table is its template's, and its values are in no checksum.
        var found = ContinuationWith(static sim => sim.World.Set(Cub(sim, 2), new Reach { Tiles = 3 }), Reaching);

        Assert.Equal(4, found.Count); // both loads, at both thread counts
        Assert.All(found, line => Assert.Contains("right after the load", line, StringComparison.Ordinal));
        Assert.All(
            found,
            line =>
                Assert.Contains("unit 2: Loum::TestGame::Reach: 01000000, was 03000000", line, StringComparison.Ordinal)
        );
        Assert.All(found, line => Assert.DoesNotContain("checksum", line, StringComparison.Ordinal));
    }

    [Fact]
    public void A_fixed_value_a_spawn_gave_is_caught_right_after_the_load()
    {
        var found = ContinuationWith(
            static sim =>
            {
                var spawned = new Entity[1];
                sim.World.Spawn(sim.Content.PrefabOf(Data.Find<BeastEntry>("cub")), spawned, [new Reach { Tiles = 2 }]);
                sim.World.Set(spawned[0], new SimId(100));
                var state = sim.State.Read();
                state.NextSimId = 101;
                sim.State.Write(state);
            },
            Reaching
        );

        Assert.Equal(4, found.Count);
        Assert.All(
            found,
            line =>
                Assert.Contains(
                    "unit 100: Loum::TestGame::Reach: 01000000, was 02000000",
                    line,
                    StringComparison.Ordinal
                )
        );
    }

    [Fact]
    public void A_fixed_value_a_table_alone_holds_is_refused_by_the_load_itself()
    {
        // With no reach on its prefab, the unit given one is in a table of its own, which the checksum's groups see.
        var found = ContinuationWith(static sim => sim.World.Set(Cub(sim, 2), new Reach { Tiles = 3 }));

        Assert.Equal(4, found.Count);
        Assert.All(found, line => Assert.EndsWith("refused, ValuesMismatch", line, StringComparison.Ordinal));
    }

    [Fact]
    public void A_shared_value_on_a_prefab_no_template_made_is_caught_right_after_the_load()
    {
        // A prefab of no entry's: no save names it, so its units load as plain entities, reading nothing from it.
        var found = ContinuationWith(static sim =>
        {
            var hut = sim.World.CreatePrefab("Test::Hut");
            sim.World.SetShared(hut, new Banner { Color = 5 });
            var spawned = new Entity[1];
            sim.World.Spawn(hut, spawned, [new SimId(100)]);
            var state = sim.State.Read();
            state.NextSimId = 101;
            sim.State.Write(state);
        });

        Assert.Equal(4, found.Count);
        Assert.All(
            found,
            line =>
                Assert.Contains(
                    "unit 100: Loum::TestGame::Banner from its prefab: gone",
                    line,
                    StringComparison.Ordinal
                )
        );
    }

    [Fact]
    public void A_system_that_depends_on_its_rows_order_is_caught_by_the_reversed_load_alone()
    {
        static void Systems(Sim sim)
        {
            AddSystems(sim);
            sim.Add(static setup => new ByRow(setup));
        }

        // Saved before any tick, its rows in SimId order: the load as saved has them so too, and keeps up.
        var found = SaveKit.Continuation(Data, static threads => Started(threads, Systems), Systems, After);

        Assert.Equal(2, found.Count); // at each thread count
        Assert.All(found, line => Assert.Contains("loaded reversed, apart", line, StringComparison.Ordinal));
    }

    [Fact]
    public void A_system_that_keeps_state_of_its_own_is_caught_on_the_tick_it_tells()
    {
        var found = ContinuationWith(
            static _ => { },
            static sim =>
            {
                AddSystems(sim);
                sim.Add(static setup => new Counting(setup));
            }
        );

        Assert.Equal(4, found.Count);
        Assert.All(found, line => Assert.Contains("the checksum", line, StringComparison.Ordinal));
        Assert.All(found, line => Assert.DoesNotContain("right after the load", line, StringComparison.Ordinal));
    }

    [Fact]
    public void A_system_that_treats_a_tables_first_row_apart_is_caught_by_the_reversed_load()
    {
        static void Systems(Sim sim)
        {
            AddSystems(sim);
            sim.Add(static setup => new Leader(setup));
        }

        // Played with units gone and moved, so the sim's rows are out of SimId order before its save.
        var found = SaveKit.Continuation(Data, static threads => Played(threads, Systems), Systems, After);

        Assert.Contains(
            found,
            static l => l.StartsWith("at 1 thread(s), loaded reversed, apart", StringComparison.Ordinal)
        );
        Assert.Contains(
            found,
            static l => l.StartsWith("at 4 thread(s), loaded reversed, apart", StringComparison.Ordinal)
        );
    }

    // An egg in each table's first nest each tick: a leader by row, what decision 402 forbids.
    private sealed class Leader(SystemSetup setup) : ISystem
    {
        private readonly NestsQuery _nests = NestsQuery.Build(setup.World);

        public void Run(in Tick tick)
        {
            foreach (var chunk in _nests.Chunks)
                chunk.Nest[0].Eggs++;
        }
    }

    [Fact]
    public void A_sparse_value_on_a_prefab_play_gave_is_caught_by_the_sparse_rows_alone()
    {
        // A prefab's sparse value is in no save and no checksum (decision 401): the build gives the loaded prefab none.
        static void Scented(Sim sim)
        {
            AddSystems(sim);
            sim.World.Set(sim.Content.PrefabOf(Data.Find<BeastEntry>("cub")), new Scent { Strength = 9 });
        }

        var found = SaveKit.Continuation(Data, static threads => Played(threads, Scented), AddSystems, After);

        Assert.Equal(4, found.Count);
        Assert.All(
            found,
            line => Assert.Contains("prefab beasts.cub: Loum::TestGame::Scent: gone", line, StringComparison.Ordinal)
        );
        Assert.All(found, line => Assert.DoesNotContain("checksum", line, StringComparison.Ordinal));
    }

    [Fact]
    public void A_continuation_whose_passes_never_split_at_4_threads_says_so()
    {
        // The default rows a worker, far more than 16 cubs: nothing splits.
        var found = SaveKit.Continuation(
            Data,
            static threads =>
            {
                var sim = new Sim(1, Data, Beasts.Start(Data, cubs: 16), threads);
                AddSystems(sim);
                return sim;
            },
            AddSystems,
            ticks: 2
        );

        Assert.Equal(
            [
                "at 4 thread(s): no pass split; make the sim with fewer rows a worker (SimColumns.NewSplit)",
                "at 4 thread(s), loaded as saved: no pass split",
                "at 4 thread(s), loaded reversed: no pass split",
            ],
            found
        );
    }

    [Fact]
    public void A_reference_to_an_entity_no_save_names_cant_be_compared_and_says_so()
    {
        using var sim = Started(threads: 1);
        Mate(sim, 1, sim.World.CreateEntity()); // alive, with no SimId and no name: a capture refuses it too

        var error = Assert.Throws<InvalidOperationException>(() => new EveryColumn(sim).Read());

        Assert.StartsWith("Can't compare: entity ", error.Message, StringComparison.Ordinal);
    }

    // A [Fixed] or [Derived] has no save's list: its Entity fields are found from its struct.
    private readonly struct Linked(int count, Entity leader, Inner nested)
    {
        public readonly int Count = count;
        public readonly Entity Leader = leader;
        public readonly Inner Nested = nested;
    }

    private readonly struct Inner(byte flag, Entity follower)
    {
        public readonly byte Flag = flag;
        public readonly Entity Follower = follower;
    }

    [Fact]
    public void Every_Entity_field_of_a_struct_with_no_saves_list_is_found_nested_ones_among_them()
    {
        Assert.Equal([8, 24], EveryColumn.EntityOffsets(typeof(Linked)));
        Assert.Empty(EveryColumn.EntityOffsets(typeof(Reach)));
    }

    // Lays as many eggs in each nest as its row's place: what decision 402 forbids, row order mattering.
    private sealed class ByRow(SystemSetup setup) : ISystem
    {
        private readonly NestsQuery _nests = NestsQuery.Build(setup.World);

        public void Run(in Tick tick)
        {
            foreach (var chunk in _nests.Chunks)
            {
                var nests = chunk.Nest;
                for (var row = 0; row < nests.Length; row++)
                    nests[row].Eggs += row;
            }
        }
    }

    // Counts its ticks in a field (LOUM2003 refuses it in a game's code; tests run no analyzer): every tenth it has run, an
    // egg in every nest. A load starts it again from 0.
    private sealed class Counting(SystemSetup setup) : ISystem
    {
        private readonly NestsQuery _nests = NestsQuery.Build(setup.World);
        private int _ran;

        public void Run(in Tick tick)
        {
            if (++_ran % 10 != 0)
                return;
            foreach (var chunk in _nests.Chunks)
            {
                foreach (ref var nest in chunk.Nest)
                    nest.Eggs++;
            }
        }
    }

    // ---------- 4: broken files through a load

    [Fact]
    public void A_file_cut_short_is_refused_by_a_load_with_nothing_built()
    {
        using (var sim = Beasts.New(Data))
            File.WriteAllBytes(InFolder("cut.sav"), Bytes(sim).AsSpan(..^1).ToArray());
        var made = World.MadeOnThisThread;

        Assert.Equal(SaveRefusal.Truncated, LoadOf(InFolder("cut.sav")).Refusal);
        Assert.Equal(made, World.MadeOnThisThread);
    }

    [Fact]
    public void A_flipped_byte_among_the_blocks_is_refused_by_a_load_with_nothing_built()
    {
        using (var sim = Beasts.New(Data))
        {
            var bytes = Bytes(sim);
            bytes[^40] ^= 0x10;
            File.WriteAllBytes(InFolder("flipped.sav"), bytes);
        }
        var made = World.MadeOnThisThread;

        Assert.Equal(SaveRefusal.ChecksumMismatch, LoadOf(InFolder("flipped.sav")).Refusal);
        Assert.Equal(made, World.MadeOnThisThread);
    }

    [Fact]
    public void A_flipped_byte_of_the_header_is_refused_by_a_load()
    {
        using (var sim = Beasts.New(Data))
        {
            var bytes = Bytes(sim);
            bytes[SaveFormat.PrefixSize + 20] ^= 1;
            File.WriteAllBytes(InFolder("flipped.sav"), bytes);
        }

        Assert.Equal(SaveRefusal.HeaderCorrupt, LoadOf(InFolder("flipped.sav")).Refusal);
    }

    [Fact]
    public void A_newer_format_is_refused_by_a_load()
    {
        using (var sim = Beasts.New(Data))
        {
            var bytes = Bytes(sim);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), SaveFormat.Version + 1);
            File.WriteAllBytes(InFolder("newer.sav"), bytes);
        }

        Assert.Equal(SaveRefusal.NewerFormat, LoadOf(InFolder("newer.sav")).Refusal);
    }

    // ---------- 5: what save info says of a load

    [Fact]
    public void Save_info_with_the_data_says_a_save_would_load()
    {
        using (var sim = Beasts.New(Data))
            _ = Bytes(sim);

        var info = SaveInfo.Read(InFolder("a.sav"), Data);

        Assert.True(info.LoadChecked);
        Assert.Null(info.LoadRefusal);
        Assert.False(SaveInfo.Read(InFolder("a.sav")).LoadChecked);
    }

    [Fact]
    public void Save_info_with_other_data_says_a_load_would_refuse_it_and_why()
    {
        using (var sim = Beasts.New(Data))
            _ = Bytes(sim);
        var other = Load(Beasts.Text.Replace("start: 80", "start: 81", StringComparison.Ordinal));

        var info = SaveInfo.Read(InFolder("a.sav"), other);

        Assert.Null(info.Refusal); // the file reads
        Assert.Equal(SaveRefusal.OtherData, info.LoadRefusal);
    }

    [Fact]
    public void Save_info_with_data_says_a_save_whose_units_dont_fit_wouldnt_load()
    {
        using (var sim = Beasts.New(Data, cubs: 64))
            _ = Bytes(sim);
        var needed = NeededFor(InFolder("a.sav"));
        Assert.True(SaveFile.RowBytes(HeaderOf("a.sav")) < needed - 1, "The rows' check would refuse it first.");

        Assert.Null(SaveInfo.Read(InFolder("a.sav"), Data, needed).LoadRefusal);
        Assert.Equal(SaveRefusal.TooLarge, SaveInfo.Read(InFolder("a.sav"), Data, needed - 1).LoadRefusal);
    }

    [Fact]
    public void Save_info_with_data_says_a_save_naming_what_the_data_hasnt_wouldnt_load()
    {
        using (var sim = Beasts.New(Data))
            _ = Bytes(sim);
        var unnamed = Unnamed(HeaderOf("a.sav"));
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            h =>
                h with
                {
                    Entities =
                    [
                        .. h.Entities.AsValueEnumerable().Select((e, i) => i == unnamed ? SavedText.Of("nobody") : e),
                    ],
                }
        );

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(path, Data).LoadRefusal);
    }

    [Fact]
    public void Save_info_with_data_of_a_file_that_isnt_a_save_says_so()
    {
        File.WriteAllText(InFolder("a.sav"), "not a save");

        var info = SaveInfo.Read(InFolder("a.sav"), Data);

        Assert.Equal(SaveRefusal.NotASave, info.Refusal);
        Assert.False(info.LoadChecked);
    }

    [Fact]
    public void The_save_command_with_a_data_folder_and_no_game_shows_its_usage()
    {
        using (var sim = Beasts.New(Data))
            _ = Bytes(sim);
        using var output = new StringWriter();

        Assert.Equal(1, SaveCommand.Run(["info", InFolder("a.sav"), _folder.FullName], output, TextWriter.Null));
        Assert.StartsWith("usage: save info", output.ToString(), StringComparison.Ordinal);
    }
}
