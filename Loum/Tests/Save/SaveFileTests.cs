using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Interop;
using Loum.TestGame;
using Loum.Tests.Support;
using Loum.TestSupport;

namespace Loum.Tests.Save;

/// <summary>
/// A save's file (decisions 377, 383 to 385, 392, 400 and 401): what's taken from a sim, what's written,
/// what can be read back by nothing but the file, and what a broken file is refused as. A load is s4's.
/// </summary>
public sealed partial class SaveFileTests : IDisposable
{
    private static readonly string Assets = Path.Combine(Path.GetTempPath(), "loum-no-assets"); // never written

    private static readonly GameData Data = Load(Beasts.Text);

    private const int TickWithEvents = 2; // every cub's first zone, just entered

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("loum-save-");

    public void Dispose() => _folder.Delete(recursive: true);

    private string InFolder(string name) => Path.Combine(_folder.FullName, name);

    private static GameData Load(string text) =>
        GameData.Load([("beasts.yaml", text)], Loum.TestGame.LoumGame.Definition, Assets).Data!; // !: the game's data has no error

    private static void Steps(Sim sim, int ticks)
    {
        for (var tick = 0; tick < ticks; tick++)
            sim.Step();
    }

    // On the sim's thread: an await would come back on another, which the sim refuses.
    private static void Write(SaveData capture, string path, CancellationToken cancel = default) =>
        capture.WriteAsync(path, cancel).GetAwaiter().GetResult();

    private static void Finish(Task writing) => writing.GetAwaiter().GetResult();

    private static void FailsOnTheFileSystem(Action write)
    {
        var error = Assert.ThrowsAny<Exception>(write);
        Assert.True(error is IOException or UnauthorizedAccessException, error.ToString());
    }

    // Written and read back as bytes, the capture freed.
    private byte[] Bytes(Sim sim, string name = "a.sav")
    {
        using var capture = sim.Capture();
        Write(capture, InFolder(name));
        return File.ReadAllBytes(InFolder(name));
    }

    // Written, and opened to read what's in it.
    private SaveFile Written(Sim sim, string name = "a.sav")
    {
        _ = Bytes(sim, name);
        Assert.Null(SaveFile.Open(InFolder(name), out var file));
        return file!; // !: no refusal, a file
    }

    private static Entity Cub(Sim sim, long id)
    {
        using var query = sim.World.Query().With<SimId>(Access.Read).Build();
        foreach (var chunk in query)
        {
            var ids = chunk.Field<SimId>(0);
            for (var i = 0; i < ids.Length; i++)
            {
                if (ids[i].Value == id)
                    return chunk.Entities[i];
            }
        }
        throw new InvalidOperationException($"No unit {id}.");
    }

    private static SaveColumnEntry Column(SaveHeader header, string component, string? target = null)
    {
        foreach (var column in header.Columns)
        {
            if (header.Components[column.Component].Name != component)
                continue;
            if (target is null || CellName(header, column.Target) == target)
                return column;
        }
        throw new InvalidOperationException($"No column {component} of {target}.");
    }

    private static string CellName(SaveHeader header, long cell) =>
        cell < 0 && -cell <= header.Entities.Count ? header.Entities[(int)(-cell - 1)].Whole(header.Keys) : "";

    private static byte[] Rows(SaveFile file, SaveColumnEntry column, int rowSize)
    {
        var rows = new byte[column.Rows * rowSize];
        Assert.Null(file.ReadRows(column.Blocks, rows));
        return rows;
    }

    private static long[] Ids(SaveFile file) =>
        [
            .. MemoryMarshal
                .Cast<byte, long>(Rows(file, Column(file.Header, "Loum::Core::SimId"), sizeof(long)))
                .ToArray(),
        ];

    private static string Dump(string path)
    {
        using var text = new StringWriter();
        Assert.Null(SaveDump.Write(path, text));
        return text.ToString();
    }

    private static Entity Named(Sim sim, string name)
    {
        var save = sim.DescribeSave();
        return save.Entities.AsValueEnumerable().First(e => e.Name.Whole(save.KeyTable) == name).Entity;
    }

    // A sparse column's rows, each its target's cell and its holder's, as a reader finds them.
    private static (long Target, long Holder)[] SparseRows(SaveFile file, SaveColumnEntry column)
    {
        var rows = new SaveSparseRows(file, column);
        var read = new (long, long)[column.Rows];
        for (var i = 0; i < read.Length; i++)
        {
            Assert.True(rows.TryNext(out var target, out var holder));
            read[i] = (target, holder);
        }
        return read;
    }

    private static long[] Holders(SaveFile file, SaveColumnEntry column) =>
        [.. SparseRows(file, column).AsValueEnumerable().Select(static r => r.Holder)];

    // The holders of one target of a sparse column, by its name.
    private static long[] HoldersOf(SaveFile file, SaveColumnEntry column, string target) =>
        [
            .. SparseRows(file, column)
                .AsValueEnumerable()
                .Where(r => CellName(file.Header, r.Target) == target)
                .Select(static r => r.Holder),
        ];

    // ---------- what's written

    [Fact]
    public void A_written_save_says_its_tick_seed_and_checksum()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 30);

        _ = Bytes(sim);
        var info = SaveInfo.Read(InFolder("a.sav"));

        Assert.Null(info.Refusal);
        Assert.Equal(30, info.Tick);
        Assert.Equal(1UL, info.Seed);
        Assert.Equal(sim.Checksum(), info.Checksum);
        Assert.Equal(0, info.DataVersion);
        Assert.Empty(info.Mods);
        Assert.Contains(info.Builds, static b => b.Assembly == "Loum");
        Assert.Contains(info.Builds, static b => b.Assembly == "Loum.TestGame");
        Assert.Equal(new FileInfo(InFolder("a.sav")).Length, info.Length);
    }

    [Fact]
    public void The_same_content_gives_the_same_hash_and_other_content_another()
    {
        using var sim = Beasts.New(Data);
        using var again = Beasts.New(Load(Beasts.Text));
        using var other = Beasts.New(Load(Beasts.Text.Replace("start: 80", "start: 81", StringComparison.Ordinal)));

        _ = Bytes(sim, "a.sav");
        _ = Bytes(again, "b.sav");
        _ = Bytes(other, "c.sav");

        Assert.Equal(SaveInfo.Read(InFolder("a.sav")).ContentHash, SaveInfo.Read(InFolder("b.sav")).ContentHash);
        Assert.NotEqual(SaveInfo.Read(InFolder("a.sav")).ContentHash, SaveInfo.Read(InFolder("c.sav")).ContentHash);
    }

    [Fact]
    public void The_same_state_gives_the_same_bytes_at_1_and_4_threads()
    {
        byte[] Run(int threads, string name)
        {
            using var sim = SimColumns.NewSplit(1, Data, Beasts.Start(Data, 64), threads, rowsPerWorker: 4);
            Beasts.AddSystems(sim, Data);
            Steps(sim, TickWithEvents);
            return Bytes(sim, name);
        }

        var one = Run(1, "one.sav");
        var four = Run(4, "four.sav");

        Assert.Equal(one, four);
        Assert.Null(SaveFile.Open(InFolder("four.sav"), out var opened));
        using var file = opened!; // !: no refusal, a file
        Assert.Contains(file.Header.Events, static e => e.Rows > 0); // what workers merge
    }

    [Fact]
    public void The_same_state_gives_the_same_checksum_and_a_later_tick_another()
    {
        using var first = Beasts.New(Data);
        using var second = Beasts.New(Data);
        Steps(first, 90);
        Steps(second, 90);

        Assert.Equal(first.Checksum(), second.Checksum());
        Assert.Equal(first.Checksum(), first.Checksum());
        var before = first.Checksum();
        first.Step();
        Assert.NotEqual(before, first.Checksum());
    }

    [Fact]
    public void A_second_save_of_one_state_is_the_same_bytes()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 90);

        var first = Bytes(sim, "a.sav");
        var second = Bytes(sim, "b.sav");

        Assert.Equal(first, second);
    }

    [Fact]
    public void Taking_a_save_changes_nothing()
    {
        using var saved = Beasts.New(Data);
        using var plain = Beasts.New(Data);
        for (var tick = 1; tick <= 170; tick++)
        {
            saved.Step();
            plain.Step();
            if (tick == 40)
            {
                // A spawn between two ticks: the capture writes SimState.Spawned, the value the next tick writes
                // anyway (decision 383's note), so the two can differ only until that tick's end.
                foreach (var sim in (Sim[])[saved, plain])
                {
                    var unit = sim.World.Spawn(sim.Content.PrefabOf(Data.Find<BeastEntry>("pup")));
                    sim.World.Set(unit, new SimId(99));
                }
            }
            if (tick % 17 == 0 || tick == 40)
            {
                _ = saved.Checksum();
                _ = Bytes(saved);
            }
            if (tick % 34 == 0)
                Assert.Equal(plain.Checksum(), saved.Checksum());
        }

        SimColumns.Of(saved).RequireSame(SimColumns.Of(plain), "after a run taking saves");
        Assert.Equal(plain.Checksum(), saved.Checksum());
    }

    [Fact]
    public void Every_saved_list_is_in_the_file_and_nothing_derived()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 5);
        var save = sim.DescribeSave();
        using var file = Written(sim);

        var listed = file.Header.Components.AsValueEnumerable().Select(static c => c.Name).ToArray();
        Assert.Equal(save.Components.AsValueEnumerable().Select(static c => c.Name).ToArray(), listed);
        foreach (var saved in sim.World.Saved)
            Assert.Contains(saved.Name, listed);
        Assert.DoesNotContain(file.Header.Components, static c => c.Kind == ComponentKind.Derived);
        Assert.Contains("Loum::Ecs::StatValue", listed);
        Assert.DoesNotContain("Loum::Ecs::StatQ", listed);
        Assert.DoesNotContain("Loum::Ecs::OwnMods", listed);
    }

    // A row as SimColumns reads it: all words, or each field as a long, a position as the index it's one above.
    private static long[] Decoded(SavedLayout layout, ReadOnlySpan<byte> row, int want)
    {
        if (want * sizeof(long) == layout.Size)
        {
            var words = new long[want];
            for (var i = 0; i < want; i++)
                words[i] = BinaryPrimitives.ReadInt64LittleEndian(row[(i * sizeof(long))..]);
            return words;
        }
        var fields = new long[layout.Fields.Count];
        for (var i = 0; i < fields.Length; i++)
        {
            var field = layout.Fields[i];
            var at = row.Slice(field.Offset, field.Width);
            fields[i] = field.Kind switch
            {
                SavedKind.Bool or SavedKind.U8 => at[0],
                SavedKind.I8 => (sbyte)at[0],
                SavedKind.I16 => BinaryPrimitives.ReadInt16LittleEndian(at),
                SavedKind.U16 => BinaryPrimitives.ReadUInt16LittleEndian(at),
                SavedKind.I32 => BinaryPrimitives.ReadInt32LittleEndian(at),
                SavedKind.U32 => BinaryPrimitives.ReadUInt32LittleEndian(at),
                SavedKind.Ref or SavedKind.Gauge or SavedKind.Zone or SavedKind.Effect =>
                    BinaryPrimitives.ReadInt32LittleEndian(at) - 1,
                _ => BinaryPrimitives.ReadInt64LittleEndian(at),
            };
        }
        return fields;
    }

    // A value this test set, as its row reads, an Entity in it holding the cell it's saved as.
    private static long[] Fields<T>(SavedLayout layout, T value)
        where T : unmanaged => Decoded(layout, MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)), -1);

    [Fact]
    public void Every_saved_column_of_a_sim_is_in_the_file_each_pair_its_own_with_its_values()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 90);
        var (first, second) = (Cub(sim, 1), Cub(sim, 2));
        var wolves = Named(sim, "companion clans.wolves");
        sim.World.Set(
            first,
            new Pace
            {
                Gait = Gait.Run,
                Stride = new Stride { Length = 3, Worn = 4 },
                Santé = 5,
            }
        );
        sim.World.Set(
            second,
            new Couples
            {
                Head = 1,
                Wide = new Couple<byte, long> { First = 2, Second = 3 },
                Last = 4,
            }
        );
        var odds = new Odds
        {
            Letter = 'x',
            Small = new Small { A = 1, B = 2 },
            Count = 3,
            Owner = new SimId(4),
            Last = 5,
        };
        sim.World.Set(first, odds);
        sim.World.Set(second, new Scent { Strength = 6 }); // no target
        sim.World.Set(first, wolves, new Scent { Strength = 7 }); // a name's
        sim.World.Set(second, first, new Scent { Strength = 8 }); // a unit's
        sim.World.Set(first, new Grudge { Against = second });
        sim.World.Set(wolves, second, new Grudge { Against = wolves });
        var expected = SimColumns.Of(sim).Rows.AsValueEnumerable().Where(static r => !r.Derived).ToArray();
        Assert.NotEmpty(expected);
        using var file = Written(sim);
        var header = file.Header;
        var save = sim.DescribeSave();
        var named = new Dictionary<Entity, long>();
        for (var i = 0; i < header.Entities.Count; i++)
            named[save.Entities[i].Entity] = -(i + 1L);
        long CellOf(Entity entity) =>
            entity.IsNone ? 0
            : named.TryGetValue(entity, out var cell) ? cell
            : sim.World.Get<SimId>(entity).Value;
        var ids = Ids(file);
        var firstId = new long[header.Groups.Count];
        for (var g = 1; g < firstId.Length; g++)
            firstId[g] = firstId[g - 1] + (header.Groups[g - 1].RowCells.Count > 0 ? 0 : header.Groups[g - 1].Rows);

        // Each row of the file by its component's short name, its pair's target and whose it is.
        var inFile = new Dictionary<(string, long, long), byte[]>(); // looked up only (D2)
        var layouts = new Dictionary<string, SavedLayout>(StringComparer.Ordinal); // looked up only (D2)
        for (var c = 0; c < header.Columns.Count; c++)
        {
            var column = header.Columns[c];
            var layout = header.Components[column.Component];
            var name = layout.Name[(layout.Name.LastIndexOf(':') + 1)..];
            layouts[name] = layout;
            var cells = new List<(long Target, long Holder)>();
            if (column.Sparse)
            {
                cells.AddRange(SparseRows(file, column));
            }
            else
            {
                for (var g = 0; g < header.Groups.Count; g++)
                {
                    var group = header.Groups[g];
                    if (!group.Columns.AsValueEnumerable().Contains(c))
                        continue;
                    for (var r = 0; r < group.Rows; r++)
                        cells.Add((column.Target, group.RowCells.Count > 0 ? group.RowCells[r] : ids[firstId[g] + r]));
                }
            }
            var rows = new byte[column.Rows * layout.Size];
            Assert.Null(file.ReadRows(column.Sparse ? column.Values : column.Blocks, rows));
            for (var r = 0; r < cells.Count; r++)
            {
                var key = (name, cells[r].Target, cells[r].Holder);
                inFile.Add(key, rows.AsSpan(r * layout.Size, layout.Size).ToArray());
            }
        }

        var found = new HashSet<(string, long, long)>(); // looked up only (D2)
        void Holds(string column, long target, long holder, long[] values)
        {
            var key = (column, target, holder);
            Assert.True(found.Add(key), $"{key} twice in what's expected.");
            Assert.True(inFile.TryGetValue(key, out var bytes), $"No {key} in the file.");
            Assert.Equal(
                values,
                Decoded(layouts[column], bytes, values.Length == layouts[column].Fields.Count ? -1 : values.Length)
            );
        }

        foreach (var row in expected)
            Holds(row.Column, CellOf(row.Target), CellOf(row.Entity), row.Values);
        // What SimColumns doesn't read: the sim's own row, and each of the test game's.
        var state = sim.World.Get<SimState>(sim.State.Entity);
        Holds(nameof(SimState), 0, CellOf(sim.State.Entity), Fields(layouts[nameof(SimState)], state));
        foreach (var id in (long[])[1, 2, 3, 4, 5, 6, 7, 8])
        {
            var unit = Cub(sim, id);
            Holds(nameof(Nest), 0, id, Fields(layouts[nameof(Nest)], sim.World.Get<Nest>(unit)));
            Holds("Tags", 0, id, [0]); // decision 513: the test game's job layers' bits, held as bits, none set
        }
        Holds(nameof(Pace), 0, CellOf(first), Fields(layouts[nameof(Pace)], sim.World.Get<Pace>(first)));
        Holds(nameof(Couples), 0, CellOf(second), Fields(layouts[nameof(Couples)], sim.World.Get<Couples>(second)));
        Holds(nameof(Odds), 0, CellOf(first), Fields(layouts[nameof(Odds)], odds));
        Holds(nameof(Banner), 0, CellOf(Named(sim, "prefab clans.wolves")), [7]); // as the data says
        Holds(nameof(Banner), 0, CellOf(Named(sim, "prefab clans.bears")), [3]);
        Holds(nameof(Scent), 0, CellOf(second), [6]);
        Holds(nameof(Scent), CellOf(wolves), CellOf(first), [7]);
        Holds(nameof(Scent), CellOf(first), CellOf(second), [8]);
        Holds(nameof(Grudge), 0, CellOf(first), [CellOf(second)]);
        Holds(nameof(Grudge), CellOf(second), CellOf(wolves), [CellOf(wolves)]);

        // And the other way: nothing else is in the file.
        var extra = inFile.Keys.AsValueEnumerable().Where(k => !found.Contains(k)).ToArray();
        Assert.True(extra.Length == 0, $"In the file, and in no column read here: {string.Join(", ", extra)}");
    }

    [Fact]
    public void The_header_holds_the_table_of_keys_with_its_owners_and_each_name_with_its_holes()
    {
        using var sim = Beasts.New(Data);
        var save = sim.DescribeSave();
        using var file = Written(sim);

        Assert.Equal(save.KeyTable, file.Header.Keys);
        var bits = file
            .Header.Components.AsValueEnumerable()
            .First(static c => c.Name == "Loum::Traits")
            .Fields[0]
            .Bits!; // !: its one field holds bits
        var line = bits.AsValueEnumerable()
            .First(t => t.Whole(file.Header.Keys).StartsWith("threshold", StringComparison.Ordinal));
        Assert.Contains(line.Parts, static part => part.Keys is not null);
        var effects = file.Header.Effects.AsValueEnumerable().Select(t => t.Whole(file.Header.Keys)).ToArray();
        Assert.Equal(save.Effects.AsValueEnumerable().Select(t => t.Whole(save.KeyTable)).ToArray(), effects);
    }

    [Fact]
    public void A_rename_of_one_line_reads_through_a_read_save()
    {
        using var sim = Beasts.New(Data);
        using var file = Written(sim);

        var keys = file.Header.Keys.AsValueEnumerable().ToArray();
        var line = Array.FindIndex(keys, static k => k.Text == "scarred");
        keys[line] = keys[line] with { Text = "scar" };

        Assert.Contains(
            "beasts.cub.on_enter_traits.uneasy add traits [traits.scar]",
            file.Header.Effects.AsValueEnumerable().Select(t => t.Whole(keys)).ToArray()
        );
    }

    [Fact]
    public void A_per_stat_field_writes_its_text_and_no_second_copy()
    {
        using var sim = Beasts.New(Data);
        using var file = Written(sim);

        var mods = file.Header.Components.AsValueEnumerable().First(static c => c.Name == "Loum::PassedMods");
        var grit = mods
            .Fields.AsValueEnumerable()
            .First(f => f.Text?.Whole(file.Header.Keys) == "traits.grit.value.value_flat");

        Assert.Equal("<stat>.value_flat", grit.Name);
    }

    [Fact]
    public void Columns_hold_what_the_sim_holds_in_SimId_order()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 20);
        var calm = sim.Content.KeyOf(Data.Stat(new StatKey("calm", "value")));
        for (var id = 1L; id <= 8; id++)
            sim.World.Set(Cub(sim, id), calm, new StatValue { Value = (int)(id * 100) });
        using var file = Written(sim);

        Assert.Equal([1L, 2, 3, 4, 5, 6, 7, 8], Ids(file));
        var values = MemoryMarshal.Cast<byte, int>(
            Rows(file, Column(file.Header, "Loum::Ecs::StatValue", "key traits.calm.value"), sizeof(int))
        );
        Assert.Equal([100, 200, 300, 400, 500, 600, 700, 800], values.ToArray());
    }

    [Fact]
    public void Rows_out_of_SimId_order_are_written_in_it_through_a_permutation()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 2);
        var calm = sim.Content.KeyOf(Data.Stat(new StatKey("calm", "value")));
        for (var id = 1L; id <= 8; id++)
            sim.World.Set(Cub(sim, id), calm, new StatValue { Value = (int)(id * 100) });

        sim.World.Delete(Cub(sim, 2)); // the last row moves into its place

        using var query = sim.World.Query().With<SimId>(Access.Read).Build();
        foreach (var chunk in query)
            Assert.NotEqual(3, chunk.Field<SimId>(0)[1].Value); // the table's order isn't SimId's
        using var file = Written(sim);
        Assert.Equal([1L, 3, 4, 5, 6, 7, 8], Ids(file));
        var values = MemoryMarshal.Cast<byte, int>(
            Rows(file, Column(file.Header, "Loum::Ecs::StatValue", "key traits.calm.value"), sizeof(int))
        );
        Assert.Equal([100, 300, 400, 500, 600, 700, 800], values.ToArray());
    }

    [Fact]
    public void How_rows_got_out_of_order_changes_no_checksum()
    {
        using var first = Beasts.New(Data);
        using var second = Beasts.New(Data);
        Steps(first, 2);
        Steps(second, 2);

        first.World.Delete(Cub(first, 2));
        first.World.Delete(Cub(first, 5));
        second.World.Delete(Cub(second, 5));
        second.World.Delete(Cub(second, 2));

        Assert.Equal(first.Checksum(), second.Checksum());
    }

    [Fact]
    public void The_order_tables_came_to_be_changes_no_byte()
    {
        using var first = Beasts.New(Data);
        using var second = Beasts.New(Data);
        first.World.Set(Cub(first, 1), new Pace());
        first.World.Set(Cub(first, 2), new Odds());
        second.World.Set(Cub(second, 2), new Odds());
        second.World.Set(Cub(second, 1), new Pace());

        Assert.Equal(Bytes(first, "a.sav"), Bytes(second, "b.sav"));
    }

    [Fact]
    public void Two_sims_told_apart_only_by_a_sparse_pairs_target_give_different_checksums()
    {
        using var first = Beasts.New(Data);
        using var second = Beasts.New(Data);
        first.World.Set(
            Cub(first, 1),
            Named(first, "source beasts.cub.on_enter_traits.uneasy add traits.scarred"),
            new Stacks { Count = 1 }
        );
        second.World.Set(
            Cub(second, 1),
            Named(second, "source clans.on_enter_traits.serene add traits.grit.value flat"),
            new Stacks { Count = 1 }
        );

        Assert.NotEqual(first.Checksum(), second.Checksum());
    }

    [Fact]
    public void Two_sims_told_apart_only_by_a_table_pairs_target_give_different_checksums()
    {
        using var first = Beasts.New(Data);
        using var second = Beasts.New(Data);
        first.World.Set(Cub(first, 1), first.State.Entity, new Nest());
        second.World.Set(Cub(second, 1), second.Content.CompanionOf(Data.Find<ClanEntry>("wolves")), new Nest());

        Assert.NotEqual(first.Checksum(), second.Checksum());
    }

    [Fact]
    public void One_state_through_another_history_gives_the_same_bytes()
    {
        using var first = Beasts.New(Data);
        using var second = Beasts.New(Data);
        var source = "source beasts.cub.on_enter_traits.uneasy add traits.scarred";
        foreach (var sim in (Sim[])[first, second])
        {
            for (var id = 1L; id <= 4; id++)
                sim.World.Set(Cub(sim, id), Named(sim, source), new Stacks { Count = (int)id });
        }

        // A holder removed and given it again goes last in Flecs' own list of them.
        second.World.Remove<Stacks>(Cub(second, 1), Named(second, source));
        second.World.Set(Cub(second, 1), Named(second, source), new Stacks { Count = 1 });

        Assert.Equal(Bytes(first, "a.sav"), Bytes(second, "b.sav"));
    }

    [Theory]
    [InlineData(4, 4)]
    [InlineData(255, 255)] // Blosc2's most
    [InlineData(256, 8)]
    [InlineData(258, 1)]
    public void A_blocks_width_is_its_rows_up_to_what_Blosc2_takes(int rowSize, int width)
    {
        Assert.Equal(width, SaveFormat.ChunkWidth(rowSize));
    }

    [Fact]
    public void A_list_read_from_a_save_names_no_component_of_a_world()
    {
        using var world = new World();
        var read = new SavedLayout("Read::Back", ComponentKind.State, 1, 4, []);

        Assert.Contains("came from a save", Assert.Throws<InvalidOperationException>(() => read.IdIn(world)).Message);
    }

    [Fact]
    public void A_structs_padding_is_written_as_zeros()
    {
        using var sim = Beasts.New(Data);
        var nest = sim.World.Get<Nest>(Cub(sim, 1));
        var bytes = MemoryMarshal.AsBytes(new Span<Nest>(ref nest));
        bytes.Slice(4, 4).Fill(0xFF); // after Home
        bytes[21..].Fill(0xFF); // after Warm
        sim.World.Set(Cub(sim, 1), nest);

        using var file = Written(sim);

        var rows = Rows(file, Column(file.Header, "Loum::TestGame::Nest"), 24);
        Assert.Equal(new byte[4], rows.AsSpan(4, 4).ToArray());
        Assert.Equal(new byte[3], rows.AsSpan(21, 3).ToArray());
    }

    [Fact]
    public void A_group_says_what_its_table_is()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 2);
        sim.World.Add<Asleep>(Cub(sim, 3));
        using var file = Written(sim);

        var header = file.Header;
        Assert.Equal(2, header.Groups.AsValueEnumerable().Count(static g => g.Kind == SaveGroupKind.Unit));
        var first = header.Groups[0];
        Assert.Equal(SaveGroupKind.Unit, first.Kind);
        Assert.Equal("prefab beasts.cub", CellName(header, first.Template));
        Assert.Equal(7, first.Rows);
        Assert.Empty(first.Tags);
        var asleep = header.Groups[1];
        Assert.Equal(1, asleep.Rows);
        Assert.Equal(["Loum::TestGame::Asleep"], asleep.Tags.AsValueEnumerable().Select(t => header.Tags[t]).ToArray());
        Assert.Contains(("Loum::Type", "companion beasts.cub"), Links(header, first));
        Assert.Contains(("Loum::Scope::clan", "companion clans.wolves"), Links(header, first));
        Assert.Contains(header.Groups, static g => g.Kind == SaveGroupKind.Companion);
        var sims = header.Groups.AsValueEnumerable().Where(static g => g.Kind == SaveGroupKind.Sim).ToArray();
        Assert.Equal("sim", CellName(header, Assert.Single(Assert.Single(sims).RowCells)));
    }

    private static (string, string)[] Links(SaveHeader header, SaveGroupEntry group) =>
        [
            .. group
                .Relationships.AsValueEnumerable()
                .Select(r => (header.Relationships[r.Relationship], CellName(header, r.Target))),
        ];

    [Fact]
    public void An_entity_from_no_template_with_a_SimId_is_a_plain_group_in_SimId_order()
    {
        using var sim = Beasts.New(Data);
        var plain = sim.World.CreateEntity();
        sim.World.Set(plain, new SimId(99));
        sim.World.Set(plain, new Nest { Eggs = 5 });
        using var file = Written(sim);

        var header = file.Header;
        var group = Assert.Single(header.Groups, static g => g.Kind == SaveGroupKind.Plain);
        Assert.Equal((0L, 1L), (group.Template, group.Rows));
        Assert.Empty(group.RowCells);
        Assert.Equal(99, Ids(file)[^1]); // after the units: groups run by first SimId
        Assert.Contains("unit 99: Home=none Mate=none Eggs=5", Dump(InFolder("a.sav")), StringComparison.Ordinal);
    }

    [Fact]
    public void Groups_of_units_run_by_first_SimId_and_keyed_ones_by_name()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 2);
        sim.World.Add<Asleep>(Cub(sim, 1));
        using var file = Written(sim);

        var header = file.Header;
        Assert.Equal(1, header.Groups[0].Rows); // unit 1's table, the sleeper's
        Assert.Equal(7, header.Groups[1].Rows);
        var keyed = header
            .Groups.AsValueEnumerable()
            .Where(static g => g.RowCells.Count > 0)
            .Select(g => CellName(header, g.RowCells[0]))
            .ToArray();
        Assert.Equal(keyed.AsValueEnumerable().Order(StringComparer.Ordinal).ToArray(), keyed);
        foreach (var group in header.Groups)
        {
            string[] names = [.. group.RowCells.AsValueEnumerable().Select(c => CellName(header, c))];
            Assert.Equal(names.AsValueEnumerable().Order(StringComparer.Ordinal).ToArray(), names);
        }
    }

    [Fact]
    public void A_prefab_group_holds_its_shared_state_and_nothing_else()
    {
        using var sim = Beasts.New(Data);
        var wolves = sim.Content.PrefabOf(Data.Find<ClanEntry>("wolves"));
        sim.World.SetShared(wolves, new Banner { Color = 11 });
        using var file = Written(sim);

        var header = file.Header;
        var prefabs = header.Groups.AsValueEnumerable().Where(static g => g.Kind == SaveGroupKind.Prefab).ToArray();
        Assert.NotEmpty(prefabs);
        foreach (var group in prefabs)
        {
            Assert.Equal(1, group.Rows);
            Assert.All(
                group.Columns,
                c => Assert.Equal(ComponentKind.SharedState, header.Components[header.Columns[c].Component].Kind)
            );
        }
        var column = Column(header, "Loum::TestGame::Banner");
        var colors = MemoryMarshal.Cast<byte, long>(Rows(file, column, sizeof(long))).ToArray();
        var names = prefabs.AsValueEnumerable().Select(g => CellName(header, g.RowCells[0])).ToArray();
        Assert.Equal(11, colors[Array.IndexOf(names, "prefab clans.wolves")]);
    }

    [Fact]
    public void A_save_holds_each_systems_stream_and_each_readers_place()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 90);
        using var file = Written(sim);

        var nesting = file.Header.Streams.AsValueEnumerable().First(static s => s.System == "Loum.TestGame.Nesting");
        Assert.Equal(sim.Streams[0].Random.Position, (nesting.Block, nesting.Word));
        Assert.Equal(
            [.. sim.DescribeSave().Readers.AsValueEnumerable().Select(static r => (r.System, r.Kind))],
            file.Header.Readers.AsValueEnumerable().Select(static r => (r.System, r.Kind)).ToArray()
        );
        Assert.Contains(file.Header.Readers, static r => r.System == "Loum.TestGame.Nesting" && r.Seen > 0);
    }

    [Fact]
    public void A_saves_events_hold_their_rows_their_entities_as_cells()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 2); // the first tick places each cub: its zones' changes are there still
        using var file = Written(sim);

        var header = file.Header;
        var kind = header
            .Events.AsValueEnumerable()
            .First(e => header.EventKinds[e.Kind].Name == "Loum::Core::ZoneChanged");
        Assert.Equal(8, kind.Rows);
        var size = header.EventKinds[kind.Kind].Size;
        var rows = new byte[kind.Rows * size];
        Assert.Null(file.ReadRows(kind.Blocks, rows));
        for (var row = 0; row < kind.Rows; row++)
        {
            var at = rows.AsSpan(row * size, size);
            Assert.Equal(BinaryPrimitives.ReadInt64LittleEndian(at[8..]), BinaryPrimitives.ReadInt64LittleEndian(at)); // Entity reads as its unit's SimId
            Assert.Equal(row + 1, BinaryPrimitives.ReadInt64LittleEndian(at));
        }
    }

    [Fact]
    public void Refs_and_positions_are_written_as_their_places()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 2);
        using var file = Written(sim);

        var rows = Rows(file, Column(file.Header, "Loum::TestGame::Nest"), 24);
        var den = Data.Find<PlaceEntry>("den").AsRef;
        Assert.Equal(den.Index + 1, BinaryPrimitives.ReadInt32LittleEndian(rows));
        var zones = Rows(file, Column(file.Header, "Loum::Core::GaugeZone", "gauge traits.calm.value"), sizeof(int));
        var serene = Data.ZoneRefOf(Data.Stat(new StatKey("calm", "value")), Data.Find<TraitEntry>("serene"));
        Assert.Equal(serene.Index + 1, BinaryPrimitives.ReadInt32LittleEndian(zones));
    }

    [Fact]
    public void SimState_is_saved_with_a_spawn_since_the_last_tick()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 2);
        var spawned = sim.World.Spawned;

        sim.World.Spawn(sim.Content.PrefabOf(Data.Find<BeastEntry>("pup")));
        // Spawned is written in the capture; the new unit has no SimId, so give it one for its table's sake.
        sim.World.Set(Cub2(sim), new SimId(99));

        using var file = Written(sim);
        Assert.Equal(spawned + 1, sim.World.Get<SimState>(sim.State.Entity).Spawned);
        var state = Rows(
            file,
            Column(file.Header, "Loum::Core::SimState"),
            file.Header.Components.AsValueEnumerable().First(static c => c.Name == "Loum::Core::SimState").Size
        );
        Assert.Equal(spawned + 1, BinaryPrimitives.ReadInt64LittleEndian(state.AsSpan(24)));
    }

    private static Entity Cub2(Sim sim)
    {
        using var query = sim.World.Query().With<Nest>(Access.Read).Without<SimId>().Build();
        foreach (var chunk in query)
            return chunk.Entities[0];
        using var any = sim.World.Query().With<StatsDirty>(Access.Read).Without<SimId>().Build();
        foreach (var chunk in any)
            return chunk.Entities[0];
        throw new InvalidOperationException("No unit without an id.");
    }

    // ---------- Entity cells (decisions 392 and 400)

    private static void Mate(Sim sim, long id, Entity mate)
    {
        var entity = Cub(sim, id);
        var nest = sim.World.Get<Nest>(entity);
        nest.Mate = mate;
        sim.World.Set(entity, nest);
    }

    private static long[] Mates(SaveFile file)
    {
        var rows = Rows(file, Column(file.Header, "Loum::TestGame::Nest"), 24);
        var mates = new long[rows.Length / 24];
        for (var i = 0; i < mates.Length; i++)
            mates[i] = BinaryPrimitives.ReadInt64LittleEndian(rows.AsSpan((i * 24) + 8));
        return mates;
    }

    [Fact]
    public void A_cell_reads_as_a_units_SimId_a_name_or_none()
    {
        using var sim = Beasts.New(Data);
        Mate(sim, 1, Cub(sim, 5));
        Mate(sim, 2, sim.Content.CompanionOf(Data.Find<ClanEntry>("wolves")));
        Mate(sim, 4, sim.State.Entity);
        using var file = Written(sim);

        var mates = Mates(file);
        Assert.Equal(5, mates[0]);
        Assert.Equal("companion clans.wolves", CellName(file.Header, mates[1]));
        Assert.Equal(0, mates[2]);
        Assert.Equal("sim", CellName(file.Header, mates[3]));
        Assert.Equal(0, file.Header.DeadCount);
    }

    [Fact]
    public void Two_cells_naming_one_dead_entity_share_a_number_and_two_naming_others_dont()
    {
        using var sim = Beasts.New(Data);
        var (gone, other) = (Cub(sim, 7), Cub(sim, 8));
        Mate(sim, 1, gone);
        Mate(sim, 2, other);
        Mate(sim, 3, gone);
        sim.World.Delete(gone);
        sim.World.Delete(other);

        using var file = Written(sim);

        var names = file.Header.Entities.Count;
        var mates = Mates(file);
        Assert.Equal(2, file.Header.DeadCount);
        Assert.Equal(-(names + 1L), mates[0]); // met first, by SimId
        Assert.Equal(-(names + 2L), mates[1]);
        Assert.Equal(mates[0], mates[2]);
    }

    [Fact]
    public void A_dead_reference_and_none_give_different_checksums()
    {
        using var dead = Beasts.New(Data);
        using var none = Beasts.New(Data);
        Mate(dead, 1, Cub(dead, 8));
        dead.World.Delete(Cub(dead, 8));
        none.World.Delete(Cub(none, 8));

        Assert.NotEqual(dead.Checksum(), none.Checksum());
    }

    [Fact]
    public void A_save_with_dead_references_is_stable_and_its_dump_says_them()
    {
        using var first = Beasts.New(Data);
        using var second = Beasts.New(Data);
        foreach (var sim in (Sim[])[first, second])
        {
            Mate(sim, 1, Cub(sim, 8));
            Mate(sim, 2, Cub(sim, 7));
            sim.World.Delete(Cub(sim, 7));
            sim.World.Delete(Cub(sim, 8));
        }

        var a = Bytes(first, "a.sav");
        var b = Bytes(second, "b.sav");

        Assert.Equal(a, b);
        var dump = Dump(InFolder("a.sav"));
        Assert.Contains("dead references 2", dump, StringComparison.Ordinal);
        Assert.Contains("Mate=dead 1", dump, StringComparison.Ordinal);
        Assert.Contains("Mate=dead 2", dump, StringComparison.Ordinal);
    }

    [Fact]
    public void A_cell_of_an_event_naming_a_unit_gone_since_is_a_dead_reference()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, TickWithEvents);
        sim.World.Delete(Cub(sim, 8));

        using var file = Written(sim);

        Assert.Equal(1, file.Header.DeadCount);
        var dump = Dump(InFolder("a.sav"));
        Assert.Contains("Entity=dead 1", dump, StringComparison.Ordinal);
    }

    [Fact]
    public void A_cell_of_a_sparse_value_naming_a_unit_gone_since_is_a_dead_reference()
    {
        using var sim = Beasts.New(Data);
        sim.World.Set(Cub(sim, 1), new Grudge { Against = Cub(sim, 8) });
        sim.World.Delete(Cub(sim, 8));

        using var file = Written(sim);

        Assert.Equal(1, file.Header.DeadCount);
        var column = Column(file.Header, "Loum::TestGame::Grudge");
        Assert.Equal([1L], Holders(file, column));
        Assert.Contains("unit 1: Against=dead 1", Dump(InFolder("a.sav")), StringComparison.Ordinal);
    }

    [Fact]
    public void A_sparse_pair_goes_with_its_target_and_its_id_given_out_again_is_a_new_target()
    {
        using var sim = Beasts.New(Data);
        var target = sim.World.CreateEntity();
        sim.World.Set(target, new SimId(99));
        sim.World.Set(Cub(sim, 1), target, new Stacks { Count = 2 });
        using (var file = Written(sim, "before.sav"))
            Assert.Equal([(99L, 1L)], SparseRows(file, Column(file.Header, "Loum::Core::Stacks")));

        sim.World.Delete(target);
        var again = sim.World.CreateEntity();
        Assert.Equal((uint)target.Id, (uint)again.Id); // the same id, its next generation
        sim.World.Set(again, new SimId(100));
        sim.World.Set(Cub(sim, 2), again, new Stacks { Count = 3 }); // one pair id with the old one's: Flecs' ids drop a generation

        using var after = Written(sim, "after.sav");
        Assert.Equal([(100L, 2L)], SparseRows(after, Column(after.Header, "Loum::Core::Stacks")));
    }

    [Fact]
    public void A_dead_reference_stays_dead_when_its_id_is_given_out_again()
    {
        using var sim = Beasts.New(Data);
        var gone = Cub(sim, 8);
        Mate(sim, 1, gone);
        sim.World.Delete(gone);
        var again = sim.World.CreateEntity();
        Assert.Equal((uint)gone.Id, (uint)again.Id); // the same id, its next generation
        sim.World.Set(again, new SimId(99));

        using var file = Written(sim);

        Assert.Equal(1, file.Header.DeadCount);
        Assert.Equal(-(file.Header.Entities.Count + 1L), Mates(file)[0]);
    }

    [Fact]
    public void A_live_entity_with_no_SimId_and_no_name_is_refused_naming_the_field()
    {
        using var sim = Beasts.New(Data);
        Mate(sim, 1, sim.World.CreateEntity());

        var refused = Assert.Throws<InvalidOperationException>(sim.Capture);

        Assert.Contains("Loum::TestGame::Nest.Mate", refused.Message);
        Assert.Throws<InvalidOperationException>(() => sim.Checksum());
        sim.Step(); // the refusal left the sim as it was
    }

    [Fact]
    public void A_row_with_no_SimId_and_no_name_is_refused()
    {
        using var sim = Beasts.New(Data);
        sim.World.Set(sim.World.CreateEntity(), new Nest());

        var refused = Assert.Throws<InvalidOperationException>(sim.Capture);

        Assert.Contains("Loum::TestGame::Nest", refused.Message);
        Assert.Contains("no SimId and no name", refused.Message);
    }

    [Fact]
    public void A_row_holding_only_a_fixed_value_with_no_SimId_and_no_name_is_refused()
    {
        using var sim = Beasts.New(Data);
        sim.World.Set(sim.World.CreateEntity(), new Reach { Tiles = 7 });

        var refused = Assert.Throws<InvalidOperationException>(sim.Capture);

        Assert.Contains("Loum::TestGame::Reach", refused.Message);
        Assert.Contains("no SimId and no name", refused.Message);
    }

    [Fact]
    public void A_row_holding_only_a_derived_value_with_no_SimId_and_no_name_is_refused()
    {
        using var sim = Beasts.New(Data);
        sim.World.Set(sim.World.CreateEntity(), sim.State.Entity, new StatQ());

        var refused = Assert.Throws<InvalidOperationException>(sim.Capture);

        Assert.Contains("Loum::Ecs::StatQ", refused.Message);
        Assert.Contains("no SimId and no name", refused.Message);
    }

    // `to` holds what `from` does, and nothing else: one table.
    private static unsafe void MadeAlike(World world, Entity from, Entity to)
    {
        foreach (var (first, second, _) in world.TypeOf(to))
        {
            var id = first;
            if (second != 0)
                Assert.Equal(LoumStatus.Ok, Native.loum_ecs_pair(world.Handle, first, second, out id));
            Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_remove(world.Handle, to.Id, id));
        }
        foreach (var (first, second, size) in world.TypeOf(from))
        {
            var id = first;
            if (second != 0)
                Assert.Equal(LoumStatus.Ok, Native.loum_ecs_pair(world.Handle, first, second, out id));
            if (size == 0)
            {
                Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_add(world.Handle, to.Id, id));
                continue;
            }
            var value = new byte[size];
            world.GetBytes(from, first, second, value);
            fixed (byte* bytes = value)
                Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_set(world.Handle, to.Id, id, size, bytes));
        }
    }

    [Fact]
    public void A_table_mixing_a_companion_with_another_name_is_refused()
    {
        using var sim = Beasts.New(Data);
        MadeAlike(
            sim.World,
            sim.Content.CompanionOf(Data.Find<ClanEntry>("wolves")),
            Named(sim, "key traits.calm.value")
        );

        var refused = Assert.Throws<InvalidOperationException>(sim.Capture);

        Assert.Contains("companion clans.wolves", refused.Message);
        Assert.Contains("key traits.calm.value", refused.Message);
    }

    [Fact]
    public void A_table_holding_a_tags_pair_is_refused_since_a_group_says_tags_with_no_target()
    {
        using var sim = Beasts.New(Data);
        Assert.Equal(
            LoumStatus.Ok,
            Native.loum_ecs_pair(sim.World.Handle, sim.World.Id<Asleep>(), sim.State.Entity.Id, out var pair)
        );
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_add(sim.World.Handle, Cub(sim, 1).Id, pair));

        var refused = Assert.Throws<InvalidOperationException>(sim.Capture);

        Assert.Contains("Loum::TestGame::Asleep", refused.Message);
    }

    [Theory]
    [InlineData(1UL << 63)] // a pair's flag
    [InlineData(1UL)] // one of Flecs' own, alive
    public void A_cell_naming_what_no_entity_of_ours_is_is_refused_not_saved_as_dead(ulong id)
    {
        using var sim = Beasts.New(Data);
        Mate(sim, 1, new Entity(id));

        var refused = Assert.Throws<InvalidOperationException>(sim.Capture);

        Assert.Contains("Loum::TestGame::Nest.Mate", refused.Message);
    }

    [Fact]
    public unsafe void A_sparse_pair_set_by_any_route_is_in_the_file()
    {
        using var sim = Beasts.New(Data);
        var target = sim.State.Entity;
        Assert.Equal(
            LoumStatus.Ok,
            Native.loum_ecs_pair(sim.World.Handle, sim.World.Id<Stacks>(), target.Id, out var pair)
        );
        var stacks = new Stacks { Count = 3 };
        Assert.Equal(
            LoumStatus.Ok,
            RawNative.loum_ecs_set(sim.World.Handle, Cub(sim, 1).Id, pair, sizeof(Stacks), &stacks)
        );
        // A second pair, by spawn's column, with a target no set has noted: only the spawn can have.
        var other = Named(sim, "companion clans.bears");
        Assert.Equal(
            LoumStatus.Ok,
            Native.loum_ecs_pair(sim.World.Handle, sim.World.Id<Stacks>(), other.Id, out var spawned)
        );
        ulong unit;
        var value = new Stacks { Count = 4 };
        Assert.Equal(
            LoumStatus.Ok,
            RawNative.loum_ecs_spawn(
                sim.World.Handle,
                sim.Content.PrefabOf(Data.Find<BeastEntry>("pup")).Id,
                1,
                &unit,
                1,
                spawned,
                sizeof(Stacks),
                &value,
                sizeof(Stacks)
            )
        );
        sim.World.Set(new Entity(unit), new SimId(99));

        using var file = Written(sim);

        var column = Column(file.Header, "Loum::Core::Stacks");
        Assert.Equal([1L], HoldersOf(file, column, "sim"));
        Assert.Equal([99L], HoldersOf(file, column, "companion clans.bears"));
    }

    [Fact]
    public void A_capture_and_a_checksum_touch_no_id()
    {
        using var plain = Beasts.New(Data);
        using var saved = Beasts.New(Data);
        foreach (var sim in (Sim[])[plain, saved])
        {
            Steps(sim, 2);
            sim.World.Delete(sim.World.CreateEntity()); // an id at the head of the free list, for the walk to take
        }

        _ = saved.Checksum();
        _ = Bytes(saved);
        _ = saved.Checksum();

        Assert.Equal(plain.World.CreateEntity().Id, saved.World.CreateEntity().Id);
    }

    [Fact]
    public void A_walk_makes_no_text_for_a_cell()
    {
        static long Made(int cubs)
        {
            using var sim = Beasts.New(Data, cubs);
            _ = sim.Checksum(); // what's made once
            // A background GC's mark waited out: its end would count a context's unused part (decision 485).
            GC.Collect();
            var before = GC.GetAllocatedBytesForCurrentThread();
            _ = sim.Checksum();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        var few = Made(100);
        var many = Made(2_100);

        Assert.True(many - few < 2_000 * 8, $"{many - few} bytes more for 2,000 rows holding a cell.");
    }

    [Fact]
    public void A_relationship_named_twice_is_refused_in_every_build()
    {
        using var world = new World();
        _ = world.CreateRelationship("Test::Twice");
        _ = world.CreateRelationship(""); // no name: as many as it likes

        Assert.Throws<InvalidOperationException>(() => world.CreateRelationship("Test::Twice"));
        _ = world.CreateRelationship("");
    }

    [Fact]
    public void A_row_holding_only_a_tag_with_no_SimId_and_no_name_is_refused()
    {
        using var sim = Beasts.New(Data);
        sim.World.Add<Asleep>(sim.World.CreateEntity());

        var refused = Assert.Throws<InvalidOperationException>(sim.Capture);

        Assert.Contains("Loum::TestGame::Asleep", refused.Message);
        Assert.Contains("no SimId and no name", refused.Message);
    }

    [Fact]
    public void A_row_holding_only_a_relationship_with_no_SimId_and_no_name_is_refused()
    {
        using var sim = Beasts.New(Data);
        var likes = sim.World.CreateRelationship("Test::Likes");
        sim.World.Add(sim.World.CreateEntity(), likes, sim.State.Entity);

        var refused = Assert.Throws<InvalidOperationException>(sim.Capture);

        Assert.Contains("Test::Likes", refused.Message);
    }

    // ---------- sparse columns (decision 400)

    private (SaveFile File, SaveColumnEntry Column) Stacked()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 82); // every cub uneasy: scarred, a stack
        var file = Written(sim);
        return (file, Column(file.Header, "Loum::Core::Stacks"));
    }

    [Fact]
    public void A_sparse_column_holds_its_holders_ascending_and_their_values()
    {
        var (file, column) = Stacked();
        using (file)
        {
            Assert.True(column.Sparse);
            Assert.Equal(
                [1L, 2, 3, 4, 5, 6, 7, 8],
                HoldersOf(file, column, "source beasts.cub.on_enter_traits.uneasy add traits.scarred")
            );
            var values = new byte[column.Rows * sizeof(int)];
            Assert.Null(file.ReadRows(column.Values, values));
            Assert.All(MemoryMarshal.Cast<byte, int>(values).ToArray(), static stacks => Assert.Equal(1, stacks));
        }
    }

    [Fact]
    public void A_sparse_column_is_in_no_group()
    {
        var (file, column) = Stacked();
        using (file)
        {
            var place = file.Header.Columns.AsValueEnumerable().Select((c, i) => (c, i)).First(p => p.c == column).i;
            Assert.DoesNotContain(file.Header.Groups, g => g.Columns.AsValueEnumerable().Contains(place));
        }
    }

    [Fact]
    public void A_line_whose_stacks_all_went_leaves_every_other_lines_column_in_the_file()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 82);
        var gone = Named(sim, "source clans.on_enter_traits.serene add traits.grit.value flat");
        for (var id = 1L; id <= 8; id++)
            sim.World.Remove<Stacks>(Cub(sim, id), gone); // Flecs keeps the pair's record, with no holder

        using var file = Written(sim);

        string[] sources =
        [
            .. SparseRows(file, Column(file.Header, "Loum::Core::Stacks"))
                .AsValueEnumerable()
                .Select(r => CellName(file.Header, r.Target)),
        ];
        Assert.Contains("source beasts.cub.on_enter_traits.uneasy add traits.scarred", sources);
        Assert.Contains("source beasts.cub.on_enter_traits.uneasy add traits.grit.value flat", sources);
        Assert.DoesNotContain("source clans.on_enter_traits.serene add traits.grit.value flat", sources);
    }

    // A file like the one given, its blocks replaced and its header's sizes made to say so.
    private string Forged(
        string from,
        string to,
        Func<SaveHeader, SaveHeader> edit,
        Func<byte[][], byte[][]>? blocks = null
    )
    {
        Assert.Null(SaveFile.Open(from, out var opened));
        SaveHeader header;
        byte[][] compressed;
        using (var file = opened!) // !: no refusal, a file
        {
            header = file.Header;
            var all = AllBlocks(header);
            var bytes = File.ReadAllBytes(from);
            var start = bytes.Length - SaveFormat.HashSize - all.AsValueEnumerable().Sum(static b => b.Size);
            compressed =
            [
                .. all.AsValueEnumerable().Select(b => bytes.AsSpan((int)(start + b.Offset), (int)b.Size).ToArray()),
            ];
        }
        return Write(to, edit(header), blocks?.Invoke(compressed) ?? compressed);
    }

    private static SaveBlockEntry[] AllBlocks(SaveHeader header)
    {
        var all = new List<SaveBlockEntry>();
        foreach (var column in header.Columns)
        {
            all.AddRange(column.Targets);
            all.AddRange(column.Blocks);
            all.AddRange(column.Values);
        }
        foreach (var kind in header.Events)
            all.AddRange(kind.Blocks);
        foreach (var table in header.Tables)
            all.AddRange(table.Blocks);
        return [.. all];
    }

    // Each block's size and place as `blocks` has them, in the order the file holds them.
    private static SaveHeader Placed(SaveHeader header, byte[][] blocks)
    {
        var at = 0L;
        var next = 0;
        SaveBlockEntry[] Move(IReadOnlyList<SaveBlockEntry> list)
        {
            var moved = new SaveBlockEntry[list.Count];
            for (var i = 0; i < moved.Length; i++)
            {
                moved[i] = list[i] with { Offset = at, Size = blocks[next].Length };
                at += blocks[next++].Length;
            }
            return moved;
        }
        SaveColumnEntry[] columns =
        [
            .. header
                .Columns.AsValueEnumerable()
                .Select(c => c with { Targets = Move(c.Targets), Blocks = Move(c.Blocks), Values = Move(c.Values) }),
        ];
        SaveEventEntry[] events =
        [
            .. header.Events.AsValueEnumerable().Select(e => e with { Blocks = Move(e.Blocks) }),
        ];
        SaveTableEntry[] tables =
        [
            .. header.Tables.AsValueEnumerable().Select(t => t with { Blocks = Move(t.Blocks) }),
        ];
        var placed = header with { Columns = columns, Events = events, Tables = tables };
        return placed with { FileLength = SaveFormat.Head(placed).Length + at + SaveFormat.HashSize };
    }

    private string Write(string to, SaveHeader header, byte[][] blocks)
    {
        var path = InFolder(to);
        using var file = File.Create(path);
        var chain = new ChainHash();
        void Put(ReadOnlySpan<byte> bytes)
        {
            file.Write(bytes);
            chain.Add(bytes);
        }
        Put(SaveFormat.Head(Placed(header, blocks)));
        foreach (var block in blocks)
            Put(block);
        Span<byte> end = stackalloc byte[SaveFormat.HashSize];
        BinaryPrimitives.WriteUInt64LittleEndian(end, chain.Finish());
        file.Write(end);
        return path;
    }

    [Fact]
    public void A_forged_copy_of_a_file_reads_as_the_file_does()
    {
        var (file, _) = Stacked();
        file.Dispose();

        var path = Forged(InFolder("a.sav"), "forged.sav", static header => header);

        Assert.Equal(File.ReadAllBytes(InFolder("a.sav")), File.ReadAllBytes(path));
    }

    [Fact]
    public void Holders_out_of_order_are_refused()
    {
        var path = WithSparseCells([0, 0, 0], [1, 3, 3]); // a holder twice: not strictly ascending

        using var text = new StringWriter();
        Assert.Equal(SaveRefusal.BlockCorrupt, SaveDump.Write(path, text));
    }

    [Fact]
    public void Holder_and_value_counts_that_differ_are_refused()
    {
        var (opened, column) = Stacked();
        opened.Dispose();

        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            header =>
                header with
                {
                    Columns =
                    [
                        .. header
                            .Columns.AsValueEnumerable()
                            .Select(c =>
                                c.Blocks == column.Blocks
                                || (c.Rows == column.Rows && c.Sparse && c.Target == column.Target)
                                    ? c with
                                    {
                                        Values = [c.Values[0] with { RawSize = c.Values[0].RawSize - sizeof(int) }],
                                    }
                                    : c
                            ),
                    ],
                }
        );

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(path).Refusal);
    }

    // ---------- splitting, and the reader's bound (decision 385)

    [Fact]
    public void A_column_past_the_limit_is_split_on_whole_rows_and_reads_as_one()
    {
        using var sim = Beasts.New(Data, cubs: 40);
        Steps(sim, 2);
        var whole = Bytes(sim, "whole.sav");

        using (var capture = sim.Capture(maxBlock: 50))
            Write(capture, InFolder("split.sav"));

        Assert.Null(SaveFile.Open(InFolder("split.sav"), out var opened));
        using var file = opened!; // !: no refusal, a file
        var ids = Column(file.Header, "Loum::Core::SimId");
        Assert.Equal(7, ids.Blocks.Count); // 6 rows of 8 bytes a block: 48
        Assert.All(ids.Blocks.AsValueEnumerable().SkipLast(1).ToArray(), static b => Assert.Equal(48, b.RawSize));
        Assert.True(whole.Length < new FileInfo(InFolder("split.sav")).Length);
        Assert.Equal(SaveInfo.Read(InFolder("whole.sav")).Checksum, SaveInfo.Read(InFolder("split.sav")).Checksum);
        Assert.Equal(Without(Dump(InFolder("whole.sav"))), Without(Dump(InFolder("split.sav"))));
    }

    private static string Without(string dump) =>
        dump.Split('\n')
            .AsValueEnumerable()
            .Where(static l => !l.StartsWith("length ", StringComparison.Ordinal))
            .JoinToString('\n');

    [Fact]
    public void A_row_wider_than_the_limit_still_fits_a_block()
    {
        using var sim = Beasts.New(Data);
        using (var capture = sim.Capture(maxBlock: 1))
            Write(capture, InFolder("a.sav"));

        Assert.Equal(sim.Checksum(), SaveInfo.Read(InFolder("a.sav")).Checksum);
        using var text = new StringWriter();
        Assert.Null(SaveDump.Write(InFolder("a.sav"), text));
    }

    // The last kind of event as saying `rows`, in one block of its compressed bytes.
    private static SaveHeader WithEventRows(SaveHeader header, long rows)
    {
        var events = header.Events.AsValueEnumerable().ToArray();
        var kind = events[^1];
        var size = header.EventKinds[kind.Kind].Size;
        events[^1] = kind with { Rows = rows, Blocks = [new SaveBlockEntry(0, 64, rows * size)] };
        return header with { Events = events };
    }

    [Fact]
    public void A_block_holding_more_than_a_block_may_is_refused_however_many_rows_say_so()
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);

        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static header => WithEventRows(header, SaveBlock.MaxSize + 1),
            static blocks => [.. blocks, new byte[64]]
        );

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(path).Refusal);
    }

    [Theory]
    [InlineData(-1, 2, false)] // a player below 0, alone: nothing before it to be out of order with
    [InlineData(0, 0, false)] // a next sequence number below 1, alone
    [InlineData(5, 2, true)] // a player twice, after player 5
    [InlineData(4, 2, true)] // a player out of order, after player 5
    public void A_players_sequence_numbers_out_of_order_or_below_their_first_are_refused(
        int player,
        long next,
        bool afterAnother
    )
    {
        // #108: what the queue stamps with, players from 0, each once in order, their next number from 1.
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);

        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            header =>
                header with
                {
                    Sequences = afterAnother
                        ? [new SaveSequenceEntry(5, 3), new SaveSequenceEntry(player, next)]
                        : [new SaveSequenceEntry(player, next)],
                }
        );

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(path).Refusal);
    }

    [Fact]
    public void A_block_not_holding_what_the_rows_say_is_refused_before_decompressing()
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);

        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static header =>
            {
                var withRows = WithEventRows(header, 1);
                var events = withRows.Events.AsValueEnumerable().ToArray();
                events[^1] = events[^1] with { Blocks = [events[^1].Blocks[0] with { RawSize = 1 }] };
                return withRows with { Events = events };
            },
            static blocks => [.. blocks, new byte[64]]
        );

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(path).Refusal);
    }

    [Fact]
    public void A_block_too_short_to_be_one_is_refused()
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);

        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static header => header,
            static blocks =>
            {
                blocks[0] = new byte[SaveBlock.MinSize - 1];
                return blocks;
            }
        );

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(path).Refusal);
    }

    [Fact]
    public void A_block_taking_more_room_than_its_rows_can_is_refused()
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);

        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static header => header,
            static blocks =>
            {
                blocks[0] = new byte[blocks[0].Length + (1024 * 1024)];
                return blocks;
            }
        );

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(path).Refusal);
    }

    [Fact]
    public void A_block_holding_other_than_its_rows_is_refused()
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);

        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static header => header,
            static blocks =>
            {
                var bytes = new byte[8]; // a column's first block, its rows gone
                var room = new byte[SaveBlock.CompressBound(bytes.Length)];
                blocks[0] = room.AsSpan(0, (int)SaveBlock.Compress(bytes, 1, room)).ToArray();
                return blocks;
            }
        );

        using var text = new StringWriter();
        Assert.Equal(SaveRefusal.BlockCorrupt, SaveDump.Write(path, text));
    }

    // ---------- writing and capturing (decisions 383 and 401)

    [Fact]
    public void A_failed_write_can_be_tried_again_and_writes_the_same_bytes()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 20);
        var expected = Bytes(sim, "expected.sav");
        var folder = InFolder("later");
        var path = Path.Combine(folder, "a.sav");

        using var capture = sim.Capture();
        Assert.ThrowsAny<IOException>(() => Write(capture, path));

        Directory.CreateDirectory(folder); // the disk has room again
        Write(capture, path);

        Assert.Equal(expected, File.ReadAllBytes(path));
    }

    [Fact]
    public void A_write_failing_at_its_last_step_leaves_no_temporary_file_and_can_be_tried_again()
    {
        using var sim = Beasts.New(Data);
        var path = InFolder("a.sav");
        Directory.CreateDirectory(path); // nothing can be renamed over it
        using var capture = sim.Capture();

        FailsOnTheFileSystem(() => Write(capture, path));

        Assert.Empty(Directory.GetFiles(_folder.FullName, "*.tmp"));
        Directory.Delete(path);
        Write(capture, path);
        Assert.Equal(sim.Checksum(), SaveInfo.Read(path).Checksum);
    }

    [Fact]
    public void A_write_stopped_partway_leaves_a_save_already_there_whole_and_no_temporary_file()
    {
        using var sim = Beasts.New(Data);
        var path = InFolder("a.sav");
        var before = Bytes(sim);
        Steps(sim, 3);
        using var capture = sim.Capture();
        using var cancel = new CancellationTokenSource();
        var found = new List<string>();
        capture.AtStep = step =>
        {
            if (step != capture.BlockCount)
                return;
            found.AddRange(Directory.GetFiles(_folder.FullName, "*.tmp")); // the first block's about to be written
            cancel.Cancel();
        };

        Assert.ThrowsAny<OperationCanceledException>(() => Write(capture, path, cancel.Token));

        Assert.Single(found);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(_folder.FullName, "*.tmp"));
        capture.AtStep = null;
        Write(capture, path);
        Assert.Equal(3, SaveInfo.Read(path).Tick);
    }

    [Fact]
    public void A_file_of_a_write_that_failed_is_gone_and_another_writers_stays()
    {
        using var sim = Beasts.New(Data);
        var path = InFolder("a.sav");
        Directory.CreateDirectory(path); // nothing can be renamed over it
        File.WriteAllBytes($"{path}.tmp", [1, 2, 3]);
        using var capture = sim.Capture();

        FailsOnTheFileSystem(() => Write(capture, path));

        Assert.Equal([$"{path}.tmp"], Directory.GetFiles(_folder.FullName, "*.tmp"));
        Assert.Equal([1, 2, 3], File.ReadAllBytes($"{path}.tmp"));
    }

    [Fact]
    public void A_file_another_writer_holds_beside_the_save_is_left_alone()
    {
        using var sim = Beasts.New(Data);
        var path = InFolder("a.sav");
        File.WriteAllBytes($"{path}.tmp", [1, 2, 3]);
        using var capture = sim.Capture();

        using (new FileStream($"{path}.tmp", FileMode.Open, FileAccess.Read, FileShare.None))
            Write(capture, path);

        Assert.Equal([1, 2, 3], File.ReadAllBytes($"{path}.tmp"));
        Assert.Equal(sim.Checksum(), SaveInfo.Read(path).Checksum);
    }

    [Fact]
    public void A_write_cancelled_partway_reads_as_cancelled_and_a_retry_goes_on_from_there()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 20);
        var expected = Bytes(sim, "expected.sav");
        using var capture = sim.Capture();
        using var cancel = new CancellationTokenSource();
        var steps = new List<int>();
        capture.AtStep = step =>
        {
            steps.Add(step);
            if (step == 3)
                cancel.Cancel();
        };

        var writing = capture.WriteAsync(InFolder("a.sav"), cancel.Token);
        Assert.ThrowsAny<OperationCanceledException>(() => Finish(writing));
        Assert.True(writing.IsCanceled);
        Assert.Equal([0, 1, 2, 3], steps);

        steps.Clear();
        Write(capture, InFolder("a.sav"));

        Assert.Equal(3, steps[0]); // what was compressed stays compressed
        Assert.Equal(expected, File.ReadAllBytes(InFolder("a.sav")));
    }

    [Fact]
    public void A_write_cancelled_before_it_starts_reads_as_cancelled()
    {
        using var sim = Beasts.New(Data);
        using var capture = sim.Capture();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        var writing = capture.WriteAsync(InFolder("a.sav"), cancel.Token);

        Assert.ThrowsAny<OperationCanceledException>(() => Finish(writing));
        Assert.True(writing.IsCanceled);
        Assert.False(File.Exists(InFolder("a.sav")));
    }

    [Fact]
    public void A_step_between_a_capture_and_its_write_changes_nothing_in_the_file()
    {
        using var sim = Beasts.New(Data);
        using var twin = Beasts.New(Data);
        Steps(sim, 30);
        Steps(twin, 30);
        var checksum = sim.Checksum();
        using var capture = sim.Capture();

        Steps(sim, 30);
        Write(capture, InFolder("a.sav"));

        var info = SaveInfo.Read(InFolder("a.sav"));
        Assert.Equal(30, info.Tick);
        Assert.Equal(checksum, info.Checksum);
        Assert.Equal(Bytes(twin, "twin.sav"), File.ReadAllBytes(InFolder("a.sav")));
    }

    [Fact]
    public void A_capture_written_is_written_once()
    {
        using var sim = Beasts.New(Data);
        using var capture = sim.Capture();
        Write(capture, InFolder("a.sav"));

        var refused = Assert.Throws<InvalidOperationException>(() =>
        {
            _ = capture.WriteAsync(InFolder("b.sav"));
        });

        Assert.Contains("capture again", refused.Message);
    }

    [Fact]
    public void A_capture_disposed_is_never_written()
    {
        using var sim = Beasts.New(Data);
        var capture = sim.Capture();
        capture.Dispose();
        capture.Dispose();

        Assert.Throws<InvalidOperationException>(() =>
        {
            _ = capture.WriteAsync(InFolder("a.sav"));
        });
    }

    [Fact]
    public void A_write_to_no_path_is_refused_and_leaves_the_capture_as_it_was()
    {
        using var sim = Beasts.New(Data);
        using var capture = sim.Capture();

        Assert.Throws<ArgumentException>(() =>
        {
            _ = capture.WriteAsync("");
        });

        Write(capture, InFolder("a.sav"));
        Assert.Null(SaveInfo.Read(InFolder("a.sav")).Refusal);
    }

    [Fact]
    public void A_later_capture_is_refused_while_the_last_was_never_written_or_disposed()
    {
        using var sim = Beasts.New(Data);
        var capture = sim.Capture();

        var refused = Assert.Throws<InvalidOperationException>(sim.Capture);

        Assert.Contains("never written", refused.Message);
        capture.Dispose();
        sim.Capture().Dispose();
    }

    // The write held at its first step until `opened` is set, by a thread that waits a while first.
    private static (ManualResetEventSlim Reached, Func<bool> Opened) Held(SaveData capture)
    {
        var reached = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var opened = false;
        capture.AtStep = step =>
        {
            if (step != 0)
                return;
            reached.Set();
            release.Wait(TimeSpan.FromSeconds(30));
        };
        var opener = new Thread(() =>
        {
            reached.Wait(TimeSpan.FromSeconds(30));
            Thread.Sleep(50); // long enough for what would run on without waiting to run on
            Volatile.Write(ref opened, true);
            release.Set();
        })
        {
            IsBackground = true, // a write failing before its first step fails the test, and doesn't hang the run
        };
        opener.Start();
        return (reached, () => Volatile.Read(ref opened));
    }

    [Fact]
    public void A_later_capture_waits_for_the_last_ones_write()
    {
        using var sim = Beasts.New(Data);
        using var first = sim.Capture();
        var (reached, opened) = Held(first);
        var writing = first.WriteAsync(InFolder("a.sav"));
        Assert.True(reached.Wait(TimeSpan.FromSeconds(30)));

        using var second = sim.Capture();

        Assert.True(opened());
        Finish(writing);
    }

    [Fact]
    public void Disposing_a_capture_being_written_waits_for_its_write()
    {
        using var sim = Beasts.New(Data);
        var capture = sim.Capture();
        var (reached, opened) = Held(capture);
        var writing = capture.WriteAsync(InFolder("a.sav"));
        Assert.True(reached.Wait(TimeSpan.FromSeconds(30)));

        capture.Dispose();

        Assert.True(opened());
        Finish(writing);
        Assert.Equal(sim.Checksum(), SaveInfo.Read(InFolder("a.sav")).Checksum);
    }

    [Fact]
    public void A_later_capture_is_refused_after_a_failed_write_until_it_succeeds()
    {
        using var sim = Beasts.New(Data);
        using var first = sim.Capture();
        Assert.ThrowsAny<IOException>(() => Write(first, Path.Combine(InFolder("none"), "a.sav")));

        Assert.Throws<InvalidOperationException>(sim.Capture);

        Write(first, InFolder("a.sav"));
        sim.Capture().Dispose();
    }

    private sealed class Saving(Sim? sim) : ISystem
    {
        public InvalidOperationException? Refused { get; private set; }

        public void Run(in Tick tick)
        {
            try
            {
                sim?.Capture();
            }
            catch (InvalidOperationException refused)
            {
                Refused = refused;
            }
        }
    }

    [Fact]
    public void A_capture_is_refused_during_a_step()
    {
        using var sim = Beasts.New(Data);
        Saving? saving = null;
        sim.Add(_ => saving = new Saving(sim));

        sim.Step();

        Assert.Contains("busy", saving!.Refused!.Message); // !: Add ran the factory, and the step its Run
    }

    [Fact]
    public void A_capture_on_another_thread_is_refused()
    {
        using var sim = Beasts.New(Data);
        InvalidOperationException? refused = null;

        var other = new Thread(() => refused = Assert.Throws<InvalidOperationException>(sim.Capture));
        other.Start();
        other.Join();

        Assert.Contains("thread", refused!.Message); // !: the thread ran
    }

    // ---------- reading a broken file (decisions 383 and 384)

    [Fact]
    public void A_file_cut_short_is_refused_as_truncated()
    {
        using var sim = Beasts.New(Data);
        var bytes = Bytes(sim);

        foreach (var kept in (int[])[bytes.Length - 1, bytes.Length / 2, 100, 30, 8])
        {
            var path = InFolder("cut.sav");
            File.WriteAllBytes(path, bytes.AsSpan(0, kept).ToArray());
            Assert.Equal(SaveRefusal.Truncated, SaveInfo.Read(path).Refusal);
        }
    }

    [Fact]
    public void A_file_longer_than_it_says_is_refused()
    {
        using var sim = Beasts.New(Data);
        var bytes = Bytes(sim);

        File.WriteAllBytes(InFolder("long.sav"), [.. bytes, 0]);

        Assert.Equal(SaveRefusal.TooLong, SaveInfo.Read(InFolder("long.sav")).Refusal);
    }

    [Fact]
    public void A_flipped_byte_among_the_blocks_is_seen_by_the_end_checksum_not_by_the_header()
    {
        using var sim = Beasts.New(Data);
        var bytes = Bytes(sim);
        var at = bytes.Length - 40;
        bytes[at] ^= 0x10;
        File.WriteAllBytes(InFolder("flipped.sav"), bytes);

        Assert.Null(SaveInfo.Read(InFolder("flipped.sav")).Refusal);
        using var text = new StringWriter();
        Assert.Equal(SaveRefusal.ChecksumMismatch, SaveDump.Write(InFolder("flipped.sav"), text));
    }

    [Fact]
    public void A_flipped_byte_of_the_end_checksum_is_refused()
    {
        using var sim = Beasts.New(Data);
        var bytes = Bytes(sim);
        bytes[^1] ^= 1;
        File.WriteAllBytes(InFolder("flipped.sav"), bytes);

        using var text = new StringWriter();
        Assert.Equal(SaveRefusal.ChecksumMismatch, SaveDump.Write(InFolder("flipped.sav"), text));
    }

    [Fact]
    public void A_flipped_byte_of_the_header_is_refused()
    {
        using var sim = Beasts.New(Data);
        var bytes = Bytes(sim);
        bytes[SaveFormat.PrefixSize + 20] ^= 1;
        File.WriteAllBytes(InFolder("flipped.sav"), bytes);

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(InFolder("flipped.sav")).Refusal);
    }

    [Fact]
    public void A_newer_format_is_refused_as_that_an_older_as_that_and_one_before_the_first_as_corrupt()
    {
        using var sim = Beasts.New(Data);
        var bytes = Bytes(sim);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), SaveFormat.Version + 1);
        File.WriteAllBytes(InFolder("newer.sav"), bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), SaveFormat.Oldest - 1);
        File.WriteAllBytes(InFolder("older.sav"), bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 0);
        File.WriteAllBytes(InFolder("before.sav"), bytes);

        Assert.Equal(SaveRefusal.NewerFormat, SaveInfo.Read(InFolder("newer.sav")).Refusal);
        Assert.Equal(SaveRefusal.OlderFormat, SaveInfo.Read(InFolder("older.sav")).Refusal);
        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(InFolder("before.sav")).Refusal);
    }

    [Fact]
    public void What_isnt_a_save_is_refused_as_that()
    {
        File.WriteAllText(InFolder("text.sav"), "not a save at all, not at all, not at all");
        File.WriteAllBytes(InFolder("empty.sav"), []);

        Assert.Equal(SaveRefusal.NotASave, SaveInfo.Read(InFolder("text.sav")).Refusal);
        Assert.Equal(SaveRefusal.NotASave, SaveInfo.Read(InFolder("empty.sav")).Refusal);
        Assert.Equal(SaveRefusal.Unreadable, SaveInfo.Read(InFolder("none.sav")).Refusal);
        using var text = new StringWriter();
        Assert.Equal(SaveRefusal.Unreadable, SaveDump.Write(InFolder("none.sav"), text));
    }

    [Fact]
    public void What_cant_be_opened_or_read_is_refused_as_that_whatever_it_is()
    {
        Assert.Equal(SaveRefusal.Unreadable, SaveInfo.Read("").Refusal);
        Assert.Equal(SaveRefusal.Unreadable, SaveInfo.Read(_folder.FullName).Refusal);
        using var text = new StringWriter();
        Assert.Equal(SaveRefusal.Unreadable, SaveDump.Write("", text));
    }

    [Fact]
    public void A_pipe_is_refused_as_unreadable()
    {
        if (OperatingSystem.IsWindows())
            return;
        var pipe = InFolder("pipe");
        using (var made = System.Diagnostics.Process.Start("mkfifo", pipe))
            made.WaitForExit();
        using var held = new FileStream(pipe, FileMode.Open, FileAccess.ReadWrite); // open both ways, so opening it doesn't wait

        Assert.Equal(SaveRefusal.Unreadable, SaveInfo.Read(pipe).Refusal);
        using var text = new StringWriter();
        Assert.Equal(SaveRefusal.Unreadable, SaveDump.Write(pipe, text));
    }

    // Decision 400's Q6: a hostile header reaches the reader, its hash made to match.
    private static byte[] Rehashed(byte[] head, int at)
    {
        var bytes = head.AsSpan().ToArray();
        bytes[at] ^= 0x01;
        Rehash(bytes);
        return bytes;
    }

    private static void Rehash(byte[] head)
    {
        var bodyLength = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(16));
        if (bodyLength < 0 || bodyLength > head.Length - SaveFormat.PrefixSize - SaveFormat.HashSize)
            return;
        var end = SaveFormat.PrefixSize + (int)bodyLength;
        BinaryPrimitives.WriteUInt64LittleEndian(head.AsSpan(end), SaveBlock.Hash(head.AsSpan(0, end), 0));
    }

    [Fact]
    public void A_header_cut_at_every_length_is_refused_with_a_reason()
    {
        using var sim = Beasts.New(Data, cubs: 2);
        var bytes = Bytes(sim);
        var head = HeadOf(bytes);

        for (var kept = 0; kept < head.Length; kept++)
        {
            var info = SaveInfo.Of(head.AsSpan(0, kept), kept);
            Assert.True(
                info.Refusal is SaveRefusal.NotASave or SaveRefusal.Truncated,
                $"Cut at {kept}: {info.Refusal?.ToString() ?? "read"}."
            );
        }
    }

    private static byte[] HeadOf(byte[] file)
    {
        var body = BinaryPrimitives.ReadInt64LittleEndian(file.AsSpan(16));
        return file.AsSpan(0, SaveFormat.PrefixSize + (int)body + SaveFormat.HashSize).ToArray();
    }

    [Fact]
    public void A_header_with_any_byte_flipped_is_refused_or_reads_and_never_breaks_the_reader()
    {
        using var sim = Beasts.New(Data, cubs: 2);
        Steps(sim, 82);
        var bytes = Bytes(sim);
        var head = HeadOf(bytes);
        var refused = 0;
        var most = 0L;

        for (var at = 0; at < head.Length - SaveFormat.HashSize; at++)
        {
            var flipped = Rehashed(head, at);
            var before = GC.GetAllocatedBytesForCurrentThread();
            var info = SaveInfo.Of(flipped, bytes.Length);
            most = Math.Max(most, GC.GetAllocatedBytesForCurrentThread() - before);
            refused += info.Refusal is null ? 0 : 1;
        }

        // A flip in a value (a tick, a letter of a name) leaves a header well made: it can't be told. Most can.
        Assert.True(refused > head.Length / 4, $"{refused} of {head.Length} refused.");
        // Nothing a header says makes the reader allocate past what the file holds: what it reads
        // takes objects, so a small multiple of it, and no count is believed.
        Assert.True(most < 64L * bytes.Length, $"{most} bytes allocated for a file of {bytes.Length}.");
    }

    [Fact]
    public void A_header_with_a_huge_count_is_refused_without_allocating_it()
    {
        using var sim = Beasts.New(Data, cubs: 2);
        var bytes = Bytes(sim);
        var head = HeadOf(bytes);
        var refused = 0;
        var most = 0L;

        for (var at = SaveFormat.PrefixSize; at + sizeof(int) <= head.Length - SaveFormat.HashSize; at++)
        {
            var hostile = head.AsSpan().ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(hostile.AsSpan(at), int.MaxValue);
            Rehash(hostile);
            var before = GC.GetAllocatedBytesForCurrentThread();
            var info = SaveInfo.Of(hostile, bytes.Length);
            most = Math.Max(most, GC.GetAllocatedBytesForCurrentThread() - before);
            refused += info.Refusal is null ? 0 : 1;
        }

        Assert.True(refused > head.Length / 4, $"{refused} of {head.Length} refused.");
        Assert.True(most < 64L * bytes.Length, $"{most} bytes allocated for a file of {bytes.Length}.");
    }

    [Fact]
    public void A_block_that_isnt_one_is_refused_before_memory_is_made_for_its_rows()
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);

        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static header => WithEventRows(header, (1L << 30) / header.EventKinds[header.Events[^1].Kind].Size),
            static blocks => [.. blocks, new byte[64]]
        );

        var before = GC.GetAllocatedBytesForCurrentThread();
        var refusal = SaveDump.Write(path, TextWriter.Null);
        var made = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(SaveRefusal.BlockCorrupt, refusal);
        Assert.True(made < 16L * 1024 * 1024, $"{made} bytes made for a block of 64.");
    }

    [Fact]
    public void A_header_past_the_limit_is_refused_by_its_length_alone()
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static header => header with { Invented = [new string('x', (int)SaveFormat.MostHeader + 1)] }
        );

        var before = GC.GetAllocatedBytesForCurrentThread();
        var info = SaveInfo.Read(path);
        var made = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(SaveRefusal.HeaderCorrupt, info.Refusal);
        Assert.True(made < 1024 * 1024, $"{made} bytes made to refuse it.");
    }

    [Fact]
    public void A_capture_whose_header_is_past_the_limit_is_never_written()
    {
        using var sim = Beasts.New(Data);
        using var file = Written(sim);
        var hostile = file.Header with
        {
            Invented = [new string('x', (int)SaveFormat.MostHeader + 1)],
            Columns = [],
            Events = [],
            Groups = [],
        };
        using var capture = new SaveData(new SaveDraft(hostile, [], [], [], [], [], []));

        var refused = Assert.Throws<InvalidOperationException>(() => Write(capture, InFolder("b.sav")));

        Assert.Contains("HeaderCorrupt", refused.Message);
        Assert.False(File.Exists(InFolder("b.sav")));
    }

    [Fact]
    public void A_dump_makes_nothing_for_every_group_at_every_column()
    {
        const int Count = 2_000;
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);
        var original = HeaderOf("a.sav");
        var size = original.Components[0].Size;
        var row = CompressedRows(new byte[size]);
        var inColumns = original
            .Columns.AsValueEnumerable()
            .Sum(static c => c.Targets.Count + c.Blocks.Count + c.Values.Count);

        // Each a column of one row, read for its label, of its own group.
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            header =>
            {
                var groups = new List<SaveGroupEntry>(header.Groups);
                var columns = new List<SaveColumnEntry>(header.Columns);
                for (var i = 0; i < Count; i++)
                {
                    groups.Add(new SaveGroupEntry(SaveGroupKind.Plain, 0, [], [], 1, [-1], [columns.Count]));
                    columns.Add(new SaveColumnEntry(0, 0, false, 1, [], [new SaveBlockEntry(0, row.Length, size)], []));
                }
                return header with { Groups = groups, Columns = columns };
            },
            blocks =>
            {
                var more = new byte[Count][];
                Array.Fill(more, row);
                return [.. blocks.AsSpan(0, inColumns), .. more, .. blocks.AsSpan(inColumns)];
            }
        );

        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Null(SaveDump.Write(path, TextWriter.Null));
        var made = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(made < 16L * 1024 * 1024, $"{made} bytes made for {Count} columns of {Count} groups.");
    }

    [Fact]
    public void A_column_of_cells_holds_no_more_than_its_limit_and_reads_again_past_it()
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);
        var raw = 40L * 1024 * 1024; // two of them are past what it holds
        var size = HeaderOf("a.sav").EventKinds[HeaderOf("a.sav").Events[^1].Kind].Size;
        raw -= raw % (size * sizeof(long));
        var zeros = CompressedRows(new byte[raw]);
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            header =>
            {
                var events = header.Events.AsValueEnumerable().ToArray();
                var entry = new SaveBlockEntry(0, zeros.Length, raw);
                events[^1] = events[^1] with { Rows = 2 * raw / size, Blocks = [entry, entry] };
                return header with { Events = events };
            },
            blocks => [.. blocks, zeros, zeros]
        );
        Assert.Null(SaveFile.Open(path, out var opened));
        using var file = opened!; // !: no refusal, a file
        var cells = new SaveCells(file, file.Header.Events[^1].Blocks);
        var inSecond = raw / sizeof(long);

        Assert.True(cells.TryGet(0, out _));
        Assert.True(cells.TryGet(1, out _));
        Assert.Equal(1, cells.BlocksRead); // held
        Assert.True(cells.TryGet(inSecond, out _));
        Assert.Equal(2, cells.BlocksRead);
        Assert.True(cells.TryGet(0, out _));
        Assert.Equal(3, cells.BlocksRead); // let go, for the second
    }

    [Fact]
    public void A_column_of_cells_reads_each_block_once_however_often_it_is_walked()
    {
        using var sim = Beasts.New(Data, cubs: 40);
        using (var capture = sim.Capture(maxBlock: 50))
            Write(capture, InFolder("split.sav"));
        Assert.Null(SaveFile.Open(InFolder("split.sav"), out var opened));
        using var file = opened!; // !: no refusal, a file
        var ids = Column(file.Header, "Loum::Core::SimId");
        var cells = new SaveCells(file, ids.Blocks);

        for (var walk = 0; walk < 3; walk++)
        {
            for (var row = 0L; row < ids.Rows; row++)
            {
                Assert.True(cells.TryGet(row, out var id));
                Assert.Equal(row + 1, id);
            }
        }

        Assert.Equal(ids.Blocks.Count, cells.BlocksRead);
    }

    private static byte[] CompressedRows(ReadOnlySpan<byte> rows)
    {
        var room = new byte[SaveBlock.CompressBound(rows.Length)];
        return room.AsSpan(0, (int)SaveBlock.Compress(rows, 1, room)).ToArray();
    }

    // A save holding one sparse column of as many rows as given, its cells replaced by these once it's written.
    private string WithSparseCells(long[] targets, long[] holders)
    {
        using var sim = Beasts.New(Data);
        for (var id = 1L; id <= targets.Length; id++)
            sim.World.Set(Cub(sim, id), new Scent { Strength = (int)id });
        _ = Bytes(sim);
        var header = HeaderOf("a.sav");
        var column = Column(header, ScentName);
        var all = AllBlocks(header);
        return Forged(
            InFolder("a.sav"),
            "forged.sav",
            static h => h,
            blocks =>
            {
                blocks[Array.IndexOf(all, column.Targets[0])] = CompressedRows(MemoryMarshal.AsBytes(targets.AsSpan()));
                blocks[Array.IndexOf(all, column.Blocks[0])] = CompressedRows(MemoryMarshal.AsBytes(holders.AsSpan()));
                return blocks;
            }
        );
    }

    [Fact]
    public void A_holder_of_none_is_refused()
    {
        var path = WithSparseCells([0, 0, 0], [0, 2, 3]);

        Assert.Equal(SaveRefusal.BlockCorrupt, SaveDump.Write(path, TextWriter.Null));
    }

    // The reader's own check, asked directly: a dump's printing would refuse the cell too, and hide its going.
    [Fact]
    public void A_holder_past_the_names_and_dead_references_is_refused()
    {
        var path = WithSparseCells([0, 0, 0], [long.MinValue, 2, 3]);
        Assert.Null(SaveFile.Open(path, out var opened));
        using var file = opened!; // !: no refusal, a file
        var rows = new SaveSparseRows(file, Column(file.Header, ScentName));

        Assert.False(rows.TryNext(out _, out _));
        Assert.Equal(SaveRefusal.BlockCorrupt, rows.Refusal);
    }

    [Fact]
    public void A_cell_in_a_row_past_the_names_and_dead_references_is_refused()
    {
        using var sim = Beasts.New(Data);
        using var file = Written(sim);
        var nest = Column(file.Header, "Loum::TestGame::Nest");
        var place = Array.IndexOf(AllBlocks(file.Header), nest.Blocks[0]);
        var rows = Rows(file, nest, 24);
        BinaryPrimitives.WriteInt64LittleEndian(rows.AsSpan(8), -(file.Header.Entities.Count + 1L)); // no dead reference is

        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static header => header,
            blocks =>
            {
                blocks[place] = CompressedRows(rows);
                return blocks;
            }
        );

        Assert.Equal(SaveRefusal.BlockCorrupt, SaveDump.Write(path, TextWriter.Null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)] // would read as the first name
    public void A_SimId_of_none_or_below_is_refused(long id)
    {
        using var sim = Beasts.New(Data);
        using var file = Written(sim);
        var ids = Column(file.Header, "Loum::Core::SimId");
        var place = Array.IndexOf(AllBlocks(file.Header), ids.Blocks[0]);
        var rows = Rows(file, ids, sizeof(long));
        BinaryPrimitives.WriteInt64LittleEndian(rows, id);

        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static header => header,
            blocks =>
            {
                blocks[place] = CompressedRows(rows);
                return blocks;
            }
        );

        Assert.Equal(SaveRefusal.BlockCorrupt, SaveDump.Write(path, TextWriter.Null));
    }

    private static SaveHeader WithLongNames(SaveHeader header)
    {
        var names = new List<SavedText>(header.Entities);
        for (var i = 0; i < 100_000; i++)
            names.Add(SavedText.OfKey(header.Keys.Count));
        return header with { Keys = [.. header.Keys, new SavedKey(new string('k', 500_000))], Entities = names };
    }

    [Fact]
    public void Names_reading_far_longer_than_the_header_holds_are_refused_without_allocating_them()
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);
        var path = Forged(InFolder("a.sav"), "forged.sav", WithLongNames);
        var length = new FileInfo(path).Length;

        var before = GC.GetAllocatedBytesForCurrentThread();
        var info = SaveInfo.Read(path);

        Assert.Equal(SaveRefusal.HeaderCorrupt, info.Refusal);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 64L * length);
        using var text = new StringWriter();
        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveDump.Write(path, text));
    }

    [Fact]
    public void A_capture_its_own_reader_would_refuse_is_never_written()
    {
        using var sim = Beasts.New(Data);
        using var file = Written(sim);
        var hostile = WithLongNames(file.Header) with { Columns = [], Events = [], Groups = [] };
        using var capture = new SaveData(new SaveDraft(hostile, [], [], [], [], [], []));

        var refused = Assert.Throws<InvalidOperationException>(() => Write(capture, InFolder("b.sav")));

        Assert.Contains("HeaderCorrupt", refused.Message);
        Assert.False(File.Exists(InFolder("b.sav")));
    }

    [Fact]
    public void A_SimId_column_not_of_8_bytes_a_row_is_refused()
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);
        const string Name = "Loum::Core::SimId";

        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static header =>
                header with
                {
                    Components =
                    [
                        .. header
                            .Components.AsValueEnumerable()
                            .Select(static c =>
                                c.Name == Name ? new SavedLayout(c.Name, c.Kind, c.Version, 12, c.Fields) : c
                            ),
                    ],
                    Columns =
                    [
                        .. header
                            .Columns.AsValueEnumerable()
                            .Select(c =>
                                header.Components[c.Component].Name == Name
                                    ? c with
                                    {
                                        Blocks = [c.Blocks[0] with { RawSize = c.Rows * 12 }],
                                    }
                                    : c
                            ),
                    ],
                }
        );

        Assert.Null(SaveInfo.Read(path).Refusal);
        using var text = new StringWriter();
        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveDump.Write(path, text));
    }

    [Fact]
    public void A_sparse_SimId_column_is_refused()
    {
        using var sim = Beasts.New(Data);
        var source = Named(sim, "source beasts.cub.on_enter_traits.uneasy add traits.scarred");
        for (var id = 1L; id <= 8; id++)
            sim.World.Set(Cub(sim, id), source, new Stacks { Count = 1 }); // as many holders as the groups' rows
        _ = Bytes(sim);
        const string Name = "Loum::Core::SimId";

        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static header =>
                header with
                {
                    Components =
                    [
                        .. header
                            .Components.AsValueEnumerable()
                            .Select(static c =>
                                c.Name switch
                                {
                                    Name => new SavedLayout("Test::Id", c.Kind, c.Version, c.Size, c.Fields),
                                    "Loum::Core::Stacks" => new SavedLayout(
                                        Name,
                                        c.Kind,
                                        c.Version,
                                        sizeof(long),
                                        c.Fields
                                    ),
                                    _ => c,
                                }
                            ),
                    ],
                    Columns =
                    [
                        .. header
                            .Columns.AsValueEnumerable()
                            .Select(static c =>
                                c.Sparse
                                    ? c with
                                    {
                                        Values = [c.Values[0] with { RawSize = c.Rows * sizeof(long) }],
                                    }
                                    : c
                            ),
                    ],
                }
        );

        Assert.Null(SaveInfo.Read(path).Refusal);
        using var text = new StringWriter();
        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveDump.Write(path, text));
    }

    [Fact]
    public void A_SimId_column_of_a_pair_is_refused()
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);

        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static header =>
                header with
                {
                    Columns =
                    [
                        .. header
                            .Columns.AsValueEnumerable()
                            .Select(c =>
                                header.Components[c.Component].Name == "Loum::Core::SimId" ? c with { Target = -1 } : c
                            ),
                    ],
                }
        );

        Assert.Null(SaveInfo.Read(path).Refusal);
        using var text = new StringWriter();
        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveDump.Write(path, text));
    }

    [Fact]
    public void A_header_at_the_limit_makes_about_12_bytes_for_each_of_its_own_at_the_most()
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);
        // A hole is the most a byte makes: 5 of them are a part and an array of one.
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static header =>
            {
                var name = new SavedTextBuilder();
                for (var hole = 0L; hole < (SaveFormat.MostHeader / 5) - 8_192; hole++)
                    name.Key(0);
                return header with { Entities = [.. header.Entities, name.Build()] };
            }
        );
        var length = BinaryPrimitives.ReadInt64LittleEndian(File.ReadAllBytes(path).AsSpan(16));
        Assert.True(
            length > SaveFormat.MostHeader - (64 * 1024) && length <= SaveFormat.MostHeader,
            $"A header of {length}."
        );

        var before = GC.GetAllocatedBytesForCurrentThread();
        var info = SaveInfo.Read(path);
        var made = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Null(info.Refusal);
        Assert.True(made <= 13 * SaveFormat.MostHeader, $"{made} bytes made for a header of {length}.");
    }

    [Fact]
    public void A_row_reading_longer_than_a_string_holds_is_printed()
    {
        using var sim = Beasts.New(Data, cubs: 1);
        _ = Bytes(sim);
        var header = HeaderOf("a.sav");
        const int Mates = 2_200;
        var nest = Column(header, "Loum::TestGame::Nest");
        var place = Array.IndexOf(AllBlocks(header), nest.Blocks[0]);
        var row = new byte[Mates * sizeof(long)];
        row.AsSpan().Fill(0xFF); // every cell -1
        var compressed = CompressedRows(row);
        var fields = new SavedField[Mates];
        for (var i = 0; i < Mates; i++)
            fields[i] = new SavedField("Mate", SavedKind.Entity, i * sizeof(long), sizeof(long), null, null, null);

        // A row of many fields, each naming the first name.
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            h =>
                h with
                {
                    Entities = [SavedText.Of(new string('n', 500_000)), .. h.Entities.AsValueEnumerable().Skip(1)],
                    Components =
                    [
                        .. h
                            .Components.AsValueEnumerable()
                            .Select(c =>
                                c.Name == "Loum::TestGame::Nest"
                                    ? new SavedLayout(c.Name, c.Kind, c.Version, row.Length, fields)
                                    : c
                            ),
                    ],
                    Columns =
                    [
                        .. h
                            .Columns.AsValueEnumerable()
                            .Select(c =>
                                h.Components[c.Component].Name == "Loum::TestGame::Nest"
                                    ? c with
                                    {
                                        Blocks = [c.Blocks[0] with { RawSize = row.Length }],
                                    }
                                    : c
                            ),
                    ],
                },
            blocks =>
            {
                blocks[place] = compressed;
                return blocks;
            }
        );

        Assert.Null(SaveDump.Write(path, TextWriter.Null));
    }

    // Every block but a sparse column's targets and holders and the SimId column's, its rows all `fill`.
    private static Func<byte[][], byte[][]> FilledWith(SaveHeader header, byte fill) =>
        blocks =>
        {
            var all = AllBlocks(header);
            var kept = header
                .Columns.AsValueEnumerable()
                .Where(c => c.Sparse || header.Components[c.Component].Name == "Loum::Core::SimId")
                .SelectMany(static c => c.Blocks.AsValueEnumerable().Concat(c.Targets))
                .ToArray();
            for (var i = 0; i < blocks.Length; i++)
            {
                if (kept.AsValueEnumerable().Contains(all[i]))
                    continue;
                var rows = new byte[all[i].RawSize];
                rows.AsSpan().Fill(fill);
                blocks[i] = CompressedRows(rows);
            }
            return blocks;
        };

    private SaveHeader HeaderOf(string name)
    {
        Assert.Null(SaveFile.Open(InFolder(name), out var opened));
        using var file = opened!; // !: no refusal, a file
        return file.Header;
    }

    [Theory]
    [InlineData((byte)0xFF, "=#-2")] // every position -1, every cell the first name
    [InlineData((byte)0x7F, "=#2139062142")] // past every list, every cell a unit there might be
    public void A_dump_of_positions_past_every_list_prints_them_as_numbers(byte fill, string shown)
    {
        using var sim = Beasts.New(Data);
        Steps(sim, TickWithEvents);
        _ = Bytes(sim);

        var path = Forged(InFolder("a.sav"), "forged.sav", static h => h, FilledWith(HeaderOf("a.sav"), fill));

        Assert.Contains(shown, Dump(path), StringComparison.Ordinal);
    }

    [Fact]
    public void A_dump_of_cells_far_below_every_name_is_refused()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, TickWithEvents);
        _ = Bytes(sim);

        var path = Forged(InFolder("a.sav"), "forged.sav", static h => h, FilledWith(HeaderOf("a.sav"), 0x80));

        Assert.Equal(SaveRefusal.BlockCorrupt, SaveDump.Write(path, TextWriter.Null));
    }

    // The head given over the file's, its end hash made to match, through the dump: a refusal or text, never an exception.
    private void DumpWith(byte[] head, byte[] bytes)
    {
        var whole = bytes.AsSpan().ToArray();
        head.CopyTo(whole, 0);
        var chain = new ChainHash();
        chain.Add(whole.AsSpan(0, whole.Length - SaveFormat.HashSize));
        BinaryPrimitives.WriteUInt64LittleEndian(whole.AsSpan(whole.Length - SaveFormat.HashSize), chain.Finish());
        File.WriteAllBytes(InFolder("hostile.sav"), whole);
        using var text = new StringWriter();
        _ = SaveDump.Write(InFolder("hostile.sav"), text);
    }

    [Fact]
    public void A_dump_of_a_header_with_any_byte_flipped_is_refused_or_reads()
    {
        using var sim = Beasts.New(Data, cubs: 2);
        Steps(sim, 82);
        var bytes = Bytes(sim);
        var head = HeadOf(bytes);
        var dumped = 0;

        for (var at = 0; at < head.Length - SaveFormat.HashSize; at++)
        {
            var flipped = Rehashed(head, at);
            if (SaveInfo.Of(flipped, bytes.Length).Refusal is not null)
                continue;
            DumpWith(flipped, bytes);
            dumped++;
        }

        Assert.True(dumped > 0);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void A_dump_of_a_header_with_any_number_replaced_is_refused_or_reads(int number)
    {
        using var sim = Beasts.New(Data, cubs: 2);
        Steps(sim, 82);
        var bytes = Bytes(sim);
        var head = HeadOf(bytes);
        var dumped = 0;

        for (var at = SaveFormat.PrefixSize; at + sizeof(int) <= head.Length - SaveFormat.HashSize; at++)
        {
            var hostile = head.AsSpan().ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(hostile.AsSpan(at), number);
            Rehash(hostile);
            if (SaveInfo.Of(hostile, bytes.Length).Refusal is not null)
                continue;
            DumpWith(hostile, bytes);
            dumped++;
        }

        Assert.True(dumped > 0);
    }

    // ---------- reading it as text (decision 377)

    // What moves with the build: its stamp, and so the file's length, and what compressed sizes come to (decision 385).
    private static string Scrubbed(string dump) =>
        dump.Split('\n')
            .AsValueEnumerable()
            .Where(static l => !l.StartsWith("build ", StringComparison.Ordinal))
            .Where(static l => !l.StartsWith("length ", StringComparison.Ordinal))
            .JoinToString('\n');

    [Fact]
    public Task A_saves_dump_is_a_snapshot()
    {
        using var sim = Beasts.New(Data, cubs: 3);
        Steps(sim, 82);
        Mate(sim, 1, Cub(sim, 2));
        _ = Bytes(sim);

        return Verify(Scrubbed(Dump(InFolder("a.sav"))));
    }

    [Fact]
    public Task A_dump_of_events_is_a_snapshot()
    {
        using var sim = Beasts.New(Data, cubs: 3);
        Steps(sim, TickWithEvents);
        _ = Bytes(sim);
        var dump = Scrubbed(Dump(InFolder("a.sav")));

        return Verify(dump[dump.IndexOf("events ", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void A_dump_needs_nothing_but_the_file()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 82);
        _ = Bytes(sim);

        var dump = Dump(InFolder("a.sav"));

        Assert.Contains($"save format {SaveFormat.Version}", dump, StringComparison.Ordinal);
        Assert.Contains("tick 82", dump, StringComparison.Ordinal);
        Assert.Contains("column Loum::TestGame::Nest: 8 rows", dump, StringComparison.Ordinal);
        Assert.Contains("unit 1: Home=places.den Mate=none Eggs=", dump, StringComparison.Ordinal);
        Assert.Contains("traits.uneasy", dump, StringComparison.Ordinal);
        Assert.Contains("beasts.cub.on_enter_traits.uneasy add traits.grit.value flat", dump, StringComparison.Ordinal);
        Assert.Contains("companion clans.wolves:", dump, StringComparison.Ordinal);
        Assert.Contains("Zone=traits.uneasy", dump, StringComparison.Ordinal);
    }

    [Fact]
    public void The_save_commands_say_a_save_and_a_refusal()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 5);
        _ = Bytes(sim);
        File.WriteAllText(InFolder("not.sav"), "nothing");

        using var info = new StringWriter();
        Assert.Equal(0, SaveCommand.Run(["info", InFolder("a.sav")], info, TextWriter.Null));
        Assert.Contains("tick 5", info.ToString(), StringComparison.Ordinal);
        using var dump = new StringWriter();
        Assert.Equal(0, SaveCommand.Run(["dump", InFolder("a.sav")], dump, TextWriter.Null));
        Assert.Contains($"save format {SaveFormat.Version}", dump.ToString(), StringComparison.Ordinal);
        using var notInfo = new StringWriter();
        Assert.Equal(1, SaveCommand.Run(["info", InFolder("not.sav")], notInfo, TextWriter.Null));
        Assert.Contains("NotASave", notInfo.ToString(), StringComparison.Ordinal);
        using var notDump = new StringWriter();
        Assert.Equal(1, SaveCommand.Run(["dump", InFolder("not.sav")], notDump, TextWriter.Null));
        Assert.Contains("NotASave", notDump.ToString(), StringComparison.Ordinal);
        using var usage = new StringWriter();
        Assert.Equal(1, SaveCommand.Run([], usage, TextWriter.Null));
        Assert.Contains("usage", usage.ToString(), StringComparison.Ordinal);
    }

    // ---------- what a template does in play (decision 400)

    [Fact]
    public void A_template_doesnt_change_in_play()
    {
        Assert.Empty(SaveKit.TemplateChanges(() => Beasts.New(Data), ticks: 170));
    }

    [Fact]
    public void A_value_written_on_a_prefab_in_play_is_found_naming_template_and_component()
    {
        using var played = Beasts.New(Data);
        using var fresh = Beasts.New(Data);
        var cub = played.Content.PrefabOf(Data.Find<BeastEntry>("cub"));
        var nest = played.World.Get<Nest>(cub);
        nest.Eggs = 99;

        played.World.Set(cub, nest);

        Assert.Equal(
            ["prefab beasts.cub: Loum::TestGame::Nest changed in play"],
            SaveKit.TemplateChanges(played, fresh)
        );
    }

    [Fact]
    public void A_shared_state_written_on_a_prefab_is_saved_so_it_isnt_a_change()
    {
        using var played = Beasts.New(Data);
        using var fresh = Beasts.New(Data);

        played.World.SetShared(played.Content.PrefabOf(Data.Find<ClanEntry>("wolves")), new Banner { Color = 11 });

        Assert.Empty(SaveKit.TemplateChanges(played, fresh));
    }

    [Fact]
    public void A_shared_state_gone_from_a_prefab_is_found()
    {
        using var played = Beasts.New(Data);
        using var fresh = Beasts.New(Data);

        played.World.Remove<Banner>(played.Content.PrefabOf(Data.Find<ClanEntry>("wolves")));

        Assert.Equal(
            ["prefab clans.wolves: Loum::TestGame::Banner is gone from it"],
            SaveKit.TemplateChanges(played, fresh)
        );
    }

    [Fact]
    public void A_relationship_lost_by_a_prefab_is_found()
    {
        using var played = Beasts.New(Data);
        using var fresh = Beasts.New(Data);
        _ = played.World.CreateRelationship("Test::Likes");
        var likes = fresh.World.CreateRelationship("Test::Likes");

        fresh.World.Add(fresh.Content.PrefabOf(Data.Find<BeastEntry>("pup")), likes, fresh.State.Entity);

        Assert.Equal(["prefab beasts.pup: Test::Likes of sim is gone from it"], SaveKit.TemplateChanges(played, fresh));
    }

    [Fact]
    public void A_fixed_value_written_on_a_companion_is_found()
    {
        using var played = Beasts.New(Data);
        using var fresh = Beasts.New(Data);

        played.World.Set(played.Content.CompanionOf(Data.Find<ClanEntry>("wolves")), new Reach { Tiles = 9 });

        Assert.Equal(
            ["companion clans.wolves: Loum::TestGame::Reach came to it in play"],
            SaveKit.TemplateChanges(played, fresh)
        );
    }

    [Fact]
    public void A_tag_gained_by_a_prefab_is_found()
    {
        using var played = Beasts.New(Data);
        using var fresh = Beasts.New(Data);
        var pup = played.Content.PrefabOf(Data.Find<BeastEntry>("pup"));

        played.World.Add<Asleep>(pup);

        Assert.Equal(
            ["prefab beasts.pup: Loum::TestGame::Asleep came to it in play"],
            SaveKit.TemplateChanges(played, fresh)
        );
    }

    [Fact]
    public void A_tag_gone_from_a_prefab_is_found()
    {
        using var played = Beasts.New(Data);
        using var fresh = Beasts.New(Data);

        fresh.World.Add<Asleep>(fresh.Content.PrefabOf(Data.Find<BeastEntry>("pup")));

        Assert.Equal(
            ["prefab beasts.pup: Loum::TestGame::Asleep is gone from it"],
            SaveKit.TemplateChanges(played, fresh)
        );
    }

    [Fact]
    public void A_relationship_gained_by_a_prefab_is_found()
    {
        using var played = Beasts.New(Data);
        using var fresh = Beasts.New(Data);
        var likes = played.World.CreateRelationship("Test::Likes");

        played.World.Add(played.Content.PrefabOf(Data.Find<BeastEntry>("pup")), likes, played.State.Entity);

        Assert.Equal(
            ["prefab beasts.pup: Test::Likes of sim came to it in play"],
            SaveKit.TemplateChanges(played, fresh)
        );
    }

    [Fact]
    public void A_pair_moved_between_targets_with_no_name_is_found()
    {
        using var played = Beasts.New(Data);
        using var fresh = Beasts.New(Data);
        void Likes(Sim sim, int which)
        {
            Entity[] targets = [sim.World.CreateEntity(), sim.World.CreateEntity()];
            var likes = sim.World.CreateRelationship("Test::Likes");
            sim.World.Add(sim.Content.PrefabOf(Data.Find<BeastEntry>("pup")), likes, targets[which]);
        }

        Likes(played, 0);
        Likes(fresh, 1);

        var changes = SaveKit.TemplateChanges(played, fresh);
        Assert.Equal(2, changes.Count);
        Assert.Contains(changes, static c => c.EndsWith("is gone from it", StringComparison.Ordinal));
        Assert.Contains(changes, static c => c.EndsWith("came to it in play", StringComparison.Ordinal));
    }
}
