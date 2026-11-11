using Messy.Cli;
using Messy.Tests.Data;

namespace Messy.Tests.Cli;

/// <summary>
/// Decision 384's comparison of builds on the real data: <c>run --checksums</c> writes a checksum every 100 ticks, and
/// <c>checksums</c> compares the files, naming the first tick two part at.
/// </summary>
public sealed class ChecksumsCommandTests : IDisposable
{
    private static readonly string Assets = Path.Combine(GameDataFileTests.Root, "Messy", "Art");

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("messy-checksums-");

    public void Dispose() => _folder.Delete(recursive: true);

    private string InFolder(string name) => Path.Combine(_folder.FullName, name);

    private static (int Code, string Output) Run(params string[] args)
    {
        var output = new StringWriter();
        var code = RunCommand.Run(args, Assets, output);
        return (code, output.ToString());
    }

    private static (int Code, string Output) Compare(params string[] args)
    {
        var output = new StringWriter();
        var code = ChecksumsCommand.Run(args, output);
        return (code, output.ToString());
    }

    private string Written(string name, params string[] lines)
    {
        var path = InFolder(name);
        File.WriteAllText(path, lines.AsValueEnumerable().Select(static l => l + "\n").JoinToString(""));
        return path;
    }

    // ---------- run --checksums

    [Fact]
    public void A_run_writes_a_checksum_every_100_ticks_from_100()
    {
        var path = InFolder("a.txt");

        var (code, output) = Run(GameDataFileTests.Folder, "--ticks", "350", "--checksums", path);

        Assert.True(code == 0, output);
        var lines = File.ReadAllLines(path);
        Assert.Equal(
            ["100 ", "200 ", "300 "],
            lines.AsValueEnumerable().Select(static l => l[..(l.IndexOf(' ', StringComparison.Ordinal) + 1)]).ToArray()
        );
        Assert.All(lines, static l => Assert.Equal("100 ".Length + 16, l.Length)); // the checksum as 16 hex digits
    }

    [Fact]
    public void A_runs_checksum_is_the_one_save_info_shows_for_that_tick()
    {
        var save = InFolder("a.sav");

        var (code, output) = Run(
            GameDataFileTests.Folder,
            "--ticks",
            "200",
            "--save-at",
            "200",
            save,
            "--checksums",
            InFolder("a.txt")
        );

        Assert.True(code == 0, output);
        Assert.Equal(
            $"200 {Loum.Core.SaveInfo.Read(save).Checksum:x16}",
            File.ReadAllLines(InFolder("a.txt"))[1],
            StringComparer.Ordinal
        );
    }

    [Fact]
    public void Checksums_a_disk_refuses_say_why_and_fail()
    {
        if (!OperatingSystem.IsLinux())
            return; // passes with nothing checked elsewhere: /dev/full, where every write fails with "no space left", is Linux's
        var save = InFolder("a.sav");

        var (code, output) = Run(
            GameDataFileTests.Folder,
            "--ticks",
            "100",
            "--save-at",
            "50",
            save,
            "--checksums",
            "/dev/full"
        );

        Assert.Equal(1, code);
        Assert.Contains("Couldn't write the checksums to /dev/full: ", output, StringComparison.Ordinal);
        Assert.Contains($"Saved tick 50 to {save}.", output, StringComparison.Ordinal); // the save begun, still written
        Assert.Equal(50, Loum.Core.SaveInfo.Read(save).Tick);
    }

    [Fact]
    public void A_run_split_by_rows_per_worker_writes_the_checksums_of_one_thread()
    {
        var (one, oneOutput) = Run(GameDataFileTests.Folder, "--ticks", "300", "--checksums", InFolder("1.txt"));
        var (four, fourOutput) = Run(
            GameDataFileTests.Folder,
            "--ticks",
            "300",
            "--threads",
            "4",
            "--rows-per-worker",
            "2",
            "--checksums",
            InFolder("4.txt")
        );

        Assert.True(one == 0, oneOutput);
        Assert.True(four == 0, fourOutput); // it split: an unsplit run is refused, below
        Assert.Equal(File.ReadAllLines(InFolder("1.txt")), File.ReadAllLines(InFolder("4.txt")));
    }

    [Fact]
    public void A_run_with_path_workers_writes_the_checksums_of_one_without_any()
    {
        // Decision 415: the searches run on workers between the ticks, or on the sim's thread when their answers are
        // due, and the result is the same; the units walk, so searches there are.
        var (none, noneOutput) = Run(
            GameDataFileTests.Folder,
            "--ticks",
            "300",
            "--path-workers",
            "0",
            "--move",
            "1",
            "40,30.5",
            "--checksums",
            InFolder("0.txt")
        );
        var (three, threeOutput) = Run(
            GameDataFileTests.Folder,
            "--ticks",
            "300",
            "--path-workers",
            "3",
            "--move",
            "1",
            "40,30.5",
            "--checksums",
            InFolder("3.txt")
        );

        Assert.True(none == 0, noneOutput);
        Assert.True(three == 0, threeOutput);
        Assert.Equal(File.ReadAllLines(InFolder("0.txt")), File.ReadAllLines(InFolder("3.txt")));
        Assert.Contains("arrived", noneOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void A_run_at_several_threads_whose_passes_never_split_is_refused()
    {
        var (code, output) = Run(
            GameDataFileTests.Folder,
            "--ticks",
            "10",
            "--threads",
            "4",
            "--rows-per-worker",
            "2048"
        );

        Assert.Equal(1, code);
        Assert.Contains(
            "No pass split over the 4 threads at 2048 rows a worker: the run was one thread's. Give fewer rows a worker.",
            output,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_loaded_run_split_by_rows_per_worker_splits_too()
    {
        var save = InFolder("a.sav");
        Assert.Equal(0, Run(GameDataFileTests.Folder, "--ticks", "50", "--save-at", "50", save).Code);

        var (code, output) = Run(
            GameDataFileTests.Folder,
            "--load",
            save,
            "--ticks",
            "50",
            "--threads",
            "4",
            "--rows-per-worker",
            "2"
        );

        Assert.True(code == 0, output);
    }

    [Fact]
    public void A_run_of_no_tick_isnt_refused_for_not_splitting()
    {
        var (code, output) = Run(
            GameDataFileTests.Folder,
            "--ticks",
            "0",
            "--threads",
            "4",
            "--rows-per-worker",
            "2048"
        );

        Assert.True(code == 0, output);
    }

    [Theory]
    [InlineData("--rows-per-worker", "0")]
    [InlineData("--rows-per-worker", "2147483648")]
    [InlineData("--rows-per-worker")]
    public void Rows_per_worker_below_1_or_past_an_int_or_missing_is_refused_with_the_usage(params string[] rest)
    {
        var (code, output) = Run([GameDataFileTests.Folder, .. rest]);

        Assert.Equal(1, code);
        Assert.Equal(RunCommand.Usage, output.Trim());
        Assert.DoesNotContain("--rows-per-worker", RunCommand.Usage, StringComparison.Ordinal); // CI's, not shown
    }

    [Fact]
    public void A_loaded_run_writes_the_checksums_of_the_ticks_it_runs_as_the_run_that_saved_it()
    {
        var save = InFolder("a.sav");
        Assert.Equal(
            0,
            Run(
                GameDataFileTests.Folder,
                "--ticks",
                "300",
                "--save-at",
                "150",
                save,
                "--checksums",
                InFolder("a.txt")
            ).Code
        );

        var (code, output) = Run(
            GameDataFileTests.Folder,
            "--load",
            save,
            "--ticks",
            "150",
            "--checksums",
            InFolder("b.txt")
        );

        Assert.True(code == 0, output);
        Assert.Equal(File.ReadAllLines(InFolder("a.txt"))[1..], File.ReadAllLines(InFolder("b.txt"))); // ticks 200 and 300
    }

    [Fact]
    public void Checksums_that_cant_be_written_say_why_and_fail()
    {
        var path = Path.Combine(_folder.FullName, "no-such-folder", "a.txt");

        var (code, output) = Run(GameDataFileTests.Folder, "--ticks", "1", "--checksums", path);

        Assert.Equal(1, code);
        Assert.Contains($"Couldn't write the checksums to {path}: ", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--checksums")]
    [InlineData("--checksums", "")]
    public void A_checksums_option_without_its_file_is_refused_with_the_usage(params string[] rest)
    {
        var (code, output) = Run([GameDataFileTests.Folder, .. rest]);

        Assert.Equal(1, code);
        Assert.Equal(RunCommand.Usage, output.Trim());
    }

    // ---------- checksums

    [Fact]
    public void Files_alike_pass_a_folders_among_them()
    {
        Directory.CreateDirectory(InFolder("linux"));
        _ = Written("linux/debug-1.txt", "100 00000000000000aa", "200 00000000000000bb");
        _ = Written("linux/debug-4.txt", "100 00000000000000AA", "", "200 00000000000000bb"); // a blank line, capitals
        _ = Written("linux/notes.md", "not a checksum");
        var windows = Written("windows-release-1.txt", "100 00000000000000aa", "200 00000000000000bb");

        var (code, output) = Compare(InFolder("linux"), windows);

        Assert.Equal(0, code);
        Assert.Equal("3 files alike: 2 checksums, ticks 100 to 200.", output.Trim());
    }

    [Fact]
    public void Two_files_differing_at_one_tick_fail_naming_both_and_the_tick()
    {
        string[] lines = [.. ValueEnumerable.Range(1, 12).Select(static i => $"{i * 100} {i:x16}")];
        var debug = Written("debug-1.txt", lines);
        var release = Written("release-4.txt", [.. lines[..6], $"700 {99:x16}", .. lines[7..]]);
        var profile = Written("profile-1.txt", lines);

        var (code, output) = Compare(debug, release, profile);

        Assert.Equal(1, code);
        Assert.Equal(
            [
                $"{release} and {debug} differ: first at tick 700, {99:x16} against {7:x16}.",
                $"1 of 3 files differ from {debug}. To look: run each build with `--save-at <that tick> <file>` and compare their `save dump`s.",
            ],
            output.Trim().Split(Environment.NewLine)
        );
    }

    [Fact]
    public void A_file_that_stops_early_or_skips_a_tick_differs_where_it_does()
    {
        var whole = Written("whole.txt", "100 01", "200 02", "300 03");
        var shorter = Written("shorter.txt", "100 01");
        var skipped = Written("skipped.txt", "100 01", "300 03");

        Assert.Contains(
            $"{shorter} and {whole} differ: first at tick 200, which {whole} has and {shorter} doesn't.",
            Compare(whole, shorter).Output,
            StringComparison.Ordinal
        );
        Assert.Contains(
            $"{whole} and {shorter} differ: first at tick 200, which {whole} has and {shorter} doesn't.",
            Compare(shorter, whole).Output,
            StringComparison.Ordinal
        );
        Assert.Contains(
            $"{skipped} and {whole} differ: first at tick 200, which only one has.",
            Compare(whole, skipped).Output,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void What_isnt_two_files_of_checksums_is_refused_saying_why()
    {
        var good = Written("good.txt", "100 01");
        var empty = Written("empty.txt");
        var wrong = Written("wrong.txt", "100 01", "200 not-hex");
        var missing = InFolder("missing.txt");

        Assert.Equal((1, $"Nothing to compare: 1 file(s). {ChecksumsCommand.Usage}"), Trimmed(Compare(good)));
        Assert.Equal(
            (1, $"{empty} holds no checksum: did its run stop before tick 100?"),
            Trimmed(Compare(good, empty))
        );
        Assert.Equal(
            (1, $"{wrong}:2: `200 not-hex` isn't a tick and a checksum, `700 0123456789abcdef`."),
            Trimmed(Compare(good, wrong))
        );
        var (code, output) = Compare(good, missing);
        Assert.Equal(1, code);
        Assert.StartsWith($"Couldn't read {missing}: ", output, StringComparison.Ordinal);

        static (int, string) Trimmed((int Code, string Output) result) => (result.Code, result.Output.Trim());
    }
}
