using Loum.Build;

namespace Loum.Generators.Tests;

/// <summary>
/// The third-party notices' check (#57, Loum/Tools/Notices): what it reports against a notices
/// file, which submodules it reads from a native build, and the commit it reads from a submodule.
/// </summary>
public sealed class NoticesCheckTests : IDisposable
{
    private const string Notices = """
        # Third-party notices

        ## Flecs

        Checked: submodule flecs 1111111111111111111111111111111111111111

        ## RandN

        Checked: package RandN 0.5.0
        Checked: package RandN.Core 0.5.0

        ## Warthog

        Ported, no checked line.
        """;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "loum-notices-" + Guid.NewGuid().ToString("N"));

    public NoticesCheckTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void What_ships_at_its_entries_versions_passes()
    {
        var problems = NoticesCheck.Check(
            Notices,
            [
                new ShippedDependency("submodule", "flecs", "1111111111111111111111111111111111111111"),
                new ShippedDependency("package", "randn", "0.5.0"), // NuGet ids compare without case
                new ShippedDependency("package", "RandN.Core", "0.5.0"),
                new ShippedDependency("package", "RandN.Core", "0.5.0"), // one package's many files
            ]
        );

        Assert.Empty(problems);
    }

    [Fact]
    public void A_dependency_without_an_entry_is_named_with_the_line_to_add()
    {
        var problems = NoticesCheck.Check(Notices, [new ShippedDependency("package", "ZLinq", "1.6.1")]);

        var problem = Assert.Single(problems);
        Assert.Equal("LOUM1301", problem.Code);
        Assert.Contains("`Checked: package ZLinq 1.6.1`", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_entry_at_another_version_is_stale_at_its_line()
    {
        var problems = NoticesCheck.Check(
            Notices,
            [new ShippedDependency("submodule", "flecs", "2222222222222222222222222222222222222222")]
        );

        var problem = Assert.Single(problems);
        Assert.Equal("LOUM1302", problem.Code);
        Assert.Equal(5, problem.Line);
        Assert.Contains("ships at 2222222222222222222222222222222222222222", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_kind_is_part_of_the_name()
    {
        // A package named like a submodule isn't its entry.
        var problems = NoticesCheck.Check(
            Notices,
            [new ShippedDependency("package", "flecs", "1111111111111111111111111111111111111111")]
        );

        Assert.Equal("LOUM1301", Assert.Single(problems).Code);
    }

    [Theory]
    [InlineData("Checked: package YamlDotNet")]
    [InlineData("Checked: library YamlDotNet 18.1.0")]
    [InlineData("Checked:package YamlDotNet 18.1.0")]
    public void A_checked_line_not_in_its_form_is_refused_at_its_line(string line)
    {
        var problems = NoticesCheck.Check($"# Notices\r\n\r\n{line}\r\n", []);

        var problem = Assert.Single(problems);
        Assert.Equal("LOUM1303", problem.Code);
        Assert.Equal(3, problem.Line);
    }

    [Fact]
    public void A_dependency_checked_twice_is_refused_at_the_second_line()
    {
        var problems = NoticesCheck.Check(Notices + "\nChecked: package RANDN 0.4.0\n", []);

        var problem = Assert.Single(problems);
        Assert.Equal("LOUM1304", problem.Code);
        Assert.Equal(15, problem.Line);
        Assert.Contains("line 9", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_a_compiled_source_names_a_submodule()
    {
        const string Ninja = """
            build CMakeFiles/flecs_objects.dir/extern/flecs/distr/flecs.c.o: C_COMPILER__flecs_objects_unscanned_Release /repo/Loum/Native/extern/flecs/distr/flecs.c || cmake_object_order_depends_target_flecs_objects
              FLAGS = -O3 -isystem /repo/Loum/Native/extern/tracy/public
            build CMakeFiles/save_zstd.dir/extern/zstd/lib/decompress/huf_decompress_amd64.S.o: ASM_COMPILER__save_zstd_unscanned_Release /repo/Loum/Native/extern/zstd/lib/decompress/huf_decompress_amd64.S
            build CMakeFiles/save_lz4.dir/extern/lz4/lib/lz4.c.obj: C_COMPILER__save_lz4_unscanned_Release C$:/repo/Loum/Native/extern/lz4/lib/lz4.c
            build CMakeFiles/blosc2_static.dir/blosc/blosc2.c.obj: C_COMPILER__blosc2_static_unscanned_Release C$:/Users/A$ B/Loum/Native/extern/c-blosc2/blosc/blosc2.c
            build CMakeFiles/ours.dir/src/x.cpp.o: CXX_COMPILER__ours_unscanned_Release /work/extern/Messy/Loum/Native/src/x.cpp
            build CMakeFiles/loum_sources.dir/src/save.cpp.o: CXX_COMPILER__loum_sources_unscanned_Release /repo/Loum/Native/src/save.cpp
            build build.ninja: RERUN_CMAKE | /repo/Loum/Native/extern/c-blosc2/CMakeLists.txt
            build tracy.stamp: CUSTOM_COMMAND /repo/Loum/Native/extern/tracy/public/TracyClient.cpp
            """;

        Assert.Equal(
            ["c-blosc2", "flecs", "lz4", "zstd"],
            NoticesCheck.CompiledSubmodules(Ninja.Replace("\n", "\r\n"))
        );
    }

    [Fact]
    public void A_submodules_commit_is_read_through_its_gitdir()
    {
        var module = Submodule("flecs", gitDir: "../../modules/flecs");
        File.WriteAllText(
            Path.Combine(_folder, "modules", "flecs", "HEAD"),
            "fb55f3c25660425cfe1bc4cf5e6bff8b3f18a9b8\n"
        );

        Assert.Equal("fb55f3c25660425cfe1bc4cf5e6bff8b3f18a9b8", NoticesCheck.SubmoduleCommit(module));
    }

    [Fact]
    public void A_submodule_with_its_own_git_folder_is_read_there()
    {
        var module = Path.Combine(_folder, "extern", "lz4");
        Directory.CreateDirectory(Path.Combine(module, ".git"));
        File.WriteAllText(Path.Combine(module, ".git", "HEAD"), "ebb370ca83af193212df4dcbadcc5d87bc0de2f0");

        Assert.Equal("ebb370ca83af193212df4dcbadcc5d87bc0de2f0", NoticesCheck.SubmoduleCommit(module));
    }

    [Fact]
    public void A_branchs_commit_is_read_loose_then_packed()
    {
        var module = Submodule("zstd", gitDir: Path.Combine(_folder, "modules", "zstd")); // an absolute gitdir
        var gitDir = Path.Combine(_folder, "modules", "zstd");
        File.WriteAllText(Path.Combine(gitDir, "HEAD"), "ref: refs/heads/dev\n");
        File.WriteAllText(
            Path.Combine(gitDir, "packed-refs"),
            "# pack-refs with: peeled fully-peeled sorted\naaaa refs/heads/main\nbbbb refs/heads/dev\n"
        );

        Assert.Equal("bbbb", NoticesCheck.SubmoduleCommit(module));

        Directory.CreateDirectory(Path.Combine(gitDir, "refs", "heads"));
        File.WriteAllText(Path.Combine(gitDir, "refs", "heads", "dev"), "cccc\n");

        Assert.Equal("cccc", NoticesCheck.SubmoduleCommit(module));
    }

    [Fact]
    public void A_folder_that_isnt_a_checked_out_submodule_is_refused()
    {
        var empty = Path.Combine(_folder, "extern", "tracy");
        Directory.CreateDirectory(empty);

        var thrown = Assert.Throws<InvalidOperationException>(() => NoticesCheck.SubmoduleCommit(empty));
        Assert.Contains("git submodule update --init", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dot_git_file_naming_no_gitdir_is_refused()
    {
        var module = Path.Combine(_folder, "extern", "flecs");
        Directory.CreateDirectory(module);
        File.WriteAllText(Path.Combine(module, ".git"), "not a pointer");

        Assert.Throws<InvalidOperationException>(() => NoticesCheck.SubmoduleCommit(module));
    }

    [Fact]
    public void A_branch_its_git_folder_doesnt_hold_is_refused()
    {
        var module = Submodule("lz4", gitDir: "../../modules/lz4");
        File.WriteAllText(Path.Combine(_folder, "modules", "lz4", "HEAD"), "ref: refs/heads/gone\n");

        var thrown = Assert.Throws<InvalidOperationException>(() => NoticesCheck.SubmoduleCommit(module));
        Assert.Contains("refs/heads/gone", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_git_folder_without_HEAD_is_refused()
    {
        var module = Submodule("c-blosc2", gitDir: "../../modules/c-blosc2");

        Assert.Throws<InvalidOperationException>(() => NoticesCheck.SubmoduleCommit(module));
    }

    // extern/<name> with a .git file pointing at modules/<name>, created empty.
    private string Submodule(string name, string gitDir)
    {
        var module = Path.Combine(_folder, "extern", name);
        Directory.CreateDirectory(module);
        Directory.CreateDirectory(Path.Combine(_folder, "modules", name));
        File.WriteAllText(Path.Combine(module, ".git"), $"gitdir: {gitDir}\n");
        return module;
    }
}
