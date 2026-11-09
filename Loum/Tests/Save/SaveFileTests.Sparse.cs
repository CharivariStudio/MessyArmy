using System.Runtime.InteropServices;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;

namespace Loum.Tests.Save;

/// <summary>A sparse component is one column, whatever its targets (decision 403): targets, holders and values, three chunks and one entry in the header.</summary>
public sealed partial class SaveFileTests
{
    private static int[] ScentValues(SaveFile file, SaveColumnEntry column) =>
        [.. MemoryMarshal.Cast<byte, int>(ValuesOf(file, column)).ToArray()];

    private static byte[] ValuesOf(SaveFile file, SaveColumnEntry column)
    {
        var values = new byte[column.Rows * sizeof(int)];
        Assert.Null(file.ReadRows(column.Values, values));
        return values;
    }

    // Decision 403's own example.
    [Fact]
    public void Rows_run_by_target_then_holder_each_with_its_value()
    {
        using var sim = Beasts.New(Data, cubs: 77);
        var (twelve, thirteen) = (Cub(sim, 12), Cub(sim, 13));
        sim.World.Set(Cub(sim, 40), thirteen, new Scent { Strength = 2 }); // not in the order they're read back
        sim.World.Set(Cub(sim, 77), twelve, new Scent { Strength = 1 });
        sim.World.Set(Cub(sim, 40), twelve, new Scent { Strength = 3 });

        using var file = Written(sim);

        var column = Column(file.Header, ScentName);
        Assert.Equal([(12L, 40L), (12L, 77L), (13L, 40L)], SparseRows(file, column));
        Assert.Equal([3, 1, 2], ScentValues(file, column));
    }

    [Fact]
    public void A_value_with_no_target_has_target_cell_0_between_names_and_units()
    {
        using var sim = Beasts.New(Data);
        var (one, two) = (Cub(sim, 1), Cub(sim, 2));
        sim.World.Set(one, two, new Scent { Strength = 1 }); // a unit's: above 0
        sim.World.Set(two, new Scent { Strength = 2 }); // none: 0
        sim.World.Set(one, sim.State.Entity, new Scent { Strength = 3 }); // a name's: below 0

        using var file = Written(sim);

        var column = Column(file.Header, ScentName);
        var names = file.Header.Entities.AsValueEnumerable().Select(e => e.Whole(file.Header.Keys)).ToArray();
        Assert.Equal([(-(Array.IndexOf(names, "sim") + 1L), 1L), (0L, 2L), (2L, 1L)], SparseRows(file, column));
        Assert.Equal([3, 2, 1], ScentValues(file, column));
    }

    [Fact]
    public void A_component_is_one_entry_in_the_header_and_its_pairs_three_chunks()
    {
        using var sim = Beasts.New(Data);
        sim.World.Set(Cub(sim, 1), new Scent { Strength = 1 });
        sim.World.Set(Cub(sim, 1), Cub(sim, 2), new Scent { Strength = 2 });
        sim.World.Set(Cub(sim, 1), Cub(sim, 3), new Scent { Strength = 3 });

        using var file = Written(sim);

        var column = Assert.Single(file.Header.Columns, c => file.Header.Components[c.Component].Name == ScentName);
        Assert.True(column.Sparse);
        Assert.Equal(0, column.Target);
        Assert.Equal(3, column.Rows);
        Assert.Single(column.Targets);
        Assert.Single(column.Blocks);
        Assert.Single(column.Values);
    }

    // A sim with `targets` targets, each an entity of its own, one holder pairing on all.
    private byte[] WithTargets(int targets, string name)
    {
        using var sim = Beasts.New(Data);
        var holder = Cub(sim, 1);
        for (var i = 0; i < targets; i++)
        {
            var target = sim.World.CreateEntity();
            sim.World.Set(target, new SimId(1_000 + i));
            sim.World.Set(holder, target, new Scent { Strength = i });
        }
        return Bytes(sim, name);
    }

    [Fact]
    public void The_header_is_the_same_size_with_10_targets_and_with_10_000()
    {
        Assert.Equal(HeadOf(WithTargets(10, "few.sav")).Length, HeadOf(WithTargets(10_000, "many.sav")).Length);
    }

    [Fact]
    public void Targets_made_in_another_order_give_the_same_bytes()
    {
        byte[] Saved(long first, long second, string name)
        {
            using var sim = Beasts.New(Data);
            var (a, b) = (sim.World.CreateEntity(), sim.World.CreateEntity());
            sim.World.Set(a, new SimId(first));
            sim.World.Set(b, new SimId(second));
            sim.World.Set(Cub(sim, 1), a, new Scent { Strength = (int)first });
            sim.World.Set(Cub(sim, 1), b, new Scent { Strength = (int)second });
            return Bytes(sim, name);
        }

        Assert.Equal(Saved(100, 200, "a.sav"), Saved(200, 100, "b.sav"));
    }

    [Fact]
    public void A_dead_reference_in_a_sparse_value_is_numbered_as_its_row_comes()
    {
        using var sim = Beasts.New(Data);
        var (first, second) = (Cub(sim, 7), Cub(sim, 8));
        sim.World.Set(Cub(sim, 1), Cub(sim, 3), new Grudge { Against = second }); // the later row, written first
        sim.World.Set(Cub(sim, 1), Cub(sim, 2), new Grudge { Against = first });
        sim.World.Delete(first);
        sim.World.Delete(second);

        using var file = Written(sim);

        var column = Column(file.Header, "Loum::TestGame::Grudge");
        Assert.Equal([(2L, 1L), (3L, 1L)], SparseRows(file, column));
        var values = new byte[column.Rows * sizeof(long)];
        Assert.Null(file.ReadRows(column.Values, values));
        var names = file.Header.Entities.Count;
        Assert.Equal([-(names + 1L), -(names + 2L)], MemoryMarshal.Cast<byte, long>(values).ToArray());
    }

    [Fact]
    public void A_dump_says_each_row_of_a_pair_with_its_target_and_one_with_none_alone()
    {
        using var sim = Beasts.New(Data);
        sim.World.Set(Cub(sim, 1), Cub(sim, 2), new Scent { Strength = 5 });
        sim.World.Set(Cub(sim, 3), sim.State.Entity, new Scent { Strength = 6 });
        sim.World.Set(Cub(sim, 4), new Scent { Strength = 7 });
        _ = Bytes(sim);

        var dump = Dump(InFolder("a.sav"));

        Assert.Contains($"column {ScentName}: 3 rows", dump, StringComparison.Ordinal);
        Assert.Contains("  unit 1 of unit 2: Strength=5", dump, StringComparison.Ordinal);
        Assert.Contains("  unit 3 of sim: Strength=6", dump, StringComparison.Ordinal);
        Assert.Contains("  unit 4: Strength=7", dump, StringComparison.Ordinal);
    }

    [Fact]
    public void A_zone_in_a_sparse_row_reads_through_that_rows_target()
    {
        using var sim = Beasts.New(Data);
        var gauge = Named(sim, "gauge traits.calm.value");
        sim.World.Set(Cub(sim, 1), gauge, new Scent { Strength = 1 });
        sim.World.Set(Cub(sim, 2), Cub(sim, 3), new Scent { Strength = 1 }); // a target that's no gauge: only a number
        _ = Bytes(sim);
        var zone = new SavedField("Zone", SavedKind.Zone, 0, sizeof(int), null, null, null);

        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            h =>
                h with
                {
                    Components =
                    [
                        .. h
                            .Components.AsValueEnumerable()
                            .Select(c =>
                                c.Name == ScentName ? new SavedLayout(c.Name, c.Kind, c.Version, c.Size, [zone]) : c
                            ),
                    ],
                }
        );

        var dump = Dump(path);

        Assert.Contains("unit 1 of gauge traits.calm.value: Zone=traits.uneasy", dump, StringComparison.Ordinal);
        Assert.Contains("unit 2 of unit 3: Zone=#0", dump, StringComparison.Ordinal);
    }

    // ---------- what a reader refuses (decision 403)

    [Theory]
    [InlineData(new long[] { 0, 0, 0 }, new long[] { 1, 3, 2 })] // a holder behind the last, under one target
    [InlineData(new long[] { 0, 0, 0 }, new long[] { 1, 2, 2 })] // a row twice
    [InlineData(new long[] { 1, 0, 0 }, new long[] { 1, 2, 3 })] // a target behind the last
    public void Rows_out_of_order_are_refused(long[] targets, long[] holders)
    {
        var path = WithSparseCells(targets, holders);

        Assert.Equal(SaveRefusal.BlockCorrupt, SaveDump.Write(path, TextWriter.Null));
    }

    [Fact]
    public void A_holder_lower_than_the_last_under_a_higher_target_reads()
    {
        var path = WithSparseCells([1, 2, 3], [3, 2, 1]);

        Assert.Null(SaveDump.Write(path, TextWriter.Null));
    }

    // The reader's own check, asked directly: a dump's printing would refuse the cell too, and hide its going.
    [Fact]
    public void A_target_past_the_names_and_dead_references_is_refused()
    {
        var path = WithSparseCells([long.MinValue, 0, 0], [1, 2, 3]);
        Assert.Null(SaveFile.Open(path, out var opened));
        using var file = opened!; // !: no refusal, a file
        var rows = new SaveSparseRows(file, Column(file.Header, ScentName));

        Assert.False(rows.TryNext(out _, out _));
        Assert.Equal(SaveRefusal.BlockCorrupt, rows.Refusal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_block_past_the_files_end_is_said_by_the_rows_whichever_chunk_it_is(bool ofTargets)
    {
        var path = WithSparseCells([0, 0, 0], [1, 2, 3]);
        Assert.Null(SaveFile.Open(path, out var opened));
        using var file = opened!; // !: no refusal, a file
        var column = Column(file.Header, ScentName);
        SaveBlockEntry[] past(IReadOnlyList<SaveBlockEntry> blocks) =>
            [blocks[0] with { Offset = file.Header.FileLength }];
        var broken = ofTargets
            ? column with
            {
                Targets = past(column.Targets),
            }
            : column with
            {
                Blocks = past(column.Blocks),
            };
        var rows = new SaveSparseRows(file, broken);

        Assert.False(rows.TryNext(out _, out _));
        Assert.Equal(SaveRefusal.Truncated, rows.Refusal); // not what a bad cell gets
    }

    [Fact]
    public void Target_and_row_counts_that_differ_are_refused()
    {
        _ = WithSparseCells([0, 0, 0], [1, 2, 3]);

        var path = Forged(
            InFolder("a.sav"),
            "counts.sav",
            static header =>
                header with
                {
                    Columns =
                    [
                        .. header
                            .Columns.AsValueEnumerable()
                            .Select(static c =>
                                c.Sparse
                                    ? c with
                                    {
                                        Targets = [c.Targets[0] with { RawSize = c.Targets[0].RawSize - sizeof(long) }],
                                    }
                                    : c
                            ),
                    ],
                }
        );

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(path).Refusal);
    }

    [Fact]
    public void A_sparse_column_saying_a_target_is_refused()
    {
        _ = WithSparseCells([0, 0, 0], [1, 2, 3]);

        var path = Forged(
            InFolder("a.sav"),
            "target.sav",
            static header =>
                header with
                {
                    Columns =
                    [
                        .. header.Columns.AsValueEnumerable().Select(static c => c.Sparse ? c with { Target = -1 } : c),
                    ],
                }
        );

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(path).Refusal);
    }

    [Fact]
    public void A_second_sparse_column_of_a_component_is_refused()
    {
        _ = WithSparseCells([0, 0, 0], [1, 2, 3]);
        var original = HeaderOf("a.sav");
        var sparse = Column(original, ScentName);
        var all = AllBlocks(original);
        var inColumns = original
            .Columns.AsValueEnumerable()
            .Sum(static c => c.Targets.Count + c.Blocks.Count + c.Values.Count);
        var path = Forged(
            InFolder("a.sav"),
            "twice.sav",
            header => header with { Columns = [.. header.Columns, Column(header, ScentName)] }, // last: no group's place moves
            blocks =>
            {
                // Its three chunks again, where the last column's end.
                var list = new List<byte[]>(blocks);
                list.InsertRange(
                    inColumns,
                    [
                        blocks[Array.IndexOf(all, sparse.Targets[0])],
                        blocks[Array.IndexOf(all, sparse.Blocks[0])],
                        blocks[Array.IndexOf(all, sparse.Values[0])],
                    ]
                );
                return [.. list];
            }
        );

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(path).Refusal);
    }

    [Fact]
    public void A_table_column_with_a_sparse_columns_chunks_is_refused()
    {
        using var sim = Beasts.New(Data, cubs: 1);
        _ = Bytes(sim);
        var original = HeaderOf("a.sav");
        var nest = Column(original, "Loum::TestGame::Nest");
        var place = Array.IndexOf(AllBlocks(original), nest.Blocks[0]);

        var path = Forged(
            InFolder("a.sav"),
            "chunks.sav",
            header =>
                header with
                {
                    Columns =
                    [
                        .. header
                            .Columns.AsValueEnumerable()
                            .Select(c =>
                                c == Column(header, "Loum::TestGame::Nest")
                                    ? c with
                                    {
                                        Targets = [new SaveBlockEntry(0, 0, 0)], // takes no room: only its being there is wrong
                                    }
                                    : c
                            ),
                    ],
                },
            blocks => [.. blocks.AsSpan(0, place), [], .. blocks.AsSpan(place)]
        );

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(path).Refusal);
    }
}
