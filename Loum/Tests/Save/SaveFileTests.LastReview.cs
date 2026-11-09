using System.Diagnostics;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;
using Loum.Tests.Support;

namespace Loum.Tests.Save;

/// <summary>What the last review of the file's first version left (#81, s4a): memory a forged file asks for, ids and marks a header can't have, and what a capture must skip.</summary>
public sealed partial class SaveFileTests
{
    // ---------- running out of memory, in a process of its own

    // This assembly as a program, `argument` and `path` after it, its heap limited to 64 MiB from its start: what it printed.
    private static async Task<string> Probe(string argument, string path)
    {
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } set ? set : "dotnet";
        var info = new ProcessStartInfo(host, [typeof(SaveFileTests).Assembly.Location, argument, path])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        info.Environment["DOTNET_GCHeapHardLimit"] = "4000000"; // hexadecimal: 64 MiB
        using var process = Process.Start(info)!; // !: null only when UseShellExecute reuses a process, off here
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token); // both at once: a full pipe would block
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);

        Assert.True(process.ExitCode == 0, $"It exited with {process.ExitCode}:\n{await output}{await errors}");
        return (await output).Trim();
    }

    // A header of many groups of nothing, under the most a header may be: about 33 bytes each in the file, about 170 read.
    private string WithEmptyGroups(int count)
    {
        using (var sim = Beasts.New(Data)) // gone before anything awaits: a sim goes on its own thread
            _ = Bytes(sim);
        var empty = new SaveGroupEntry(SaveGroupKind.Plain, 0, [], [], 0, [], []);
        return Forged(
            InFolder("a.sav"),
            "forged.sav",
            header => header with { Groups = [.. header.Groups, .. ValueEnumerable.Repeat(empty, count).ToArray()] }
        );
    }

    [Theory]
    [InlineData(ExitProbe.SaveInfoArgument)]
    [InlineData(ExitProbe.SaveDumpArgument)]
    public async Task A_header_asking_more_memory_than_the_process_has_is_refused_not_thrown(string probe)
    {
        var path = WithEmptyGroups(450_000); // about 15 MB of header, read as about 76 MB: past the 64 MiB allowed

        Assert.Equal(nameof(SaveRefusal.TooLarge), await Probe(probe, path));
    }

    [Fact]
    public async Task A_dump_asking_more_memory_than_the_process_has_is_refused_not_thrown()
    {
        using (var sim = Beasts.New(Data)) // as above
            _ = Bytes(sim);
        // One key of 190 characters, and one gauge's zones each naming it: 13 bytes each in the file, under what a name
        // may read per byte, but the line listing them all is about 57 million characters, past the 64 MiB allowed.
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            header =>
            {
                var line = header.Keys.Count;
                var gauges = header.Gauges.AsValueEnumerable().ToArray();
                gauges[0] = gauges[0] with { Zones = ValueEnumerable.Repeat(SavedText.OfKey(line), 150_000).ToArray() };
                return header with { Keys = [.. header.Keys, new SavedKey(new string('k', 190))], Gauges = gauges };
            }
        );

        Assert.Equal("read", await Probe(ExitProbe.SaveInfoArgument, path)); // so its header fits: the dump's own lines don't
        Assert.Equal(nameof(SaveRefusal.TooLarge), await Probe(ExitProbe.SaveDumpArgument, path));
    }

    // An output kept in memory, grown past what the machine has: a StringWriter of a dump far larger than its file.
    private sealed class OutOfMemoryWriter : StringWriter
    {
        public override void Write(char value) =>
            throw new InsufficientMemoryException("No memory left for the output.");

        public override void Write(string? value) =>
            throw new InsufficientMemoryException("No memory left for the output.");

        public override void Write(char[] buffer, int index, int count) =>
            throw new InsufficientMemoryException("No memory left for the output.");

        public override void Write(ReadOnlySpan<char> buffer) =>
            throw new InsufficientMemoryException("No memory left for the output.");

        public override void WriteLine(string? value) =>
            throw new InsufficientMemoryException("No memory left for the output.");
    }

    [Fact]
    public void A_good_save_whose_dump_runs_out_of_memory_is_too_large_not_unreadable()
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);

        Assert.Equal(SaveRefusal.TooLarge, SaveDump.Write(InFolder("a.sav"), new OutOfMemoryWriter()));
        Assert.Null(SaveDump.Write(InFolder("a.sav"), TextWriter.Null)); // the file was fine
    }

    // ---------- too large for the machine (decision 408)

    [Fact]
    public void A_save_whose_rows_hold_more_than_the_memory_there_is_is_too_large()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, TickWithEvents);
        _ = Bytes(sim);
        var header = HeaderOf("a.sav");
        var raw = header
            .Columns.AsValueEnumerable()
            .Sum(static c =>
                c.Targets.AsValueEnumerable().Sum(static b => b.RawSize)
                + c.Blocks.AsValueEnumerable().Sum(static b => b.RawSize)
                + c.Values.AsValueEnumerable().Sum(static b => b.RawSize)
            );
        raw += header
            .Events.AsValueEnumerable()
            .Sum(static e => e.Blocks.AsValueEnumerable().Sum(static b => b.RawSize));

        Assert.Null(SaveFile.Fits(header, raw));
        Assert.Equal(SaveRefusal.TooLarge, SaveFile.Fits(header, raw - 1));
    }

    [Fact]
    public void A_file_of_kilobytes_saying_terabytes_of_rows_is_refused_by_a_dump_before_any_is_read()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, TickWithEvents);
        _ = Bytes(sim);
        var header = HeaderOf("a.sav");
        var size = header.EventKinds[header.Events[^1].Kind].Size;
        var raw = SaveBlock.MaxSize / size * size;
        const int Blocks = 1024; // about 2 TB, in 1024 blocks of 32 bytes no reader ever opens
        var path = Forged(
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
        Assert.True(new FileInfo(path).Length < 100_000);
        using var text = new StringWriter();

        Assert.Equal(SaveRefusal.TooLarge, SaveDump.Write(path, text));

        Assert.Empty(text.ToString()); // nothing printed: refused at once
    }

    // ---------- what a header can't say

    [Fact]
    public void A_sparse_column_of_a_component_not_marked_sparse_is_refused()
    {
        using var sim = Beasts.New(Data);
        sim.World.Set(Cub(sim, 1), new Scent { Strength = 3 });
        _ = Bytes(sim);

        var path = WithKind(ScentName, ComponentKind.State);

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(path).Refusal);
    }

    [Fact]
    public void A_table_column_of_a_component_marked_sparse_is_refused()
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);

        var path = WithKind("Loum::TestGame::Nest", ComponentKind.Sparse);

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(path).Refusal);
    }

    // a.sav with the component named marked as `kind`.
    private string WithKind(string component, ComponentKind kind) =>
        Forged(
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
                                c.Name == component ? new SavedLayout(c.Name, kind, c.Version, c.Size, c.Fields) : c
                            ),
                    ],
                }
        );

    // ---------- a dump's speed

    // a.sav with Nest's rows `size` bytes wide, as `rows` gives them, each read as `fields` say.
    private string WithNestRows(string to, int size, byte[] rows, params SavedField[] fields)
    {
        var header = HeaderOf("a.sav");
        var nests = -1; // the Nest column's place
        var at = 0; // its block's among the file's
        for (var c = 0; c < header.Columns.Count; c++)
        {
            if (header.Components[header.Columns[c].Component].Name == NestName)
            {
                nests = c;
                break;
            }
            at += header.Columns[c].Targets.Count + header.Columns[c].Blocks.Count + header.Columns[c].Values.Count;
        }
        Assert.Single(header.Columns[nests].Blocks);
        Assert.Equal(header.Columns[nests].Rows * size, rows.Length);
        var block = CompressedRows(rows);
        return Forged(
            InFolder("a.sav"),
            to,
            h =>
                h with
                {
                    Components =
                    [
                        .. h
                            .Components.AsValueEnumerable()
                            .Select(c =>
                                c.Name == NestName ? new SavedLayout(c.Name, c.Kind, c.Version, size, fields) : c
                            ),
                    ],
                    Columns =
                    [
                        .. h
                            .Columns.AsValueEnumerable()
                            .Select(
                                (c, i) =>
                                    i == nests
                                        ? c with
                                        {
                                            Blocks = [new SaveBlockEntry(0, block.Length, rows.Length)],
                                        }
                                        : c
                            ),
                    ],
                },
            blocks =>
            {
                blocks[at] = block;
                return blocks;
            }
        );
    }

    private const string NestName = "Loum::TestGame::Nest";

    private long NestRows() => Column(HeaderOf("a.sav"), NestName).Rows;

    [Fact]
    public void A_dump_of_a_bit_field_as_wide_as_its_row_costs_about_what_one_number_does()
    {
        using (var sim = Beasts.New(Data))
            _ = Bytes(sim);
        var size = (int)(64L * 1024 * 1024 / NestRows() / 8 * 8); // 64 MiB of rows, all zeros
        var rows = new byte[NestRows() * size];
        var bits = WithNestRows(
            "bits.sav",
            size,
            rows,
            new SavedField("bits", SavedKind.Bits, 0, size, null, null, null)
        );
        var number = WithNestRows("number.sav", size, rows, new SavedField("n", SavedKind.I64, 0, 8, null, null, null));

        // Each the quickest of three, so a pause of the machine's counts against neither.
        var bitsTook = Quickest(bits);
        var numberTook = Quickest(number);

        // A test per bit took several times the number's, nearly all of it decompressing; a scan of the zeros, about the same.
        Assert.True(
            bitsTook < (numberTook * 2) + TimeSpan.FromMilliseconds(100),
            $"bits {bitsTook.TotalMilliseconds} ms, a number {numberTook.TotalMilliseconds} ms"
        );

        static TimeSpan Quickest(string path)
        {
            var quickest = TimeSpan.MaxValue;
            for (var i = 0; i < 3; i++)
            {
                var clock = Stopwatch.StartNew();
                Assert.Null(SaveDump.Write(path, TextWriter.Null));
                quickest = clock.Elapsed < quickest ? clock.Elapsed : quickest;
            }
            return quickest;
        }
    }

    [Fact]
    public void A_bit_field_dumps_each_bit_set_in_order_across_its_words()
    {
        using (var sim = Beasts.New(Data))
            _ = Bytes(sim);
        var rows = new byte[NestRows() * 24];
        rows[0] = 0b0000_0101; // 0 and 2
        rows[9] = 0b1000_0000; // 79
        rows[23] = 0b1000_0001; // 184 and 191
        var written = WithNestRows(
            "bits.sav",
            24,
            rows,
            new SavedField("bits", SavedKind.Bits, 0, 24, null, null, null)
        );
        using var text = new StringWriter();

        Assert.Null(SaveDump.Write(written, text));

        Assert.Contains("bits=[#0, #2, #79, #184, #191]", text.ToString(), StringComparison.Ordinal);
    }

    // ---------- what isn't a file

    [Fact]
    public void A_device_is_no_regular_file()
    {
        if (OperatingSystem.IsWindows())
            return; // no /dev there

        Assert.False(SaveBlock.IsRegularFile("/dev/null"));
        Assert.Equal(SaveRefusal.Unreadable, SaveInfo.Read("/dev/null").Refusal);
    }

    // CppRules T1's one exception here: loum_save_is_regular_file's LOUM_OUT_OF_MEMORY, its path's copy failing, which
    // nothing a test can do provokes. Whatever runs out of memory in a read is Unreadable, the tests above.

    // ---------- what a capture refuses, and skips

    [Fact]
    public void An_id_with_a_bit_past_its_generation_is_refused_not_saved_as_dead()
    {
        using var sim = Beasts.New(Data);
        var gone = sim.World.CreateEntity();
        sim.World.Delete(gone);
        Mate(sim, 1, new Entity(gone.Id | (1UL << 50))); // its index Flecs issued, a bit no id has

        var refused = Assert.Throws<InvalidOperationException>(sim.Capture);

        Assert.Contains("Loum::TestGame::Nest.Mate", refused.Message);
    }

    [Fact]
    public void A_prefab_holding_a_pair_of_an_unnamed_live_target_saves_nothing_of_it()
    {
        using var sim = Beasts.New(Data);
        var target = sim.World.CreateEntity(); // no SimId, no name: no cell could say it
        sim.World.Set(Named(sim, "prefab beasts.pup"), target, new Scent { Strength = 3 });

        using var file = Written(sim);

        Assert.DoesNotContain(file.Header.Columns, c => file.Header.Components[c.Component].Name == ScentName);
    }

    [Fact]
    public void An_unnamed_entity_at_a_dead_targets_index_saves_nothing_of_it()
    {
        using var sim = Beasts.New(Data);
        var target = sim.World.CreateEntity();
        sim.World.Set(Cub(sim, 1), target, new Scent { Strength = 3 });
        sim.World.Delete(target); // its pairs go with it
        var later = sim.World.CreateEntity(); // no SimId, no name
        Assert.Equal((uint)target.Id, (uint)later.Id); // its index, at the next generation

        using var file = Written(sim);

        Assert.DoesNotContain(file.Header.Columns, c => file.Header.Components[c.Component].Name == ScentName);
    }

    [Fact]
    public void A_sparse_columns_buffers_grow_to_what_an_array_holds_not_past_it()
    {
        // Doubling 2^28 holders of 4 bytes asks 2 GB of values, past an array; one more holder fits under it.
        Assert.Equal(Array.MaxLength / 4, SaveWalk.Grown(1 << 28, (1 << 28) + 1, 4));
        Assert.Equal(64, SaveWalk.Grown(32, 33, 4));
        Assert.Equal(100, SaveWalk.Grown(32, 100, 4));
        Assert.Throws<OverflowException>(() => SaveWalk.Grown(1 << 28, (Array.MaxLength / 4) + 1, 4));
    }
}
