// The third-party notices' check (#57): a Release build fails when something it ships has no entry
// in THIRD_PARTY_NOTICES.md, or an entry names another version than the one shipped. What ships is
// read from the build itself, never from a list kept by hand: the packages whose files the build
// copies to its output (RuntimeCopyLocalItems and its kin, with their NuGet ids and versions), the
// native submodules the release preset compiles into loum_native (its build.ninja's compile steps,
// each submodule at the commit checked out) and the .NET runtime a self-contained publish bundles.
// An entry is found by its `Checked: <kind> <name> <version>` line. It runs as an MSBuild step
// (Notices.targets), fast and offline; the reader is plain C# so the tests compile it
// (LOUM_NOTICES_TESTS leaves the MSBuild task out). MSBuild compiles it against .NET Standard: no
// records, no LINQ needed.

#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace Loum.Build;

/// <summary>Something a build ships: a package, a native submodule or the .NET runtime, at one version.</summary>
internal sealed class ShippedDependency(string kind, string name, string version)
{
    /// <summary>`package`, `submodule` or `runtime`.</summary>
    public string Kind { get; } = kind;

    /// <summary>The NuGet id, the submodule's folder under Loum/Native/extern, or the runtime's name.</summary>
    public string Name { get; } = name;

    /// <summary>The package's version, the submodule's commit or the runtime's version.</summary>
    public string Version { get; } = version;

    public override string ToString() => $"{Kind} {Name} {Version}";
}

/// <summary>What the notices lack or have wrong, as an MSBuild error at a line of the notices file.</summary>
internal sealed class NoticeProblem(string code, int line, string message)
{
    /// <summary>LOUM1301 to LOUM1304 (LOUM1305, the file missing, is the task's).</summary>
    public string Code { get; } = code;

    /// <summary>The line of the notices file, from 1.</summary>
    public int Line { get; } = line;

    /// <summary>What's wrong and what to write instead.</summary>
    public string Message { get; } = message;

    public override string ToString() => $"({Line}): {Code}: {Message}";
}

/// <summary>Compares what a build ships with the entries of the notices file.</summary>
internal static class NoticesCheck
{
    /// <summary>The kinds an entry's `Checked:` line may name.</summary>
    private static readonly string[] Kinds = ["package", "submodule", "runtime"];

    private static readonly Regex CheckedLine = new(@"^Checked:(?<rest>.*)$");
    private static readonly Regex CheckedForm = new(@"^\s+(?<kind>\S+)\s+(?<name>\S+)\s+(?<version>\S+)\s*$");

    // A compile step of CMake's Ninja generator: `build <object>.o: <LANG>_COMPILER__<target>_... <source> ...`.
    // Ninja escapes a space, a colon and a dollar in a path as `$ `, `$:` and `$$` (C$:/Users/A B/...).
    private static readonly Regex CompileStep = new(
        @"^build (?:\$.|[^:$])+\.(?:o|obj): \w+_COMPILER__\S* (?<source>(?:\$.|[^\s$])+)"
    );
    private static readonly Regex NinjaEscape = new(@"\$(.)");

    // Under Loum/Native/extern only: a checkout under some other extern/ folder doesn't name our sources.
    private static readonly Regex ExternFolder = new(@"[/\\]Native[/\\]extern[/\\](?<name>[^/\\]+)[/\\]");

    private const string Rule = "(THIRD_PARTY_NOTICES.md's header, #57)";

    private sealed class Entry(ShippedDependency dependency, int line)
    {
        public ShippedDependency Dependency { get; } = dependency;
        public int Line { get; } = line;
    }

    /// <summary>
    /// What <paramref name="shipped"/> lacks in <paramref name="notices"/> (the notices file's
    /// text): a dependency with no entry (LOUM1301), an entry at another version (LOUM1302), a
    /// `Checked:` line not in its form (LOUM1303) or twice for one dependency (LOUM1304). Names
    /// compare without case, as NuGet's ids do; versions exactly. An entry nothing here ships
    /// isn't a problem: another project's build may ship it.
    /// </summary>
    internal static IReadOnlyList<NoticeProblem> Check(string notices, IEnumerable<ShippedDependency> shipped)
    {
        var problems = new List<NoticeProblem>();
        var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        var lines = notices.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var text = lines[i].TrimEnd('\r');
            var match = CheckedLine.Match(text);
            if (!match.Success)
                continue;
            var form = CheckedForm.Match(match.Groups["rest"].Value);
            if (!form.Success || Array.IndexOf(Kinds, form.Groups["kind"].Value) < 0)
            {
                problems.Add(
                    new NoticeProblem(
                        "LOUM1303",
                        i + 1,
                        $"'{text}' isn't a checked line: write `Checked: <kind> <name> <version>`, the kind one of {string.Join(", ", Kinds)} {Rule}"
                    )
                );
                continue;
            }
            var dependency = new ShippedDependency(
                form.Groups["kind"].Value,
                form.Groups["name"].Value,
                form.Groups["version"].Value
            );
            var key = Key(dependency);
            if (entries.TryGetValue(key, out var first))
            {
                problems.Add(
                    new NoticeProblem(
                        "LOUM1304",
                        i + 1,
                        $"{dependency.Kind} {dependency.Name} is checked at line {first.Line} already: one entry a dependency, one `Checked:` line for it {Rule}"
                    )
                );
                continue;
            }
            entries.Add(key, new Entry(dependency, i + 1));
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sorted = new List<ShippedDependency>(shipped);
        sorted.Sort(
            (a, b) =>
            {
                var byKey = StringComparer.OrdinalIgnoreCase.Compare(Key(a), Key(b));
                return byKey != 0 ? byKey : StringComparer.Ordinal.Compare(a.Version, b.Version);
            }
        );
        foreach (var dependency in sorted)
        {
            if (!seen.Add($"{Key(dependency)} {dependency.Version}"))
                continue;
            if (!entries.TryGetValue(Key(dependency), out var entry))
            {
                problems.Add(
                    new NoticeProblem(
                        "LOUM1301",
                        1,
                        $"{dependency} ships but has no entry: add one with its copyright lines, its whole licence text read from the dependency's own file, and the line `Checked: {dependency}` {Rule}"
                    )
                );
            }
            else if (!string.Equals(entry.Dependency.Version, dependency.Version, StringComparison.Ordinal))
            {
                problems.Add(
                    new NoticeProblem(
                        "LOUM1302",
                        entry.Line,
                        $"{dependency.Kind} {dependency.Name} ships at {dependency.Version}, its entry says {entry.Dependency.Version}: check its licence text and copyright lines at the new version, then write `Checked: {dependency}` {Rule}"
                    )
                );
            }
        }
        return problems;
    }

    /// <summary>
    /// The folders under extern/ whose sources a CMake Ninja build compiles, read from its
    /// build.ninja's compile steps (a folder only included, never compiled, isn't one). Sorted.
    /// </summary>
    internal static IReadOnlyList<string> CompiledSubmodules(string buildNinja)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var line in buildNinja.Split('\n'))
        {
            var step = CompileStep.Match(line.TrimEnd('\r'));
            if (!step.Success)
                continue;
            var folder = ExternFolder.Match(NinjaEscape.Replace(step.Groups["source"].Value, "$1"));
            if (folder.Success)
                names.Add(folder.Groups["name"].Value);
        }
        return [.. names];
    }

    /// <summary>
    /// The commit checked out in the submodule at <paramref name="folder"/>, read from its git
    /// files (no git process): its .git file's gitdir (or its .git folder), then HEAD, a detached
    /// commit or a branch's, loose or packed.
    /// </summary>
    /// <exception cref="InvalidOperationException">The folder isn't a checked-out git repository.</exception>
    internal static string SubmoduleCommit(string folder)
    {
        var dotGit = Path.Combine(folder, ".git");
        string gitDir;
        if (Directory.Exists(dotGit))
        {
            gitDir = dotGit;
        }
        else if (File.Exists(dotGit))
        {
            var pointer = File.ReadAllText(dotGit).Trim();
            const string Prefix = "gitdir:";
            if (!pointer.StartsWith(Prefix, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"{dotGit} doesn't name a gitdir: run `git submodule update --init`."
                );
            }
            gitDir = Path.GetFullPath(Path.Combine(folder, pointer.Substring(Prefix.Length).Trim()));
        }
        else
        {
            throw new InvalidOperationException(
                $"{folder} isn't a checked-out submodule (no .git): run `git submodule update --init`."
            );
        }

        var head = Path.Combine(gitDir, "HEAD");
        if (!File.Exists(head))
        {
            throw new InvalidOperationException(
                $"{folder}'s git folder {gitDir} has no HEAD: run `git submodule update --init` again."
            );
        }
        var target = File.ReadAllText(head).Trim();
        const string RefPrefix = "ref:";
        if (!target.StartsWith(RefPrefix, StringComparison.Ordinal))
            return target;

        var reference = target.Substring(RefPrefix.Length).Trim();
        var loose = Path.Combine(gitDir, reference.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(loose))
            return File.ReadAllText(loose).Trim();
        var packed = Path.Combine(gitDir, "packed-refs");
        if (File.Exists(packed))
        {
            foreach (var line in File.ReadAllLines(packed))
            {
                var parts = line.Split(' ');
                if (parts.Length == 2 && string.Equals(parts[1], reference, StringComparison.Ordinal))
                    return parts[0];
            }
        }
        throw new InvalidOperationException(
            $"{folder}'s HEAD names {reference}, which its git folder doesn't hold: check the submodule out at a commit (`git submodule update`)."
        );
    }

    private static string Key(ShippedDependency dependency) => $"{dependency.Kind} {dependency.Name}";
}

#if !LOUM_NOTICES_TESTS
/// <summary>The MSBuild task (Notices.targets): gathers what the build ships and reports what the notices lack.</summary>
public sealed class LoumCheckNotices : Microsoft.Build.Utilities.Task
{
    /// <summary>THIRD_PARTY_NOTICES.md.</summary>
    [Microsoft.Build.Framework.Required]
    public string NoticesFile { get; set; } = "";

    /// <summary>The files the build copies from packages, each with its NuGetPackageId and NuGetPackageVersion.</summary>
    public Microsoft.Build.Framework.ITaskItem[] PackageFiles { get; set; } = [];

    /// <summary>The .NET runtime a self-contained publish bundles (Microsoft.NETCore.App's version).</summary>
    [Microsoft.Build.Framework.Required]
    public string RuntimeVersion { get; set; } = "";

    /// <summary>The native release build's build.ninja; empty when the build skips the native library.</summary>
    public string NativeBuildFile { get; set; } = "";

    /// <summary>Loum/Native/extern, where the submodules are.</summary>
    public string ExternFolder { get; set; } = "";

    /// <summary>Reports each problem at its line of the notices file.</summary>
    public override bool Execute()
    {
        var shipped = new List<ShippedDependency>();
        foreach (var file in PackageFiles)
        {
            var id = file.GetMetadata("NuGetPackageId");
            var version = file.GetMetadata("NuGetPackageVersion");
            if (id.Length > 0 && version.Length > 0)
                shipped.Add(new ShippedDependency("package", id, version));
        }
        shipped.Add(new ShippedDependency("runtime", "Microsoft.NETCore.App", RuntimeVersion));

        if (NativeBuildFile.Length > 0)
        {
            if (!File.Exists(NativeBuildFile))
            {
                Log.LogError(
                    $"The notices' check reads the native build's {NativeBuildFile}, which isn't there: build Loum first (#57)."
                );
                return false;
            }
            try
            {
                var names = NoticesCheck.CompiledSubmodules(File.ReadAllText(NativeBuildFile));
                if (names.Count == 0)
                {
                    // Flecs is always compiled: none found means the build file's form changed under the reader.
                    Log.LogError(
                        $"The notices' check found no submodule compiled in {NativeBuildFile}: has CMake's Ninja output changed? Update NoticesCheck.CompiledSubmodules (#57)."
                    );
                    return false;
                }
                foreach (var name in names)
                {
                    shipped.Add(
                        new ShippedDependency(
                            "submodule",
                            name,
                            NoticesCheck.SubmoduleCommit(Path.Combine(ExternFolder, name))
                        )
                    );
                }
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Log.LogError($"The notices' check couldn't read the native build or a submodule's commit: {e.Message}");
                return false;
            }
        }

        if (!File.Exists(NoticesFile))
        {
            Log.LogError(
                null,
                "LOUM1305",
                null,
                NoticesFile,
                0,
                0,
                0,
                0,
                "THIRD_PARTY_NOTICES.md is missing: a release build ships third-party code, each with its notice (#57)."
            );
            return false;
        }
        string notices;
        try
        {
            notices = File.ReadAllText(NoticesFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.LogError(null, "LOUM1305", null, NoticesFile, 0, 0, 0, 0, $"Couldn't read the notices: {e.Message}");
            return false;
        }
        foreach (var problem in NoticesCheck.Check(notices, shipped))
            Log.LogError(null, problem.Code, null, NoticesFile, problem.Line, 0, 0, 0, problem.Message);
        return !Log.HasLoggedErrors;
    }
}
#endif
