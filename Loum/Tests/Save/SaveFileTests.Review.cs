using System.Diagnostics;
using System.Text;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Interop;
using Loum.TestGame;
using Loum.Tests.Support;
using Loum.TestSupport;

namespace Loum.Tests.Save;

/// <summary>What the last review of the file's first version found (#78): refusals a forged file or a bad path must get, and what a capture must leave out.</summary>
public sealed partial class SaveFileTests
{
    // ---------- running out of memory

    [Fact]
    public void A_block_larger_than_an_array_holds_is_refused_not_thrown()
    {
        using var sim = Beasts.New(Data);
        using var file = Written(sim);
        var block = new SaveBlockEntry(0, int.MaxValue, sizeof(long)); // past any array, so nothing is touched

        Assert.Equal(SaveRefusal.Unreadable, file.ReadBlock(block, new byte[sizeof(long)]));
        Assert.Equal(SaveRefusal.Unreadable, file.ReadBlock(block, out _));
    }

    [Fact]
    public async Task A_block_asking_more_memory_than_the_process_has_is_refused_not_thrown()
    {
        using (var sim = Beasts.New(Data)) // gone before anything awaits: a sim goes on its own thread
            _ = Bytes(sim);
        var size = HeaderOf("a.sav").EventKinds[HeaderOf("a.sav").Events[^1].Kind].Size;
        var raw = 128 * 1024 * 1024 / size * size; // a column of zeros: what its 32 bytes may say, past the 64 MiB allowed below
        var zeros = CompressedRows(new byte[raw]);
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            header =>
            {
                var events = header.Events.AsValueEnumerable().ToArray();
                events[^1] = events[^1] with { Rows = raw / size, Blocks = [new SaveBlockEntry(0, zeros.Length, raw)] };
                return header with { Events = events };
            },
            blocks => [.. blocks, zeros]
        );

        // A process of its own, its heap's limit set from its start: nothing here can lower this one's for a moment.
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } set ? set : "dotnet";
        var info = new ProcessStartInfo(
            host,
            [typeof(SaveFileTests).Assembly.Location, ExitProbe.SaveDumpArgument, path]
        )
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
        Assert.Equal(nameof(SaveRefusal.Unreadable), (await output).Trim());
    }

    // ---------- what isn't a file

    [Fact]
    public async Task A_pipe_with_no_writer_is_refused_rather_than_waited_for()
    {
        if (OperatingSystem.IsWindows())
            return;
        var pipe = InFolder("no-writer");
        using (var made = Process.Start("mkfifo", [pipe]))
        {
            made.WaitForExit();
            Assert.Equal(0, made.ExitCode);
        }
        Assert.True(File.Exists(pipe)); // or this would pass with nothing there

        // Opening one waits for a writer that never comes: a thread stuck there goes with the process.
        var info = Task.Run(() => SaveInfo.Read(pipe).Refusal);
        var dump = Task.Run(() => SaveDump.Write(pipe, TextWriter.Null));

        var read = await Task.WhenAll(info, dump).WaitAsync(TimeSpan.FromSeconds(10)); // a hang fails it, by TimeoutException

        Assert.Equal([SaveRefusal.Unreadable, SaveRefusal.Unreadable], read);
    }

    [Fact]
    public unsafe void Asking_what_a_path_is_refuses_what_cant_be_one()
    {
        byte regular;
        byte letter = (byte)'a';

        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_save_is_regular_file(&letter, 1, null));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_save_is_regular_file(&letter, -1, &regular));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_save_is_regular_file(null, 1, &regular));
    }

    [Fact]
    public unsafe void An_empty_path_is_no_regular_file()
    {
        byte regular = 1;

        Assert.Equal(LoumStatus.Ok, RawNative.loum_save_is_regular_file(null, 0, &regular));

        Assert.Equal(0, regular);
    }

    [Fact]
    public void A_regular_file_is_told_from_what_isnt_one_through_a_link_and_in_any_alphabet()
    {
        var named = InFolder("sauvé 存档.sav");
        File.WriteAllBytes(named, [1]);

        Assert.True(SaveBlock.IsRegularFile(named));
        Assert.Equal(LoumStatus.Ok, Native.SaveIsRegularFile(Encoding.UTF8.GetBytes(named), out var regular));
        Assert.True(regular); // the native call on its own, which Windows doesn't ask
        Assert.False(SaveBlock.IsRegularFile(_folder.FullName));
        Assert.False(SaveBlock.IsRegularFile(InFolder("nothing")));
        Assert.False(SaveBlock.IsRegularFile(""));
        Assert.False(SaveBlock.IsRegularFile($"{named}\0.tail")); // a C string's end would read as the file
        if (OperatingSystem.IsWindows())
            return; // a link there asks for a privilege
        File.CreateSymbolicLink(InFolder("link"), named);
        Assert.True(SaveBlock.IsRegularFile(InFolder("link")));
        File.CreateSymbolicLink(InFolder("to-a-folder"), _folder.FullName);
        Assert.False(SaveBlock.IsRegularFile(InFolder("to-a-folder")));
    }

    [Fact]
    public void A_save_past_what_a_path_once_held_still_reads()
    {
        using var sim = Beasts.New(Data);
        var bytes = Bytes(sim);
        var folder = _folder.FullName;
        while (folder.Length < 300) // past Windows' 260
            folder = Path.Combine(folder, new string('d', 50));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "a.sav");
        File.WriteAllBytes(path, bytes);

        Assert.Null(SaveInfo.Read(path).Refusal);
        Assert.False(SaveBlock.IsRegularFile(folder));
    }

    // ---------- a list of fields

    private string WithNestFields(params SavedField[] fields)
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);
        return Forged(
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
                                c.Name == "Loum::TestGame::Nest"
                                    ? new SavedLayout(c.Name, c.Kind, c.Version, c.Size, fields)
                                    : c
                            ),
                    ],
                }
        );
    }

    private static SavedField Int(string name, int offset) =>
        new(name, SavedKind.I32, offset, sizeof(int), null, null, null);

    [Fact]
    public void A_list_with_overlapping_fields_is_refused()
    {
        var path = WithNestFields(Int("a", 0), new SavedField("b", SavedKind.I64, 0, sizeof(long), null, null, null));

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(path).Refusal);
    }

    [Fact]
    public void A_list_naming_one_field_twice_over_is_refused()
    {
        var path = WithNestFields(Int("a", 4), Int("a", 4));

        Assert.Equal(SaveRefusal.HeaderCorrupt, SaveInfo.Read(path).Refusal);
    }

    [Fact]
    public void A_list_with_fields_apart_reads_with_the_padding_between_them()
    {
        var path = WithNestFields(Int("a", 0), Int("b", 8), Int("c", 12));

        Assert.Null(SaveInfo.Read(path).Refusal);
    }

    // ---------- what a capture refuses, and leaves out

    [Fact]
    public void An_id_never_issued_is_refused_not_saved_as_dead()
    {
        using var sim = Beasts.New(Data);
        Mate(sim, 1, new Entity(0x7FFF_FF00));

        var refused = Assert.Throws<InvalidOperationException>(sim.Capture);

        Assert.Contains("Loum::TestGame::Nest.Mate", refused.Message);
    }

    private const string ScentName = "Loum::TestGame::Scent";

    [Fact]
    public void A_prefabs_sparse_value_isnt_in_the_file()
    {
        using var sim = Beasts.New(Data);
        sim.World.Set(Named(sim, "prefab beasts.pup"), new Scent { Strength = 3 });

        using var file = Written(sim);

        Assert.DoesNotContain(file.Header.Columns, c => file.Header.Components[c.Component].Name == ScentName);
    }

    [Fact]
    public void A_prefabs_sparse_pair_isnt_in_the_file()
    {
        using var sim = Beasts.New(Data);
        sim.World.Set(Named(sim, "prefab beasts.pup"), sim.State.Entity, new Scent { Strength = 3 });

        using var file = Written(sim);

        Assert.DoesNotContain(file.Header.Columns, c => file.Header.Components[c.Component].Name == ScentName);
    }

    [Fact]
    public void A_sparse_value_gained_by_a_prefab_is_found()
    {
        using var played = Beasts.New(Data);
        using var fresh = Beasts.New(Data);
        played.World.Set(Named(played, "prefab beasts.pup"), new Scent { Strength = 3 });

        var change = Assert.Single(SaveKit.TemplateChanges(played, fresh));

        Assert.Contains("prefab beasts.pup", change, StringComparison.Ordinal);
        Assert.Contains(ScentName, change, StringComparison.Ordinal);
    }

    [Fact]
    public void A_sparse_value_changed_on_a_prefab_is_found()
    {
        using var played = Beasts.New(Data);
        using var fresh = Beasts.New(Data);
        played.World.Set(Named(played, "prefab beasts.pup"), new Scent { Strength = 3 });
        fresh.World.Set(Named(fresh, "prefab beasts.pup"), new Scent { Strength = 4 });

        var change = Assert.Single(SaveKit.TemplateChanges(played, fresh));

        Assert.Contains("changed in play", change, StringComparison.Ordinal);
    }

    [Fact]
    public void A_sparse_value_gone_from_a_prefab_is_found()
    {
        using var played = Beasts.New(Data);
        using var fresh = Beasts.New(Data);
        fresh.World.Set(Named(fresh, "prefab beasts.pup"), new Scent { Strength = 4 });

        var change = Assert.Single(SaveKit.TemplateChanges(played, fresh));

        Assert.Contains("is gone from it", change, StringComparison.Ordinal);
    }

    [Fact]
    public void A_sparse_pair_gained_by_a_prefab_is_found_by_its_target()
    {
        using var played = Beasts.New(Data);
        using var fresh = Beasts.New(Data);
        played.World.Set(Named(played, "prefab beasts.pup"), played.State.Entity, new Scent { Strength = 3 });

        var change = Assert.Single(SaveKit.TemplateChanges(played, fresh));

        Assert.Contains($"{ScentName} of sim", change, StringComparison.Ordinal);
    }

    [Fact]
    public void A_companions_sparse_value_is_saved_so_it_isnt_a_change()
    {
        using var played = Beasts.New(Data);
        using var fresh = Beasts.New(Data);
        played.World.Set(Named(played, "companion clans.wolves"), new Scent { Strength = 3 });

        Assert.Empty(SaveKit.TemplateChanges(played, fresh));
        using var file = Written(played);
        Assert.Single(SparseRows(file, Column(file.Header, ScentName)));
    }

    [Fact]
    public void A_prefab_holding_a_pair_among_units_leaves_each_unit_its_row_and_its_value()
    {
        using var sim = Beasts.New(Data);
        var target = sim.State.Entity;
        sim.World.Set(Cub(sim, 1), target, new Scent { Strength = 1 }); // Flecs lists holders as they came
        sim.World.Set(Named(sim, "prefab beasts.pup"), target, new Scent { Strength = 9 });
        sim.World.Set(Cub(sim, 2), target, new Scent { Strength = 2 });
        sim.World.Set(Cub(sim, 3), target, new Scent { Strength = 3 });

        using var file = Written(sim);

        var column = Column(file.Header, ScentName);
        Assert.Equal([1L, 2, 3], Holders(file, column));
        Assert.Equal([1, 2, 3], ScentValues(file, column));
    }

    // ---------- a relationship's name

    // Two sections whose structs share a short name: nothing but their keys and scope words tells them apart.
    private static class ShortNames
    {
        public static class First
        {
            public struct Tier : ISectionData<Tier>
            {
                public static SectionShape<Tier> Shape { get; } = new("tiers", false, [], scope: "tier");
            }
        }

        public static class Second
        {
            public struct Tier : ISectionData<Tier>
            {
                public static SectionShape<Tier> Shape { get; } = new("ranks", false, [], scope: "rank");
            }
        }
    }

    [Fact]
    public void Two_sections_of_one_short_name_make_a_relationship_each_by_its_scope_word()
    {
        var game = new GameDefinition(
            new DataShapes([ShortNames.First.Tier.Shape, ShortNames.Second.Tier.Shape], []),
            static _ => { }
        );
        var load = GameData.Load(
            [
                (
                    "data.yaml",
                    "sim: { ticks_per_second: 20 }\ntiers: { types: { a: {} } }\nranks: { types: { b: {} } }\n"
                ),
            ],
            game,
            Assets
        );
        Assert.NotNull(load.Data);

        using var sim = new Sim(1, load.Data, SimStart.Empty, threads: 1);

        Assert.Contains("Loum::Scope::tier", sim.DescribeSave().Relationships);
        Assert.Contains("Loum::Scope::rank", sim.DescribeSave().Relationships);
    }

    // ---------- the commands

    private sealed class FullWriter : StringWriter
    {
        public override void Write(char value) => throw new IOException("No space left on device");

        public override void Write(string? value) => throw new IOException("No space left on device");

        public override void Write(char[] buffer, int index, int count) =>
            throw new IOException("No space left on device");

        public override void Write(ReadOnlySpan<char> buffer) => throw new IOException("No space left on device");

        public override void WriteLine(string? value) => throw new IOException("No space left on device");
    }

    [Theory]
    [InlineData("dump")]
    [InlineData("info")]
    public void A_save_command_whose_output_fails_says_so_and_exits_1(string command)
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);
        using var errors = new StringWriter();

        Assert.Equal(1, SaveCommand.Run([command, InFolder("a.sav")], new FullWriter(), errors));

        Assert.Contains("No space left on device", errors.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_save_command_with_nowhere_left_to_say_it_still_exits_1()
    {
        using var sim = Beasts.New(Data);
        _ = Bytes(sim);

        Assert.Equal(1, SaveCommand.Run(["dump", InFolder("a.sav")], new FullWriter(), new FullWriter()));
    }
}
