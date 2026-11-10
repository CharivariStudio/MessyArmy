using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;

namespace Loum.Tests.Save;

/// <summary>
/// The load (decisions 383, 386, 388, 397, 400, 407 and 408): a save made a whole sim again, which ticks on as the sim it
/// was taken from, or a typed refusal with nothing left behind. The proof across many ticks and every column is s4c's.
/// </summary>
public sealed partial class SaveFileTests
{
    private static readonly string HatcheryName = typeof(Hatchery).FullName!; // !: a declared type's

    // Loaded with the test game's systems, at one thread unless told, its passes split from 2 rows a worker past one: a
    // refusal fails the test with its reason.
    private Sim Loaded(string name = "a.sav", int threads = 1, Action<Sim>? before = null)
    {
        var load = Sim.Load(
            InFolder(name),
            Data,
            SaveCheck.Strict,
            sim =>
            {
                before?.Invoke(sim);
                Beasts.AddSystems(sim, Data);
            },
            threads,
            rowsPerWorker: 2
        );
        Assert.True(load.Sim is not null, $"Refused: {load.Refusal} {load.Subject}");
        Assert.Null(load.Refusal);
        return load.Sim;
    }

    private static SimLoad LoadOf(string path, GameData? data = null, Action<Sim>? systems = null) =>
        Sim.Load(path, data ?? Data, SaveCheck.Strict, systems ?? (sim => Beasts.AddSystems(sim, Data)));

    // Both on, a tick at a time, their checksums alike at each.
    private static void TickAlike(Sim original, Sim loaded, int ticks)
    {
        for (var tick = 0; tick < ticks; tick++)
        {
            original.Step();
            loaded.Step();
            Assert.True(
                original.Checksum() == loaded.Checksum(),
                $"Apart {tick + 1} ticks after the load, at tick {loaded.Tick}."
            );
        }
    }

    [Theory]
    [InlineData(TickWithEvents, 1)]
    [InlineData(82, 1)]
    [InlineData(82, 4)]
    public void A_loaded_sim_has_the_saved_checksum_and_ticks_on_as_the_sim_it_was_taken_from(int ticks, int threads)
    {
        using var sim = Beasts.New(Data);
        Steps(sim, ticks);
        _ = Bytes(sim);

        using var loaded = Loaded(threads: threads);

        Assert.Equal(sim.Tick, loaded.Tick);
        Assert.Equal(sim.Checksum(), loaded.Checksum());
        TickAlike(sim, loaded, 40);
        Assert.True(threads == 1 || loaded.Workers.SplitPasses > 0); // its rebuild and its ticks did split
    }

    [Fact]
    public void A_save_with_rows_out_of_order_loads_and_ticks_on_alike()
    {
        using var sim = Beasts.New(Data, cubs: 16);
        Steps(sim, 3);
        foreach (var id in (long[])[2, 7, 11])
            sim.World.Delete(Cub(sim, id)); // Flecs moves the last rows into the holes: rows out of SimId order
        Steps(sim, 3);
        _ = Bytes(sim);

        using var loaded = Loaded();

        Assert.Equal(sim.Checksum(), loaded.Checksum());
        TickAlike(sim, loaded, 40);
    }

    [Fact]
    public void A_dead_reference_loads_dead_and_two_dead_ones_stay_apart()
    {
        using var sim = Beasts.New(Data);
        var (gone, other) = (Cub(sim, 7), Cub(sim, 8));
        Mate(sim, 1, gone);
        Mate(sim, 2, other);
        Mate(sim, 3, gone);
        sim.World.Delete(gone);
        sim.World.Delete(other);
        _ = Bytes(sim);

        using var loaded = Loaded();

        var mates = (long[])[1, 2, 3];
        var held = mates.AsValueEnumerable().Select(id => loaded.World.Get<Nest>(Cub(loaded, id)).Mate).ToArray();
        Assert.All(held, mate => Assert.False(mate.IsNone));
        Assert.All(held, mate => Assert.False(loaded.World.IsAlive(mate)));
        Assert.Equal(held[0], held[2]);
        Assert.NotEqual(held[0], held[1]);
        Assert.Equal(sim.Checksum(), loaded.Checksum());
    }

    [Fact]
    public void A_live_reference_loads_as_the_same_unit_name_or_none()
    {
        using var sim = Beasts.New(Data);
        Mate(sim, 1, Cub(sim, 5));
        Mate(sim, 2, sim.Content.CompanionOf(Data.Find<ClanEntry>("wolves")));
        _ = Bytes(sim);

        using var loaded = Loaded();

        Assert.Equal(Cub(loaded, 5), loaded.World.Get<Nest>(Cub(loaded, 1)).Mate);
        Assert.Equal(
            loaded.Content.CompanionOf(Data.Find<ClanEntry>("wolves")),
            loaded.World.Get<Nest>(Cub(loaded, 2)).Mate
        );
        Assert.True(loaded.World.Get<Nest>(Cub(loaded, 3)).Mate.IsNone);
    }

    [Fact]
    public void A_row_holds_what_its_group_says_whatever_its_spawn_gave()
    {
        using var sim = Beasts.New(Data);
        sim.World.Remove<Nest>(Cub(sim, 2)); // a column its spawn gives, lost in play
        sim.World.Set(Cub(sim, 3), new Odds { Count = 4 }); // one its spawn doesn't
        sim.World.Add<Asleep>(Cub(sim, 4)); // a tag
        _ = Bytes(sim);

        using var loaded = Loaded();

        Assert.False(loaded.World.Has<Nest>(Cub(loaded, 2)));
        Assert.Equal(4, loaded.World.Get<Odds>(Cub(loaded, 3)).Count);
        Assert.True(loaded.World.Has<Asleep>(Cub(loaded, 4)));
        Assert.False(loaded.World.Has<Asleep>(Cub(loaded, 5)));
        Assert.Equal(sim.Checksum(), loaded.Checksum());
    }

    // 4 cubs, whose template gives Asleep, then 4 pups, whose template doesn't, spawned by hand as a start spawns them.
    private static Sim Sleepers()
    {
        var sim = new Sim(1, Data, SimStart.Empty, threads: 1);
        Beasts.AddSystems(sim, Data);
        GiveCubsSleep(sim);
        var units = new Entity[4];
        sim.World.Spawn<SimId>(
            sim.Content.PrefabOf(Data.Find<BeastEntry>("cub")),
            units,
            [new(1), new(2), new(3), new(4)]
        );
        sim.World.Spawn<SimId>(
            sim.Content.PrefabOf(Data.Find<BeastEntry>("pup")),
            units,
            [new(5), new(6), new(7), new(8)]
        );
        var state = sim.State.Read();
        state.NextSimId = 9;
        sim.State.Write(state);
        return sim;
    }

    // What a build gives the cubs' template, before any cub spawns: a tag.
    private static void GiveCubsSleep(Sim sim) =>
        sim.World.Add<Asleep>(sim.Content.PrefabOf(Data.Find<BeastEntry>("cub")));

    [Fact]
    public void A_group_changed_in_play_is_spawned_where_it_ends_and_no_row_moves()
    {
        using var sim = Sleepers();
        var clan = sim
            .World.Relationships.AsValueEnumerable()
            .First(static r => r.Name == "Loum::Scope::clan")
            .Relationship;
        foreach (var id in (long[])[1, 2])
        {
            sim.World.Remove<Asleep>(Cub(sim, id)); // a tag its template gives, lost
            sim.World.Remove<Nest>(Cub(sim, id)); // a column it gives, lost
            sim.World.Set(Cub(sim, id), new Odds { Count = 3 }); // a column it doesn't, gained
            sim.World.Add(Cub(sim, id), clan, sim.Content.CompanionOf(Data.Find<ClanEntry>("bears"))); // a pair, replaced
        }
        foreach (var id in (long[])[5, 6])
            sim.World.Add<Asleep>(Cub(sim, id)); // a tag gained
        Steps(sim, 3);
        _ = Bytes(sim);
        var moved = SaveLoader.RowsMoved;

        using var loaded = Loaded(before: GiveCubsSleep);

        Assert.Equal(moved, SaveLoader.RowsMoved); // every unit spawned in the table it ends in
        Assert.Equal(sim.World.TypeOf(Cub(sim, 1)).Length, loaded.World.TypeOf(Cub(loaded, 1)).Length);
        Assert.False(loaded.World.Has<Asleep>(Cub(loaded, 2)));
        Assert.True(loaded.World.Has<Asleep>(Cub(loaded, 3)));
        Assert.True(loaded.World.Has<Asleep>(Cub(loaded, 6)));
        Assert.False(loaded.World.Has<Asleep>(Cub(loaded, 7)));
        Assert.Equal(3, loaded.World.Get<Odds>(Cub(loaded, 2)).Count);
        Assert.Equal(sim.Checksum(), loaded.Checksum());
        TickAlike(sim, loaded, 40);
    }

    [Fact]
    public void A_group_whose_column_names_a_unit_is_spawned_from_its_template_and_moved_once_its_units_are()
    {
        using var sim = Beasts.New(Data);
        sim.World.Set(Cub(sim, 2), Cub(sim, 5), new Odds { Count = 4 }); // a pair on a unit, which a load makes later
        _ = Bytes(sim);
        var moved = SaveLoader.RowsMoved;

        using var loaded = Loaded();

        Assert.Equal(moved + 1, SaveLoader.RowsMoved); // that group's one row
        Assert.Equal(4, loaded.World.Get<Odds>(Cub(loaded, 2), Cub(loaded, 5)).Count);
        Assert.Equal(sim.Checksum(), loaded.Checksum());
        TickAlike(sim, loaded, 40);
    }

    // A build giving the den's companion a chain of the most links there may be, which the file doesn't hold: a cub's pair
    // on it is one too many until the load takes the den's off.
    private static void GiveDenAChain(Sim sim)
    {
        // Prefabs, each based on the one before: links a chain counts, in no table a save walks.
        var above = sim.World.CreatePrefab("chain::p0");
        for (var i = 1; i < Loum.Interop.Native.MaxChain; i++)
            above = sim.World.CreatePrefab($"chain::p{i}", above);
        sim.World.Add(sim.Content.CompanionOf(Data.Find<PlaceEntry>("den")), Clan(sim), above);
    }

    // #96: the build's own entities are fitted before any unit spawns, so the cub's pair meets the den as the file has it.
    [Fact]
    public void A_group_whose_pair_a_build_chain_makes_too_long_is_spawned_shaped_once_the_den_is_fitted()
    {
        using var sim = Beasts.New(Data);
        var den = Data.Find<PlaceEntry>("den");
        sim.World.Add<Asleep>(sim.Content.CompanionOf(den)); // so the save lists it, in a group of its own
        sim.World.Add(Cub(sim, 3), Clan(sim), sim.Content.CompanionOf(den)); // a pair its template doesn't give
        _ = Bytes(sim);
        var groups = SaveLoader.GroupsShaped;
        var moved = SaveLoader.RowsMoved;

        using var loaded = Loaded(before: GiveDenAChain);

        Assert.Equal(groups + 1, SaveLoader.GroupsShaped); // the cub's, shaped...
        Assert.Equal(moved + 1, SaveLoader.RowsMoved); // ...and only the den moved, its link taken off first
        Assert.True(loaded.World.Has(Cub(loaded, 3), Clan(loaded), loaded.Content.CompanionOf(den)));
        Assert.Equal(sim.Checksum(), loaded.Checksum());
    }

    [Fact]
    public void A_group_whose_pair_a_named_row_naming_a_unit_makes_too_long_is_spawned_then_moved_as_before()
    {
        using var sim = Beasts.New(Data);
        var den = Data.Find<PlaceEntry>("den");
        sim.World.Set(sim.Content.CompanionOf(den), Cub(sim, 5), new Odds { Count = 1 }); // fitted once the units are
        sim.World.Add(Cub(sim, 3), Clan(sim), sim.Content.CompanionOf(den)); // a pair its template doesn't give
        _ = Bytes(sim);
        var groups = SaveLoader.GroupsShaped;
        var moved = SaveLoader.RowsMoved;

        using var loaded = Loaded(before: GiveDenAChain);

        Assert.Equal(groups, SaveLoader.GroupsShaped); // refused shaped...
        Assert.Equal(moved + 2, SaveLoader.RowsMoved); // ...so spawned, then moved, after the den, its link taken off
        Assert.True(loaded.World.Has(Cub(loaded, 3), Clan(loaded), loaded.Content.CompanionOf(den)));
        Assert.Equal(1, loaded.World.Get<Odds>(loaded.Content.CompanionOf(den), Cub(loaded, 5)).Count);
        Assert.Equal(sim.Checksum(), loaded.Checksum());
    }

    private static Relationship Clan(Sim sim) =>
        sim.World.Relationships.AsValueEnumerable().First(static r => r.Name == "Loum::Scope::clan").Relationship;

    // Unshaped, the cubs' group spawns as a start does, each cub copying the prefab's sparse value, which the load then
    // takes off. Shaped (#94: every cub gained a tag), the spawn copies none: either way, the file's values alone.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_sparse_value_is_the_files_and_one_a_spawn_copied_from_its_prefab_goes(bool shaped)
    {
        var cub = Data.Find<BeastEntry>("cub");
        using var sim = new Sim(1, Data, SimStart.Empty, threads: 1);
        Beasts.AddSystems(sim, Data);
        var prefab = sim.Content.PrefabOf(cub);
        sim.World.Set(prefab, new Scent { Strength = 9 }); // a prefab's: no save holds it, and each cub spawned copies it
        var cubs = new Entity[8];
        sim.World.Spawn(prefab, cubs, [.. ValueEnumerable.Range(1, cubs.Length).Select(static id => new SimId(id))]);
        var state = sim.State.Read();
        state.NextSimId = cubs.Length + 1;
        sim.State.Write(state);
        foreach (var unit in cubs)
            sim.World.Remove<Scent>(unit); // lost in play, all but two
        sim.World.Set(Cub(sim, 3), new Scent { Strength = 5 });
        sim.World.Set(Cub(sim, 4), Cub(sim, 6), new Scent { Strength = 2 });
        if (shaped)
        {
            foreach (var unit in cubs)
                sim.World.Add<Asleep>(unit);
        }
        _ = Bytes(sim);
        var groups = SaveLoader.GroupsShaped;

        // The build gives the loaded prefab the same before any unit spawns.
        using var loaded = Loaded(before: s => s.World.Set(s.Content.PrefabOf(cub), new Scent { Strength = 9 }));

        Assert.Equal(groups + (shaped ? 1 : 0), SaveLoader.GroupsShaped); // the spawn it's about

        var holders = loaded.World.SparseHolders(loaded.World.Id<Scent>(), Entity.None, sizeof(int)).Holders;
        Assert.Equal(
            new[] { loaded.Content.PrefabOf(cub), Cub(loaded, 3) }
                .AsValueEnumerable()
                .Order(EntityOrder.Instance)
                .ToArray(),
            holders.AsValueEnumerable().Select(static h => new Entity(h)).Order(EntityOrder.Instance).ToArray()
        );
        Assert.Equal(5, loaded.World.Get<Scent>(Cub(loaded, 3)).Strength);
        Assert.Equal(2, loaded.World.Get<Scent>(Cub(loaded, 4), Cub(loaded, 6)).Strength);
        Assert.Equal(sim.Checksum(), loaded.Checksum());
    }

    // By raw id, for a test's comparison alone (D6 holds in the sim).
    private sealed class EntityOrder : IComparer<Entity>
    {
        public static readonly EntityOrder Instance = new();

        public int Compare(Entity x, Entity y) => x.Id.CompareTo(y.Id);
    }

    [Fact]
    public void A_relationship_changed_in_play_loads_as_saved()
    {
        using var sim = Beasts.New(Data);
        var clan = sim
            .World.Relationships.AsValueEnumerable()
            .First(static r => r.Name == "Loum::Scope::clan")
            .Relationship;
        var bears = sim.Content.CompanionOf(Data.Find<ClanEntry>("bears"));
        var wolves = sim.Content.CompanionOf(Data.Find<ClanEntry>("wolves"));
        sim.World.Add(Cub(sim, 3), clan, bears); // exclusive: the wolves' pair its spawn gave goes
        _ = Bytes(sim);

        using var loaded = Loaded();

        Assert.True(loaded.World.Has(Cub(loaded, 3), clan, loaded.Content.CompanionOf(Data.Find<ClanEntry>("bears"))));
        Assert.False(
            loaded.World.Has(Cub(loaded, 3), clan, loaded.Content.CompanionOf(Data.Find<ClanEntry>("wolves")))
        );
        Assert.True(loaded.World.Has(Cub(loaded, 4), clan, loaded.Content.CompanionOf(Data.Find<ClanEntry>("wolves"))));
        Assert.True(sim.World.Has(Cub(sim, 4), clan, wolves));
        Assert.Equal(sim.Checksum(), loaded.Checksum());
    }

    [Fact]
    public void An_entity_of_no_template_with_a_SimId_loads_as_one()
    {
        using var sim = Beasts.New(Data);
        var plain = sim.World.CreateEntity();
        sim.World.Set(plain, new SimId(99));
        sim.World.Set(plain, new Odds { Count = 7 });
        var state = sim.State.Read();
        state.NextSimId = 100;
        sim.State.Write(state);
        _ = Bytes(sim);

        using var loaded = Loaded();

        var found = Cub(loaded, 99);
        Assert.Equal(7, loaded.World.Get<Odds>(found).Count);
        Assert.False(loaded.World.Has<Nest>(found));
        Assert.Equal(sim.Checksum(), loaded.Checksum());
    }

    [Fact]
    public void A_shared_value_changed_in_play_loads_on_its_prefab()
    {
        var wolves = Data.Find<ClanEntry>("wolves");
        using var sim = Beasts.New(Data);
        sim.World.SetShared(sim.Content.PrefabOf(wolves), new Banner { Color = 11 });
        _ = Bytes(sim);

        using var loaded = Loaded();

        Assert.Equal(11, loaded.World.Get<Banner>(loaded.Content.PrefabOf(wolves)).Color);
        Assert.Equal(11, loaded.World.Get<Banner>(Cub(loaded, 1)).Color);
    }

    [Fact]
    public void A_loaded_sim_spawns_its_next_unit_after_every_saved_one()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 2);
        sim.World.Delete(Cub(sim, 8)); // the last: the counter is past it, and past every unit the load spawns
        _ = Bytes(sim);

        using var loaded = Loaded();

        Assert.Equal(9, loaded.State.Read().NextSimId);
    }

    [Fact]
    public void A_loaded_sim_counts_its_spawns_as_the_saved_one_did()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 2);
        sim.World.Delete(Cub(sim, 3)); // spawned, counted, gone: the load spawns one fewer
        Steps(sim, 1);
        _ = Bytes(sim);

        using var loaded = Loaded();

        Assert.Equal(sim.World.Spawned, loaded.World.Spawned); // decision 386: the load's own spawns count as none
    }

    // ---------- refused before anything is built

    [Fact]
    public void A_save_of_terabytes_is_refused_as_too_large_with_nothing_built()
    {
        using (var sim = Beasts.New(Data))
        {
            Steps(sim, TickWithEvents);
            _ = Bytes(sim);
        }
        var path = Forged2Tb();
        var made = World.MadeOnThisThread;

        var load = LoadOf(path);

        Assert.Equal(SaveRefusal.TooLarge, load.Refusal);
        Assert.Null(load.Sim);
        Assert.Equal(made, World.MadeOnThisThread);
    }

    // About 2 TB of events in a file of kilobytes, as s4a's dump test makes it.
    private string Forged2Tb()
    {
        var header = HeaderOf("a.sav");
        var size = header.EventKinds[header.Events[^1].Kind].Size;
        var raw = SaveBlock.MaxSize / size * size;
        const int Blocks = 1024;
        return Forged(
            InFolder("a.sav"),
            "forged.sav",
            h =>
            {
                var events = h.Events.AsValueEnumerable().ToArray();
                events[^1] = events[^1] with
                {
                    Rows = raw / size * Blocks,
                    ThisTick = 0,
                    Blocks = ValueEnumerable.Repeat(new SaveBlockEntry(0, 32, raw), Blocks).ToArray(),
                };
                return h with { Events = events };
            },
            blocks =>
                [
                    .. blocks.AsValueEnumerable().Take(blocks.Length - header.Events[^1].Blocks.Count),
                    .. ValueEnumerable.Repeat(new byte[32], Blocks),
                ]
        );
    }

    [Fact]
    public void A_save_of_another_build_is_refused_with_nothing_built()
    {
        using (var sim = Beasts.New(Data))
            _ = Bytes(sim);
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static h =>
                h with
                {
                    Builds = [.. h.Builds.AsValueEnumerable().Select(static b => b with { Version = "0" })],
                }
        );
        var made = World.MadeOnThisThread;

        Assert.Equal(SaveRefusal.OtherBuild, LoadOf(path).Refusal);
        Assert.Equal(made, World.MadeOnThisThread);
    }

    [Fact]
    public void A_save_of_other_data_is_refused_with_nothing_built()
    {
        using (var sim = Beasts.New(Data))
            _ = Bytes(sim);
        var other = Load(Beasts.Text.Replace("start: 80", "start: 81", StringComparison.Ordinal));
        var made = World.MadeOnThisThread;

        Assert.Equal(
            SaveRefusal.OtherData,
            LoadOf(InFolder("a.sav"), other, sim => Beasts.AddSystems(sim, other)).Refusal
        );
        Assert.Equal(made, World.MadeOnThisThread);
    }

    [Fact]
    public void A_file_that_isnt_a_save_is_refused_with_nothing_built()
    {
        File.WriteAllText(InFolder("a.sav"), "not a save");
        var made = World.MadeOnThisThread;

        Assert.Equal(SaveRefusal.NotASave, LoadOf(InFolder("a.sav")).Refusal);
        Assert.Equal(made, World.MadeOnThisThread);
    }

    // ---------- refused partway, what was built freed

    // A refusal partway: a world was made, and none is left.
    private static void RefusedAndFreed(SaveRefusal expected, Func<SimLoad> load, string? subject = null)
    {
        var made = World.MadeOnThisThread;
        var alive = World.AliveOnThisThread;

        var refused = load();

        Assert.Equal(expected, refused.Refusal);
        Assert.Equal(subject, refused.Subject);
        Assert.Null(refused.Sim);
        Assert.True(World.MadeOnThisThread > made, "Refused before a world was made: not partway.");
        Assert.Equal(alive, World.AliveOnThisThread);
    }

    [Fact]
    public void A_saved_system_with_no_match_is_refused_by_its_name_and_the_sim_freed()
    {
        using (var sim = Beasts.New(Data))
            _ = Bytes(sim);
        var den = Data.Find<PlaceEntry>("den").AsRef;

        RefusedAndFreed(
            SaveRefusal.UnmatchedSystem,
            () => LoadOf(InFolder("a.sav"), systems: sim => sim.Add(setup => new Nesting(setup, den))),
            HatcheryName
        );
    }

    [Fact]
    public void A_system_the_save_holds_nothing_of_is_refused_by_its_name_and_the_sim_freed()
    {
        using (var sim = new Sim(1, Data, Beasts.Start(Data), threads: 1))
        {
            var den = Data.Find<PlaceEntry>("den").AsRef;
            sim.Add(setup => new Nesting(setup, den));
            _ = Bytes(sim);
        }

        RefusedAndFreed(SaveRefusal.UnmatchedSystem, () => LoadOf(InFolder("a.sav")), HatcheryName);
    }

    [Fact]
    public void A_system_whose_stream_the_save_doesnt_hold_is_refused_by_its_name_and_the_sim_freed()
    {
        using (var sim = Beasts.New(Data))
            _ = Bytes(sim);
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static h =>
                h with
                {
                    Streams = [.. h.Streams.AsValueEnumerable().Where(static s => s.System != HatcheryName)],
                }
        );

        RefusedAndFreed(SaveRefusal.UnmatchedSystem, () => LoadOf(path), HatcheryName);
    }

    [Fact]
    public void A_saved_reader_with_no_match_is_refused_by_its_systems_name_and_the_sim_freed()
    {
        using (var sim = Beasts.New(Data))
            _ = Bytes(sim);
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static h =>
                h with
                {
                    Readers = [.. h.Readers, h.Readers.AsValueEnumerable().First(r => r.System == HatcheryName)],
                }
        );

        RefusedAndFreed(SaveRefusal.UnmatchedSystem, () => LoadOf(path), HatcheryName);
    }

    [Fact]
    public void A_reader_past_its_streams_last_event_is_refused_and_the_sim_freed()
    {
        using (var sim = Beasts.New(Data))
        {
            Steps(sim, TickWithEvents);
            _ = Bytes(sim);
        }
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static h =>
                h with
                {
                    Readers = [.. h.Readers.AsValueEnumerable().Select(static r => r with { Seen = r.Seen + 1_000 })],
                }
        );

        RefusedAndFreed(SaveRefusal.HeaderCorrupt, () => LoadOf(path));
    }

    [Fact]
    public void A_reader_of_passes_behind_its_streams_end_is_refused_and_the_sim_freed()
    {
        // A restored stream notes no pass (#88): the effects pass would meet events outside every pass on its first
        // tick.
        using (var sim = Beasts.New(Data))
        {
            Steps(sim, TickWithEvents);
            _ = Bytes(sim);
        }
        Assert.Contains(HeaderOf("a.sav").Readers, static r => IsEffectsZones(r) && r.Seen > 0);
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static h =>
                h with
                {
                    Readers =
                    [
                        .. h
                            .Readers.AsValueEnumerable()
                            .Select(static r => IsEffectsZones(r) ? r with { Seen = r.Seen - 1 } : r),
                    ],
                }
        );

        RefusedAndFreed(SaveRefusal.HeaderCorrupt, () => LoadOf(path));
    }

    private static bool IsEffectsZones(SaveReaderEntry reader) =>
        reader.System == typeof(EffectsSystem).FullName && reader.Kind == SavedLayout.NameOf(typeof(ZoneChanged));

    [Fact]
    public void Two_units_of_one_SimId_are_refused_and_the_sim_freed()
    {
        var start = SimStart.Empty.Spawn(Data.Find<BeastEntry>("cub"), 2).Spawn(Data.Find<BeastEntry>("pup"), 2);
        using (var sim = new Sim(1, Data, start, threads: 1))
        {
            Beasts.AddSystems(sim, Data);
            _ = Bytes(sim);
        }
        var header = HeaderOf("a.sav");
        var ids = Column(header, "Loum::Core::SimId");
        var all = AllBlocks(header);
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static h => h,
            blocks =>
            {
                blocks[Array.IndexOf(all, ids.Blocks[0])] = CompressedRows(
                    MemoryMarshal.AsBytes(((long[])[1, 2, 1, 4]).AsSpan()) // each group in order, a SimId in both
                );
                return blocks;
            }
        );

        RefusedAndFreed(SaveRefusal.BlockCorrupt, () => LoadOf(path));
    }

    [Fact]
    public void A_sim_whose_checksum_isnt_the_files_is_refused_and_freed()
    {
        using (var sim = Beasts.New(Data))
        {
            Steps(sim, 5);
            _ = Bytes(sim);
        }
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static h => h with { ValuesChecksum = h.ValuesChecksum ^ 1 }
        );

        RefusedAndFreed(SaveRefusal.ValuesMismatch, () => LoadOf(path));
    }

    [Fact]
    public void A_SimId_counter_not_past_every_units_is_refused_and_the_sim_freed()
    {
        using (var sim = Beasts.New(Data, cubs: 4))
            _ = Bytes(sim);
        var header = HeaderOf("a.sav");
        var state = Column(header, "Loum::Core::SimState");
        var all = AllBlocks(header);
        byte[] row;
        Assert.Null(SaveFile.Open(InFolder("a.sav"), out var opened));
        using (var file = opened!) // !: no refusal, a file
            Assert.Null(file.ReadBlock(state.Blocks[0], out row));
        BinaryPrimitives.WriteInt64LittleEndian(row.AsSpan(16), 4); // NextSimId, which unit 4 holds
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static h => h,
            blocks =>
            {
                blocks[Array.IndexOf(all, state.Blocks[0])] = CompressedRows(row);
                return blocks;
            }
        );

        RefusedAndFreed(SaveRefusal.BlockCorrupt, () => LoadOf(path));
    }

    [Fact]
    public void A_name_the_data_doesnt_have_is_refused_and_the_sim_freed()
    {
        using (var sim = Beasts.New(Data))
            _ = Bytes(sim);
        // One no group, template, relationship or column names: only the check of the names can see it.
        var header = HeaderOf("a.sav");
        var named = new HashSet<long>();
        foreach (var group in header.Groups)
        {
            named.Add(group.Template);
            named.UnionWith(group.RowCells);
            named.UnionWith(group.Relationships.AsValueEnumerable().Select(static r => r.Target).ToArray());
        }
        named.UnionWith(header.Columns.AsValueEnumerable().Select(static c => c.Target).ToArray());
        var unnamed = ValueEnumerable.Range(0, header.Entities.Count).First(i => !named.Contains(-(i + 1L)));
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

        RefusedAndFreed(SaveRefusal.HeaderCorrupt, () => LoadOf(path));
    }

    // ---------- what a load is asked

    [Fact]
    public void What_AddSystems_throws_comes_out_of_the_load_the_sim_freed()
    {
        using (var sim = Beasts.New(Data))
            _ = Bytes(sim);
        var alive = World.AliveOnThisThread;

        Assert.Throws<NotSupportedException>(() =>
            LoadOf(InFolder("a.sav"), systems: static _ => throw new NotSupportedException())
        );
        Assert.Equal(alive, World.AliveOnThisThread);
    }

    [Fact]
    public void AddSystems_stepping_the_sim_it_was_handed_is_refused()
    {
        using (var sim = Beasts.New(Data))
            _ = Bytes(sim);
        var alive = World.AliveOnThisThread;

        var error = Assert.Throws<InvalidOperationException>(() =>
            LoadOf(InFolder("a.sav"), systems: static sim => sim.Step())
        );
        Assert.Contains("stepped", error.Message);
        Assert.Equal(alive, World.AliveOnThisThread);
    }

    [Fact]
    public void A_loaded_sim_moves_to_the_thread_that_runs_it()
    {
        using (var sim = Beasts.New(Data))
            _ = Bytes(sim);
        Sim? loaded = null;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                loaded = Loaded();
            }
            catch (Exception e)
            {
                error = e; // failed there: rethrown here, failing this test, not the test host
            }
        });
        thread.Start();
        thread.Join();
        if (error is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);

        using var moved = loaded!; // !: the thread loaded it, or threw above
        moved.MoveToCurrentThread();
        moved.Step();
        Assert.Equal(1, moved.Tick);
    }

    [Fact]
    public void A_stream_is_always_within_its_block()
    {
        using var sim = Beasts.New(Data);
        var random = sim.Streams[0].Random;

        for (var draw = 0; draw < 100; draw++)
        {
            _ = random.NextUInt();
            Assert.True(random.Position.Word < SimRandom.BlockWords, $"Word {random.Position.Word} after {draw + 1}.");
        }
    }
}
