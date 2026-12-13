using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;

namespace Loum.Tests.Save;

/// <summary>
/// The load against a forged file, each check of its own reached alone (decisions 392, 400 and 401): XXH64 proves nothing
/// against a forger, so what a header says is checked by what it means, and refused with its reason, nothing left built.
/// And what the build gives that play took away, put back as the save had it.
/// </summary>
public sealed partial class SaveFileTests
{
    // A save of a few cubs, then a copy of it with its header edited, the hashes made to match.
    private string ForgedHeader(Func<SaveHeader, SaveHeader> edit, int cubs = 8)
    {
        using (var sim = Beasts.New(Data, cubs))
            _ = Bytes(sim);
        return Forged(InFolder("a.sav"), "forged.sav", edit);
    }

    private static int Place(SaveHeader header, string name) =>
        ValueEnumerable.Range(0, header.Entities.Count).First(i => header.Entities[i].Whole(header.Keys) == name);

    private static int GroupOf(SaveHeader header, SaveGroupKind kind) =>
        ValueEnumerable.Range(0, header.Groups.Count).First(g => header.Groups[g].Kind == kind);

    private static SaveHeader WithGroup(SaveHeader header, int g, Func<SaveGroupEntry, SaveGroupEntry> edit) =>
        header with
        {
            Groups = [.. header.Groups.AsValueEnumerable().Select((group, i) => i == g ? edit(group) : group)],
        };

    private static byte[] RawBlock(string path, SaveBlockEntry block)
    {
        Assert.Null(SaveFile.Open(path, out var opened));
        using var file = opened!; // !: no refusal, a file
        Assert.Null(file.ReadBlock(block, out var rows));
        return rows;
    }

    // A save whose SimState row is edited, at a.sav's place of it.
    private string WithSimState(Action<byte[]> edit)
    {
        using (var sim = Beasts.New(Data, cubs: 4))
            _ = Bytes(sim);
        var header = HeaderOf("a.sav");
        var state = Column(header, "Loum::Core::SimState");
        var all = AllBlocks(header);
        var row = RawBlock(InFolder("a.sav"), state.Blocks[0]);
        edit(row);
        return Forged(
            InFolder("a.sav"),
            "forged.sav",
            static h => h,
            blocks =>
            {
                blocks[Array.IndexOf(all, state.Blocks[0])] = CompressedRows(row);
                return blocks;
            }
        );
    }

    // ---------- 1: a column's work goes by its rows and its blocks

    [Theory]
    [InlineData(1)]
    [InlineData(7)] // a block ending one run partway and starting the next
    [InlineData(8)] // and a short last block: 301 rows are 37 of 8 and 5
    public void A_column_of_many_small_blocks_is_written_with_a_lookup_a_row(int rowsABlock)
    {
        const int Cubs = 301;
        using var sim = Beasts.New(Data, cubs: Cubs);
        Steps(sim, 2);
        _ = Bytes(sim);
        var header = HeaderOf("a.sav");
        var nest = Column(header, "Loum::TestGame::Nest");
        var size = header.Components[nest.Component].Size;
        var all = AllBlocks(header);
        var rows = RawBlock(InFolder("a.sav"), nest.Blocks[0]);
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            h =>
                h with
                {
                    Columns =
                    [
                        .. h
                            .Columns.AsValueEnumerable()
                            .Select(c =>
                                c.Blocks == nest.Blocks || (c.Component == nest.Component && c.Target == nest.Target)
                                    ? c with
                                    {
                                        Blocks =
                                        [
                                            .. ValueEnumerable
                                                .Range(0, (Cubs + rowsABlock - 1) / rowsABlock)
                                                .Select(b => new SaveBlockEntry(
                                                    0,
                                                    0,
                                                    (long)size * Math.Min(rowsABlock, Cubs - (b * rowsABlock))
                                                )),
                                        ],
                                    }
                                    : c
                            ),
                    ],
                },
            blocks =>
            {
                var at = Array.IndexOf(all, nest.Blocks[0]);
                return
                [
                    .. blocks.AsValueEnumerable().Take(at),
                    .. ValueEnumerable
                        .Range(0, (Cubs + rowsABlock - 1) / rowsABlock)
                        .Select(b =>
                            CompressedRows(
                                rows.AsSpan(b * rowsABlock * size, Math.Min(rowsABlock, Cubs - (b * rowsABlock)) * size)
                            )
                        ),
                    .. blocks.AsValueEnumerable().Skip(at + 1),
                ];
            }
        );
        var tableRows = header.Columns.AsValueEnumerable().Where(static c => !c.Sparse).Sum(static c => c.Rows);
        var before = SaveLoader.RowsLookedUp;

        var load = LoadOf(path);

        using var loaded = load.Sim!; // !: the same values, in more blocks, or the next line fails
        Assert.Null(load.Refusal);
        // A row is looked up once a column and once more where a run ends; every block walking every row would be 90,000.
        Assert.InRange(SaveLoader.RowsLookedUp - before, 1, 2 * tableRows);
        Assert.Equal(sim.Checksum(), loaded.Checksum());
    }

    // ---------- 2: one kind a table

    [Fact]
    public void Two_named_rows_of_other_kinds_shaped_into_one_table_are_refused_not_thrown()
    {
        using var sim = Beasts.New(Data, cubs: 4);
        _ = Bytes(sim);
        var header = HeaderOf("a.sav");
        var key = Place(header, "key traits.grit.value");
        var state = Column(header, "Loum::Core::SimState");
        var place = ValueEnumerable.Range(0, header.Columns.Count).First(c => header.Columns[c] == state);
        var all = AllBlocks(header);
        var row = RawBlock(InFolder("a.sav"), state.Blocks[0]);
        // The key given the sim's own SimState: with no name, as a release drops them, its table would be the sim's.
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            h =>
                h with
                {
                    Groups =
                    [
                        .. h.Groups,
                        new SaveGroupEntry(SaveGroupKind.Plain, 0, [], [], 1, [-(key + 1L)], [place]),
                    ],
                    Columns =
                    [
                        .. h
                            .Columns.AsValueEnumerable()
                            .Select(
                                (c, i) =>
                                    i == place
                                        ? c with
                                        {
                                            Rows = 2,
                                            Blocks = [c.Blocks[0] with { RawSize = 2L * row.Length }],
                                        }
                                        : c
                            ),
                    ],
                },
            blocks =>
            {
                blocks[Array.IndexOf(all, state.Blocks[0])] = CompressedRows([.. row, .. row]);
                return blocks;
            }
        );
        var keyEntity = Named(sim, "key traits.grit.value");
        var simState = sim.World.Id<SimState>();
        var alike = sim
            .World.TypeOf(keyEntity)
            .AsValueEnumerable()
            .Select(static t => (t.First, t.Second))
            .SequenceEqual(
                sim.World.TypeOf(sim.State.Entity)
                    .AsValueEnumerable()
                    .Where(t => t.First != simState)
                    .Select(static t => (t.First, t.Second))
            );

        // Where names keep the two apart, the forged state is whole but not the file's checksum's: there it's the checksum
        // that refuses it, so this check is pinned by the builds that drop names, CI's Release among them.
        RefusedAndFreed(alike ? SaveRefusal.HeaderCorrupt : SaveRefusal.ValuesMismatch, () => LoadOf(path));
    }

    // ---------- 3: what the build gives a named entity, play took away

    [Fact]
    public void A_named_entity_in_no_group_holds_nothing_saved_after_a_load()
    {
        var grit = Data.Stat(new StatKey("grit", "value"));
        using var sim = Beasts.New(Data);
        Steps(sim, 3);
        _ = Bytes(sim);

        // The build gives the key a tag, as one might; the saved sim's had taken it away, so no group lists the key.
        using var loaded = Loaded(before: s => s.World.Add<Asleep>(s.Content.KeyOf(grit)));

        Assert.False(loaded.World.Has<Asleep>(loaded.Content.KeyOf(grit)));
        Assert.Equal(sim.Checksum(), loaded.Checksum());
        TickAlike(sim, loaded, 20);
    }

    // A sim of the test game whose build `prefab` changes the cubs' prefab before 8 cubs spawn by hand, 1 to 8.
    private static Sim ByHand(Action<Sim, Entity> prefab)
    {
        var sim = new Sim(1, Data, SimStart.Empty, threads: 1);
        Beasts.AddSystems(sim, Data);
        var cub = sim.Content.PrefabOf(Data.Find<BeastEntry>("cub"));
        prefab(sim, cub);
        var cubs = new Entity[8];
        sim.World.Spawn(cub, cubs, [.. ValueEnumerable.Range(1, cubs.Length).Select(static id => new SimId(id))]);
        var state = sim.State.Read();
        state.NextSimId = cubs.Length + 1;
        sim.State.Write(state);
        return sim;
    }

    [Fact]
    public void A_tag_the_spawn_gave_and_play_took_away_is_gone_after_a_load()
    {
        static void Sleeping(Sim s, Entity cub) => s.World.Add<Asleep>(cub);
        using var sim = ByHand(Sleeping);
        sim.World.Remove<Asleep>(Cub(sim, 3));
        _ = Bytes(sim);

        using var loaded = Loaded(before: s => Sleeping(s, s.Content.PrefabOf(Data.Find<BeastEntry>("cub"))));

        Assert.False(loaded.World.Has<Asleep>(Cub(loaded, 3)));
        Assert.True(loaded.World.Has<Asleep>(Cub(loaded, 4)));
        Assert.Equal(sim.Checksum(), loaded.Checksum());
    }

    [Fact]
    public void A_pair_of_a_relationship_not_exclusive_the_spawn_gave_and_play_took_away_is_gone_after_a_load()
    {
        static Relationship Liking(Sim s, Entity cub)
        {
            var likes = s.World.CreateRelationship("Test::Likes"); // not exclusive: a pair added replaces none
            s.World.Add(cub, likes, s.Content.CompanionOf(Data.Find<ClanEntry>("wolves")));
            return likes;
        }
        Relationship likes = default;
        using var sim = ByHand((s, cub) => likes = Liking(s, cub));
        var wolves = sim.Content.CompanionOf(Data.Find<ClanEntry>("wolves"));
        sim.World.RemoveId(Cub(sim, 3), sim.World.Pair(likes, wolves));
        _ = Bytes(sim);

        Relationship loadedLikes = default;
        using var loaded = Loaded(before: s =>
            loadedLikes = Liking(s, s.Content.PrefabOf(Data.Find<BeastEntry>("cub")))
        );

        var loadedWolves = loaded.Content.CompanionOf(Data.Find<ClanEntry>("wolves"));
        Assert.False(loaded.World.Has(Cub(loaded, 3), loadedLikes, loadedWolves));
        Assert.True(loaded.World.Has(Cub(loaded, 4), loadedLikes, loadedWolves));
        Assert.Equal(sim.Checksum(), loaded.Checksum());
    }

    // ---------- 4: dead references the cells can hold

    [Fact]
    public void More_dead_references_than_cells_that_can_name_one_are_refused()
    {
        // Within what every row byte would allow, past what the cells that can name the dead do.
        var path = ForgedHeader(h => h with { DeadCount = SaveFile.RowBytes(h) / sizeof(long) });
        var header = HeaderOf("forged.sav");
        Assert.True(header.DeadCount > SaveLoader.DeadCells(header));

        RefusedAndFreed(SaveRefusal.HeaderCorrupt, () => LoadOf(path));
    }

    [Fact]
    public void As_many_dead_references_as_cells_that_can_name_one_load()
    {
        var path = ForgedHeader(h => h with { DeadCount = SaveLoader.DeadCells(h) });

        var load = LoadOf(path);

        using var loaded = load.Sim;
        Assert.Null(load.Refusal); // a count no cell reaches is in no checksum: the dead handles are made, and unused
    }

    // ---------- 5: each check of the header's, alone

    [Fact]
    public void A_seed_that_isnt_its_SimStates_is_refused_and_the_sim_freed() =>
        RefusedAndFreed(SaveRefusal.BlockCorrupt, () => LoadOf(ForgedHeader(static h => h with { Seed = h.Seed + 1 })));

    [Fact]
    public void A_tick_that_isnt_its_SimStates_is_refused_and_the_sim_freed() =>
        RefusedAndFreed(SaveRefusal.BlockCorrupt, () => LoadOf(ForgedHeader(static h => h with { Tick = h.Tick + 1 })));

    [Fact]
    public void A_spawn_count_below_0_is_refused_and_the_sim_freed() =>
        RefusedAndFreed(
            SaveRefusal.BlockCorrupt,
            () => LoadOf(WithSimState(static row => BinaryPrimitives.WriteInt64LittleEndian(row.AsSpan(24), -1)))
        );

    [Fact]
    public void A_streams_word_past_its_block_is_refused_and_the_sim_freed() =>
        RefusedAndFreed(
            SaveRefusal.HeaderCorrupt,
            () =>
                LoadOf(
                    ForgedHeader(static h =>
                        h with
                        {
                            Streams =
                            [
                                .. h
                                    .Streams.AsValueEnumerable()
                                    .Select(static s => s with { Word = SimRandom.BlockWords }),
                            ],
                        }
                    )
                )
        );

    [Fact]
    public void Two_names_of_one_entity_are_refused_and_the_sim_freed()
    {
        using (var sim = Beasts.New(Data))
            _ = Bytes(sim);
        var header = HeaderOf("a.sav");
        var unnamed = Unnamed(header);
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            h =>
                h with
                {
                    Entities =
                    [
                        .. h.Entities.AsValueEnumerable().Select((e, i) => i == unnamed ? SavedText.Of("sim") : e),
                    ],
                }
        );

        RefusedAndFreed(SaveRefusal.HeaderCorrupt, () => LoadOf(path));
    }

    // A name no group, template, relationship or column names.
    private static int Unnamed(SaveHeader header)
    {
        var named = new HashSet<long>();
        foreach (var group in header.Groups)
        {
            named.Add(group.Template);
            named.UnionWith(group.RowCells);
            named.UnionWith(group.Relationships.AsValueEnumerable().Select(static r => r.Target).ToArray());
        }
        named.UnionWith(header.Columns.AsValueEnumerable().Select(static c => c.Target).ToArray());
        return ValueEnumerable.Range(0, header.Entities.Count).First(i => !named.Contains(-(i + 1L)));
    }

    [Fact]
    public void A_named_row_of_another_kind_than_its_group_is_refused_and_the_sim_freed() =>
        RefusedAndFreed(
            SaveRefusal.HeaderCorrupt,
            () =>
                LoadOf(
                    ForgedHeader(h =>
                        WithGroup(
                            h,
                            GroupOf(h, SaveGroupKind.Sim),
                            static g => g with { Kind = SaveGroupKind.Companion }
                        )
                    )
                )
        );

    [Fact]
    public void A_named_group_with_a_template_is_refused_and_the_sim_freed() =>
        RefusedAndFreed(
            SaveRefusal.HeaderCorrupt,
            () =>
                LoadOf(
                    ForgedHeader(h =>
                        WithGroup(
                            h,
                            GroupOf(h, SaveGroupKind.Sim),
                            g => g with { Template = h.Groups[GroupOf(h, SaveGroupKind.Unit)].Template }
                        )
                    )
                )
        );

    [Fact]
    public void A_units_template_that_isnt_a_prefab_is_refused_and_the_sim_freed() =>
        RefusedAndFreed(
            SaveRefusal.HeaderCorrupt,
            () =>
                LoadOf(
                    ForgedHeader(h =>
                        WithGroup(h, GroupOf(h, SaveGroupKind.Unit), g => g with { Template = -(Place(h, "sim") + 1L) })
                    )
                )
        );

    [Theory]
    [InlineData((int)SaveGroupKind.Companion)]
    [InlineData((int)SaveGroupKind.Plain)]
    public void A_group_of_SimIds_of_no_kind_a_capture_gives_them_is_refused_and_the_sim_freed(int kind) =>
        RefusedAndFreed(
            SaveRefusal.HeaderCorrupt,
            () =>
                LoadOf(
                    ForgedHeader(h =>
                        WithGroup(h, GroupOf(h, SaveGroupKind.Unit), g => g with { Kind = (SaveGroupKind)kind })
                    )
                )
        ); // a plain group has no template: this one keeps the cubs'

    [Fact]
    public void SimIds_out_of_order_in_their_group_are_refused_and_the_sim_freed()
    {
        using (var sim = Beasts.New(Data, cubs: 4))
            _ = Bytes(sim);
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
                    MemoryMarshal.AsBytes(((long[])[2, 1, 3, 4]).AsSpan())
                );
                return blocks;
            }
        );

        RefusedAndFreed(SaveRefusal.BlockCorrupt, () => LoadOf(path));
    }

    [Fact]
    public void A_kind_of_event_the_file_doesnt_list_is_refused_and_the_sim_freed() =>
        RefusedAndFreed(
            SaveRefusal.HeaderCorrupt,
            () =>
                LoadOf(
                    ForgedHeader(static h =>
                        h with
                        {
                            Events = [.. h.Events.AsValueEnumerable().Where(e => e.Rows > 0 || e != h.Events[^1])],
                        }
                    )
                )
        );

    [Fact]
    public void A_group_of_no_row_listing_a_prefabs_column_is_refused_and_the_sim_freed() =>
        RefusedAndFreed(
            SaveRefusal.HeaderCorrupt,
            () =>
                LoadOf(
                    ForgedHeader(h =>
                    {
                        var banner = ValueEnumerable
                            .Range(0, h.Columns.Count)
                            .First(c => h.Components[h.Columns[c].Component].Name == "Loum::TestGame::Banner");
                        var units = h.Groups[GroupOf(h, SaveGroupKind.Unit)];
                        // First, so it's the first of the column's holders: none of its rows to set.
                        return h with
                        {
                            Groups = [units with { Rows = 0, Columns = [.. units.Columns, banner] }, .. h.Groups],
                        };
                    })
                )
        );

    [Fact]
    public void A_prefab_listing_a_tables_column_is_refused_and_the_sim_freed()
    {
        using (var sim = Beasts.New(Data, cubs: 4))
            _ = Bytes(sim);
        var header = HeaderOf("a.sav");
        var state = Column(header, "Loum::Core::SimState");
        var place = ValueEnumerable.Range(0, header.Columns.Count).First(c => header.Columns[c] == state);
        var all = AllBlocks(header);
        var row = RawBlock(InFolder("a.sav"), state.Blocks[0]);
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            h =>
                WithGroup(h, GroupOf(h, SaveGroupKind.Prefab), g => g with { Columns = [.. g.Columns, place] }) with
                {
                    Columns =
                    [
                        .. h
                            .Columns.AsValueEnumerable()
                            .Select(
                                (c, i) =>
                                    i == place
                                        ? c with
                                        {
                                            Rows = 2,
                                            Blocks = [c.Blocks[0] with { RawSize = 2L * row.Length }],
                                        }
                                        : c
                            ),
                    ],
                },
            blocks =>
            {
                blocks[Array.IndexOf(all, state.Blocks[0])] = CompressedRows([.. row, .. row]);
                return blocks;
            }
        );

        RefusedAndFreed(SaveRefusal.HeaderCorrupt, () => LoadOf(path)); // a prefab is in no query: a row unwritten
    }

    [Fact]
    public void A_row_holding_a_column_the_file_lists_it_in_no_group_with_is_refused_and_the_sim_freed()
    {
        using (var sim = Beasts.New(Data))
        {
            sim.World.Set(Cub(sim, 3), new Odds { Count = 4 }); // so the file has an Odds column
            _ = Bytes(sim);
        }

        // The game's setup makes an entity holding it, which no capture could have saved.
        RefusedAndFreed(
            SaveRefusal.HeaderCorrupt,
            () =>
                LoadOf(
                    InFolder("a.sav"),
                    systems: static s =>
                    {
                        s.World.Set(s.World.CreateEntity(), new Odds { Count = 1 });
                        Beasts.AddSystems(s, Data);
                    }
                )
        );
    }

    // ---------- 6: the room the loaded sim takes (decision 419)

    // A load checking its room against `memory` bytes, not the machine's.
    private static SimLoad LoadIn(string path, long memory, Action<Sim>? systems = null) =>
        Sim.Load(
            path,
            Data,
            SaveCheck.Strict,
            systems ?? (static sim => Beasts.AddSystems(sim, Data)),
            threads: 0,
            Workers.DefaultRowsPerWorker,
            Sim.DefaultPathWorkers,
            memory
        );

    // What a load of `path` estimates it adds to its sim, loaded with room to spare.
    private static long NeededFor(string path)
    {
        var load = LoadIn(path, long.MaxValue);
        load.Sim?.Dispose();
        Assert.Null(load.Refusal);
        return SaveLoader.LastNeeded;
    }

    [Fact]
    public void A_templates_bytes_a_unit_are_every_column_its_spawned_unit_holds()
    {
        using var sim = Beasts.New(Data, cubs: 2);
        var cub = Cub(sim, 1);
        var held = 0L;
        foreach (var (first, _, size) in sim.World.TypeOf(cub))
        {
            if (sim.World.KindOfId(first) != ComponentKind.Sparse)
                held += size;
        }

        // Saved, fixed and derived columns alike; a shared one, the clan's Banner, read from the prefab.
        Assert.Equal(held, SaveLoader.UnitBytes(sim.World, sim.Content.PrefabOf(Data.Find<BeastEntry>("cub"))));
    }

    [Fact]
    public void A_loads_estimate_is_each_unit_at_its_templates_bytes_and_flecs_sparse_values_and_events_at_theirs_and_the_lookup_its_slots()
    {
        const int Cubs = 16;
        long unit;
        using (var sim = Beasts.New(Data, Cubs))
        {
            Steps(sim, TickWithEvents);
            sim.World.Set(Cub(sim, 1), new Grudge { Against = Cub(sim, 2) });
            sim.World.Set(Cub(sim, 3), new Odds { Count = 4 }); // a [State] its template doesn't hold
            var plain = sim.World.CreateEntity(); // of no template: its columns alone
            sim.World.Set(plain, new SimId(99));
            sim.World.Set(plain, new Odds { Count = 7 });
            var state = sim.State.Read();
            state.NextSimId = Math.Max(state.NextSimId, 100);
            sim.State.Write(state);
            unit = SaveLoader.UnitBytes(sim.World, sim.Content.PrefabOf(Data.Find<BeastEntry>("cub")));
            _ = Bytes(sim);
        }
        var header = HeaderOf("a.sav");
        var values = 0L;
        foreach (var column in header.Columns)
            values += column.Values.AsValueEnumerable().Sum(static b => b.RawSize);
        var events = header
            .Events.AsValueEnumerable()
            .Sum(static e => e.Blocks.AsValueEnumerable().Sum(b => b.RawSize));
        Assert.True(values > 0 && events > 0, "Nothing sparse or no event: neither term is checked.");
        Assert.Equal(
            Cubs,
            header.Groups.AsValueEnumerable().Where(static g => g.Kind == SaveGroupKind.Unit).Sum(static g => g.Rows)
        );

        Assert.Equal(
            (Cubs * (unit + SaveLoader.FlecsEntityBytes))
                + Unsafe.SizeOf<Odds>()
                + (Unsafe.SizeOf<SimId>() + Unsafe.SizeOf<Odds>() + SaveLoader.FlecsEntityBytes) // the plain entity
                + values
                + events
                + (99 * Unsafe.SizeOf<Entity>()), // the SimId lookup, a slot for each id the counter gave (decision 509)
            NeededFor(InFolder("a.sav"))
        );
    }

    [Fact]
    public void A_loads_estimate_leaves_out_a_column_a_group_lost_and_counts_a_moved_groups_template_twice()
    {
        long unit;
        using (var sim = Beasts.New(Data, cubs: 16))
        {
            unit = SaveLoader.UnitBytes(sim.World, sim.Content.PrefabOf(Data.Find<BeastEntry>("cub")));
            _ = Bytes(sim);
        }
        var unchanged = NeededFor(InFolder("a.sav"));
        using (var sim = Beasts.New(Data, cubs: 16))
        {
            sim.World.Remove<Nest>(Cub(sim, 2)); // a [State] its template gives, lost: its spawn doesn't make it (#94)
            sim.World.Set(Cub(sim, 5), Cub(sim, 6), new Odds { Count = 1 }); // naming a unit: spawned, then moved
            _ = Bytes(sim);
        }

        Assert.Equal(
            unchanged - Unsafe.SizeOf<Nest>() + Unsafe.SizeOf<Odds>() + unit, // the moved cub in both tables at once
            NeededFor(InFolder("a.sav"))
        );
    }

    [Fact]
    public void A_save_whose_units_dont_fit_is_refused_as_too_large_with_no_unit_spawned_and_the_sim_freed()
    {
        using (var sim = Beasts.New(Data, cubs: 64))
            _ = Bytes(sim);
        var needed = NeededFor(InFolder("a.sav"));
        var units = needed - (64 * Unsafe.SizeOf<Entity>()); // the lookup's 64 slots aside (decision 509)
        var fits = LoadIn(InFolder("a.sav"), needed);
        fits.Sim?.Dispose();
        Assert.Null(fits.Refusal); // the estimate, its units and its lookup, is the least it loads in
        Assert.True(SaveFile.RowBytes(HeaderOf("a.sav")) < units - 1, "The rows' check would refuse it first.");
        Sim? built = null;

        RefusedAndFreed(
            SaveRefusal.TooLarge,
            () =>
                LoadIn(
                    InFolder("a.sav"),
                    units - 1,
                    s =>
                    {
                        built = s;
                        Beasts.AddSystems(s, Data);
                    }
                )
        );
        Assert.Equal(0, built!.World.Spawned); // !: the load built it
    }

    // ---------- decision 509: the room counts the SimId lookup

    // The saved counter of "a.sav" as SavedLowAndHigh writes it, past 100,000 ids given.
    private const long HighCounter = 100_001;

    // Two saves of the same one cub, id 1: "low.sav" with the counter at 2, and "a.sav" at 100,001, a long game's, many
    // ids given for one alive, whose lookup takes 800,000 bytes (decision 141) once it spawns, far past what its cub
    // takes. What a's units take, read off low's room, and its lookup's.
    private (long Units, long Lookup) SavedLowAndHigh()
    {
        foreach (var (next, name) in ((long, string)[])[(2, "low.sav"), (HighCounter, "a.sav")])
        {
            using var sim = new Sim(1, Data, SimStart.Empty, threads: 1);
            Beasts.AddSystems(sim, Data);
            sim.World.Spawn<SimId>(sim.Content.PrefabOf(Data.Find<BeastEntry>("cub")), new Entity[1], [new(1)]);
            var state = sim.State.Read();
            state.NextSimId = next;
            sim.State.Write(state);
            _ = Bytes(sim, name);
        }
        var slot = Unsafe.SizeOf<Entity>();
        return (NeededFor(InFolder("low.sav")) - slot, (HighCounter - 1) * slot);
    }

    [Fact]
    public void The_room_counts_a_slot_for_every_id_the_saved_counter_gave_beside_the_units()
    {
        _ = SavedLowAndHigh();

        // The same cub at id 1, the counter at 2 or 100,001: the room differs by the slots of the ids given between.
        Assert.Equal(
            (HighCounter - 2) * Unsafe.SizeOf<Entity>(),
            NeededFor(InFolder("a.sav")) - NeededFor(InFolder("low.sav"))
        );
    }

    [Fact]
    public void A_save_whose_units_and_lookup_each_fit_but_not_together_is_refused_as_too_large_with_no_unit_spawned()
    {
        // Either alone fits in the memory given: 800,000 bytes of lookup, and a cub's few thousand.
        var (units, lookup) = SavedLowAndHigh();
        var together = units + lookup;
        var fits = LoadIn(InFolder("a.sav"), together);
        using (var loaded = fits.Sim)
        {
            Assert.Null(fits.Refusal); // with room for both, it loads
            Assert.False(loaded!.SpawnSystem.Find(new SimId(1)).IsNone); // !: no refusal, a sim
        }
        Sim? built = null;

        RefusedAndFreed(
            SaveRefusal.TooLarge,
            () =>
                LoadIn(
                    InFolder("a.sav"),
                    together - 1,
                    s =>
                    {
                        built = s;
                        Beasts.AddSystems(s, Data);
                    }
                )
        );
        Assert.Equal(0, built!.World.Spawned); // !: the load built it
    }

    // A save whose counter is forged to `counter`: its units' ids are below it, so the load's own check passes it, and the
    // lookup would grow to it at the first spawn after the load.
    private string WithCounter(long counter) =>
        WithSimState(row => BinaryPrimitives.WriteInt64LittleEndian(row.AsSpan(16), counter)); // NextSimId

    [Theory]
    [InlineData(1L << 30, 1L << 32)] // 8 GB of lookup against 4
    [InlineData(2_147_483_592L, 1L << 42)] // 17 GB, which fits, but the next id past the most the lookup holds (decision 141)
    public void A_save_whose_counter_is_forged_past_the_memory_or_the_lookup_is_refused_as_too_large_before_any_unit(
        long counter,
        long memory
    )
    {
        var path = WithCounter(counter);
        Sim? built = null;

        RefusedAndFreed(
            SaveRefusal.TooLarge,
            () =>
                LoadIn(
                    path,
                    memory,
                    s =>
                    {
                        built = s;
                        Beasts.AddSystems(s, Data);
                    }
                )
        );
        Assert.Equal(0, built!.World.Spawned); // !: the load built it
    }

    [Theory]
    [InlineData(1L << 30, 1L << 32)]
    [InlineData(2_147_483_592L, 1L << 42)]
    public void Save_info_with_data_says_a_save_whose_counter_is_forged_past_the_memory_or_the_lookup_wouldnt_load(
        long counter,
        long memory
    ) => Assert.Equal(SaveRefusal.TooLarge, SaveInfo.Read(WithCounter(counter), Data, memory).LoadRefusal);

    [Fact]
    public void A_second_SimState_column_is_refused_as_a_corrupt_header_and_the_sim_freed()
    {
        // The sim's row listed in two SimState columns, the second, last, saying a counter past the first's: the room
        // would read the first's and the load write the second's. Refused, as a second SimId column is.
        using (var sim = Beasts.New(Data, cubs: 4))
            _ = Bytes(sim);
        var header = HeaderOf("a.sav");
        var state = Column(header, "Loum::Core::SimState");
        var row = RawBlock(InFolder("a.sav"), state.Blocks[0]);
        BinaryPrimitives.WriteInt64LittleEndian(row.AsSpan(16), 1L << 40); // NextSimId
        var columnBlocks = header
            .Columns.AsValueEnumerable()
            .Sum(static c => c.Targets.Count + c.Blocks.Count + c.Values.Count);
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            h =>
                WithGroup(
                    h with
                    {
                        Columns = [.. h.Columns, state],
                    },
                    GroupOf(h, SaveGroupKind.Sim),
                    g => g with { Columns = [.. g.Columns, h.Columns.Count] }
                ),
            blocks =>
                [
                    .. blocks.AsValueEnumerable().Take(columnBlocks),
                    CompressedRows(row),
                    .. blocks.AsValueEnumerable().Skip(columnBlocks),
                ]
        );

        RefusedAndFreed(SaveRefusal.HeaderCorrupt, () => LoadIn(path, 1L << 42));
    }

    [Fact]
    public void Save_info_with_data_says_a_save_whose_units_and_lookup_each_fit_but_not_together_wouldnt_load()
    {
        var (units, lookup) = SavedLowAndHigh();
        var together = units + lookup;

        Assert.Null(SaveInfo.Read(InFolder("a.sav"), Data, together).LoadRefusal);
        Assert.Equal(SaveRefusal.TooLarge, SaveInfo.Read(InFolder("a.sav"), Data, together - 1).LoadRefusal);
    }

    [Fact]
    public void Dead_references_the_cells_can_hold_but_the_memory_cant_are_refused_as_too_large_and_the_sim_freed()
    {
        var path = ForgedHeader(h => h with { DeadCount = SaveLoader.DeadCells(h) });
        var alive = NeededFor(InFolder("a.sav"));
        var withDead = NeededFor(path);
        var dead = HeaderOf("forged.sav").DeadCount - HeaderOf("a.sav").DeadCount;
        Assert.Equal(alive + (dead * SaveLoader.FlecsEntityBytes), withDead);
        Assert.True(alive <= withDead - 1, "The units alone would be refused.");

        RefusedAndFreed(SaveRefusal.TooLarge, () => LoadIn(path, withDead - 1));
    }
}
