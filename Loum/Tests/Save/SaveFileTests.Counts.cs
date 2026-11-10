using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;

namespace Loum.Tests.Save;

/// <summary>
/// s5a1's last review: the room check against what a template gives anew, a note counting each unit, value or event once
/// (decision 424), and what a template gave (decision 423) for groups spawned then moved.
/// </summary>
public sealed partial class SaveFileTests
{
    // ---------- decision 419: what a unit keeps

    [Fact]
    public void The_room_check_counts_the_columns_a_template_gives_anew()
    {
        SavedAt(20);
        var edited = Edited(CubsProud);
        long Counted(GameData data, out long unitBytes)
        {
            var load = Tolerant("a.sav", data);
            Assert.True(load.Sim is not null, $"Refused: {load.Refusal}");
            using var loaded = load.Sim;
            unitBytes = SaveLoader.UnitBytes(loaded.World, loaded.Content.PrefabOf(data.Find<BeastEntry>("cub")));
            return SaveLoader.LastNeeded;
        }

        var before = Counted(Data, out var plain);
        var after = Counted(edited, out var proud);

        Assert.True(proud > plain); // pride's columns, each cub's
        Assert.Equal(8 * (proud - plain), after - before); // all of them kept, so all of them counted
    }

    // ---------- decision 424: each unit, value or event once

    [Fact]
    public void A_gone_entity_counts_each_unit_naming_it_once_however_many_ways()
    {
        SavedAt(
            20,
            play: static sim =>
            {
                var pride = PrideKey(sim);
                sim.World.Set(Cub(sim, 1), sim.World.Get<Nest>(Cub(sim, 1)) with { Mate = pride }); // a value
                sim.World.Set(Cub(sim, 1), pride, new Odds { Count = 1 }); // and a column on it
            }
        );

        var load = Tolerant("a.sav", Edited(PrideGone));

        Assert.True(load.Sim is not null, $"Refused: {load.Refusal}");
        using var loaded = load.Sim;
        // Cub 1, and the wolves' companion holding pride's three columns.
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Name, "key traits.pride.value", null, 2));
    }

    [Fact]
    public void A_component_gone_counts_a_unit_holding_two_pairs_of_it_once()
    {
        SavedAt(
            20,
            play: static sim =>
            {
                sim.World.Set(Cub(sim, 1), Cub(sim, 2), new Odds { Count = 1 });
                sim.World.Set(Cub(sim, 1), Cub(sim, 3), new Odds { Count = 2 });
            }
        );
        var path = FromAnotherBuild(static h =>
            WithComponent(
                h,
                "Loum::TestGame::Odds",
                static o => new SavedLayout("Loum::TestGame::Gone", o.Kind, o.Version, o.Size, o.Fields)
            )
        );

        var load = Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data));

        Assert.True(load.Sim is not null, $"Refused: {load.Refusal}");
        using var loaded = load.Sim;
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Component, "Loum::TestGame::Gone", null, 1));
    }

    [Fact]
    public void An_event_dropped_counts_for_no_field_it_held()
    {
        var before = Edited(
            (
                "zones: { uneasy: { from: 0 }, serene: { from: 60 } }",
                "zones: { uneasy: { from: 0 }, serene: { from: 60 }, elated: { from: 75 } }"
            )
        );
        SavedAt(TickWithEvents, before); // every cub just entered elated: every change dropped
        var header = HeaderOf("a.sav");
        var place = KindPlace(header, "Loum::Core::ZoneChanged");
        var entry = header.Events.AsValueEnumerable().First(e => e.Kind == place);
        var size = header.EventKinds[place].Size;
        var all = AllBlocks(header);
        var rows = RawBlock(InFolder("a.sav"), entry.Blocks[0]);
        // As a build whose ZoneChanged held a field more, at its end, wrote it.
        var wide = new byte[entry.Rows * (size + 8)];
        for (var r = 0; r < entry.Rows; r++)
            rows.AsSpan(r * size, size).CopyTo(wide.AsSpan(r * (size + 8)));
        var path = Forged(
            InFolder("a.sav"),
            "wide.sav",
            h =>
                h with
                {
                    ContentHash = h.ContentHash + 1,
                    EventKinds =
                    [
                        .. h
                            .EventKinds.AsValueEnumerable()
                            .Select(k =>
                                k.Name == "Loum::Core::ZoneChanged"
                                    ? new SavedLayout(
                                        k.Name,
                                        null,
                                        k.Version,
                                        size + 8,
                                        [.. k.Fields, new SavedField("Old", SavedKind.I64, size, 8)]
                                    )
                                    : k
                            ),
                    ],
                    Events =
                    [
                        .. h
                            .Events.AsValueEnumerable()
                            .Select(e =>
                                e.Kind == place ? e with { Blocks = [new SaveBlockEntry(0, 0, wide.Length)] } : e
                            ),
                    ],
                },
            blocks =>
            {
                var at = Array.IndexOf(all, entry.Blocks[0]);
                return
                [
                    .. blocks.AsValueEnumerable().Take(at),
                    CompressedRows(wide),
                    .. blocks.AsValueEnumerable().Skip(at + entry.Blocks.Count),
                ];
            }
        );

        var load = Tolerant("wide.sav", Data);

        Assert.True(load.Sim is not null, $"Refused: {load.Refusal}");
        using var loaded = load.Sim;
        var changes = load
            .Report.AsValueEnumerable()
            .First(static n => n.Item == LoadItem.Event && n.Key == "Loum::Core::ZoneChanged");
        Assert.Equal(entry.Rows, changes.Count);
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Field, "Old", "Loum::Core::ZoneChanged"));
        Assert.Equal(
            0,
            load.Report.AsValueEnumerable().First(static n => n.Item == LoadItem.Field && n.Key == "Old").Count
        );
    }

    // ---------- decision 423 for groups spawned then moved

    // Cub 3 spawned from its template then moved: its group names a unit, or its shaped spawn meets a chain too long.
    private static void Moved(Sim sim, bool chain, GameData data)
    {
        if (!chain)
        {
            sim.World.Set(Cub(sim, 3), Cub(sim, 5), new Odds { Count = 1 }); // a pair naming a unit
            return;
        }
        var den = sim.Content.CompanionOf(data.Find<PlaceEntry>("den"));
        sim.World.Set(den, Cub(sim, 5), new Odds { Count = 1 }); // fitted once the units are
        sim.World.Add(Cub(sim, 3), Clan(sim), den);
    }

    private Sim MovedLoad(GameData data, bool chain, out SimLoad load)
    {
        var moved = SaveLoader.RowsMoved;
        var groups = SaveLoader.GroupsShaped;
        load = Sim.Load(
            InFolder("a.sav"),
            data,
            SaveCheck.Tolerant,
            sim =>
            {
                if (chain)
                {
                    // As GiveDenAChain, on this data.
                    var above = sim.World.CreatePrefab("chain::p0");
                    for (var i = 1; i < Loum.Interop.Native.MaxChain; i++)
                        above = sim.World.CreatePrefab($"chain::p{i}", above);
                    sim.World.Add(sim.Content.CompanionOf(data.Find<PlaceEntry>("den")), Clan(sim), above);
                }
                Beasts.AddSystems(sim, data);
            }
        );
        Assert.True(load.Sim is not null, $"Refused: {load.Refusal}");
        Assert.Equal(moved + (chain ? 2 : 1), SaveLoader.RowsMoved); // cub 3 spawned, then moved; and the den
        Assert.Equal(groups, SaveLoader.GroupsShaped); // none shaped: cub 3's refused, or never tried
        return load.Sim;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_stat_newly_given_is_kept_on_a_group_spawned_then_moved(bool chain)
    {
        SavedAt(20, play: sim => Moved(sim, chain, Data));
        var edited = Edited(CubsProud);

        using var loaded = MovedLoad(edited, chain, out var load);

        Assert.True(Proud(loaded, 3, edited));
        Noted(load, new LoadNote(LoadChange.New, LoadItem.Given, PrideValue, "beasts.cub", 8));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_stat_no_longer_given_is_taken_off_a_group_spawned_then_moved(bool chain)
    {
        var before = Edited(CubsProud);
        SavedAt(20, before, play: sim => Moved(sim, chain, before));

        using var loaded = MovedLoad(Data, chain, out var load);

        Assert.False(Proud(loaded, 3, Data));
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Given, PrideValue, "beasts.cub", 8));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_a_unit_lost_in_play_stays_lost_on_a_group_spawned_then_moved(bool chain)
    {
        SavedAt(
            20,
            play: sim =>
            {
                Moved(sim, chain, Data);
                sim.World.Remove<Nest>(Cub(sim, 3));
            }
        );
        var edited = Edited(CubsProud);

        using var loaded = MovedLoad(edited, chain, out _);

        Assert.False(loaded.World.Has<Nest>(Cub(loaded, 3)));
        Assert.True(Proud(loaded, 3, edited));
    }

    // ---------- what the counts cost a forged header

    [Fact]
    public void A_group_a_header_claims_billions_of_rows_of_is_refused_without_counting_them()
    {
        SavedAt(2);
        var path = FromAnotherBuild(static h =>
            h with
            {
                // A tag this build lacks, on a group of no column and the most rows a header may say.
                Tags = [.. h.Tags, "Loum::TestGame::Gone"],
                Groups =
                [
                    .. h.Groups,
                    new SaveGroupEntry(SaveGroupKind.Plain, 0, [h.Tags.Count], [], int.MaxValue, [], []),
                ],
            }
        );
        var clock = System.Diagnostics.Stopwatch.StartNew();

        RefusedAndFreed(SaveRefusal.TooLarge, () => TolerantOf(path)); // the room check's, once its rows are counted by group

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"Took {clock.Elapsed}: rows counted one by one.");
    }

    [Fact]
    public void A_gone_entitys_own_row_and_the_sparse_value_it_held_count_once()
    {
        SavedAt(
            20,
            play: static sim =>
            {
                sim.World.Set(PrideKey(sim), new Odds { Count = 3 }); // a row of its own
                sim.World.Set(PrideKey(sim), new Scent { Strength = 2 }); // and a sparse value it holds
            }
        );

        var load = Tolerant("a.sav", Edited(PrideGone));

        Assert.True(load.Sim is not null, $"Refused: {load.Refusal}");
        using var loaded = load.Sim;
        // Its own row, and the wolves' companion holding pride's columns.
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Name, "key traits.pride.value", null, 2));
    }

    [Fact]
    public void An_event_naming_nothing_of_the_files_is_refused_though_its_zone_is_gone()
    {
        var before = Edited(
            (
                "zones: { uneasy: { from: 0 }, serene: { from: 60 } }",
                "zones: { uneasy: { from: 0 }, serene: { from: 60 }, elated: { from: 75 } }"
            )
        );
        SavedAt(TickWithEvents, before); // every change into elated, gone once loaded on the test game's data
        var header = HeaderOf("a.sav");
        var place = KindPlace(header, "Loum::Core::ZoneChanged");
        var entry = header.Events.AsValueEnumerable().First(e => e.Kind == place);
        var size = header.EventKinds[place].Size;
        var all = AllBlocks(header);
        var rows = RawBlock(InFolder("a.sav"), entry.Blocks[0]);
        BitConverter.TryWriteBytes(rows.AsSpan(0, 8), 999_999L); // its unit, a SimId no unit has
        Assert.Equal(0, rows.Length % size);
        var path = Forged(
            InFolder("a.sav"),
            "nameless.sav",
            static h => h,
            blocks =>
            {
                blocks[Array.IndexOf(all, entry.Blocks[0])] = CompressedRows(rows);
                return blocks;
            }
        );

        RefusedAndFreed(
            SaveRefusal.BlockCorrupt,
            () => Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data))
        );
    }

    [Fact]
    public void A_sparse_component_gone_counts_each_holder_once()
    {
        SavedAt(
            20,
            play: static sim =>
            {
                sim.World.Set(Cub(sim, 3), new Scent { Strength = 5 });
                sim.World.Set(Cub(sim, 3), Cub(sim, 4), new Scent { Strength = 2 }); // a second value, one holder
                sim.World.Set(Cub(sim, 5), new Scent { Strength = 1 });
            }
        );
        var path = FromAnotherBuild(static h =>
            WithComponent(
                h,
                "Loum::TestGame::Scent",
                static o => new SavedLayout("Loum::TestGame::Gone", o.Kind, o.Version, o.Size, o.Fields)
            )
        );

        var load = TolerantOf(path);

        Assert.True(load.Sim is not null, $"Refused: {load.Refusal}");
        using var loaded = load.Sim;
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Component, "Loum::TestGame::Gone", null, 2));
    }
}
