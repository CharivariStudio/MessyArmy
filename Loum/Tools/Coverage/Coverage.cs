// Coverage of the whole repo: C# (coverlet) and our native sources (Clang source-based coverage),
// in one HTML report under artifacts/coverage/report. Run from anywhere:
//
//   dotnet run --file Loum/Tools/Coverage/Coverage.cs                  C# and native
//   dotnet run --file Loum/Tools/Coverage/Coverage.cs -- --no-native   C# only
//   dotnet run --file Loum/Tools/Coverage/Coverage.cs -- --min-csharp 95 --min-native 95
//                                                                     fails below either floor (CI)
//
// A floor is line coverage, per language (decision 126): C# and native are measured apart, so
// good numbers in one can't hide untested code in the other.
//
// Native: builds the clang-coverage preset with the pinned toolchain (Loum/Native/Native.targets,
// the same path as `dotnet build`), then points the tests at that library through
// LOUM_NATIVE_DIR. Every process that loads it writes a .profraw (LLVM_PROFILE_FILE), so the C#
// tests and loum_native_tests, which they run (listed by name below), all count. Flecs is never measured.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

var root = FindRoot();
var output = Path.Combine(root, "artifacts", "coverage");
var native = !args.Contains("--no-native");
var nativeBuild = Path.Combine(root, "artifacts", "native", "clang-coverage");
var profiles = Path.Combine(output, "native");
var minCSharp = Floor("--min-csharp");
var minNative = Floor("--min-native");
if (minNative is not null && !native)
{
    Console.Error.WriteLine("--min-native needs the native coverage: drop --no-native.");
    return 1;
}

if (Directory.Exists(output))
    Directory.Delete(output, recursive: true);
Directory.CreateDirectory(profiles);

Run("dotnet", "tool restore");

var environment = new Dictionary<string, string>();
if (native)
{
    Run(
        "dotnet",
        $"msbuild \"{Path.Combine(root, "Loum", "Loum.csproj")}\" -t:LoumBuildNative "
            + "-p:LoumNativePreset=clang-coverage -nologo -v:minimal"
    );
    environment["LOUM_NATIVE_DIR"] = nativeBuild;
    environment["LLVM_PROFILE_FILE"] = Path.Combine(profiles, "%p.profraw");
}

Run(
    "dotnet",
    $"test \"{Path.Combine(root, "Messy.slnx")}\" --collect \"XPlat Code Coverage\" "
        + $"--settings \"{Path.Combine(root, "Loum", "Tools", "Coverage", "coverage.runsettings")}\" "
        + $"--results-directory \"{Path.Combine(output, "csharp")}\"",
    environment: environment
);

var csharpReports = Path.Combine(output, "csharp", "**", "coverage.cobertura.xml");
var nativeReports = native ? NativeReport() : null;
var reports = nativeReports is null ? csharpReports : csharpReports + ";" + nativeReports;

Run(
    "dotnet",
    $"reportgenerator \"-reports:{reports}\" \"-targetdir:{Path.Combine(output, "report")}\" "
        + "-reporttypes:Html;TextSummary \"-title:Loum and Messy\""
);

Console.WriteLine();
Console.WriteLine(File.ReadAllText(Path.Combine(output, "report", "Summary.txt")));
Console.WriteLine($"Report: {Path.Combine(output, "report", "index.html")}");

var below = false;

// The C# assemblies the floor covers: one coverlet couldn't instrument is skipped with a mere
// warning, and the floor would pass on what's left.
string[] measured =
[
    "Loum",
    "Loum.Analyzers",
    "Loum.Generators",
    "Loum.Godot.Generators",
    "Loum.Presentation.Generators",
    "Messy.Game",
];
if (minCSharp is { } csharpFloor)
    below |= Below("C#", csharpReports, csharpFloor, measured);
if (minNative is { } nativeFloor && nativeReports is not null)
    below |= Below("native", nativeReports, nativeFloor, []);
return below ? 1 : 0;

// The floor given after `name`, a percentage, or null when it isn't given.
decimal? Floor(string name)
{
    var at = Array.IndexOf(args, name);
    if (at < 0)
        return null;
    if (
        at + 1 < args.Length
        && decimal.TryParse(args[at + 1], NumberStyles.Number, CultureInfo.InvariantCulture, out var floor)
        && floor is >= 0 and <= 100
    )
    {
        return floor;
    }
    Console.Error.WriteLine($"{name} takes a percentage from 0 to 100: `{name} 90`.");
    Environment.Exit(1);
    return null;
}

// Whether one language's line coverage is below its floor, or an assembly it must measure is
// missing: its reports alone, through ReportGenerator, which merges what several test projects
// measured of one assembly. Each source line counts once (llvm-cov's own report counts a lambda's
// lines twice, once for the lambda and once for its function).
bool Below(string language, string languageReports, decimal floor, string[] required)
{
    var folder = Path.Combine(
        output,
        "summary-" + language.ToLowerInvariant().Replace("#", "sharp", StringComparison.Ordinal)
    );
    Run("dotnet", $"reportgenerator \"-reports:{languageReports}\" \"-targetdir:{folder}\" -reporttypes:JsonSummary");
    using var summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "Summary.json")));
    // From the counts, not the rounded percentage: 89.96 % must not pass a 90 % floor. No line
    // measured at all (no test loaded the instrumented library) counts as none covered.
    var totals = summary.RootElement.GetProperty("summary");
    var coverable = totals.GetProperty("coverablelines").GetInt32();
    var coverage = coverable == 0 ? 0m : 100m * totals.GetProperty("coveredlines").GetInt32() / coverable;
    coverage = Math.Floor(coverage * 100) / 100; // shown to two places, never rounded up
    var found = summary
        .RootElement.GetProperty("coverage")
        .GetProperty("assemblies")
        .EnumerateArray()
        .AsValueEnumerable()
        .Select(static assembly => assembly.GetProperty("name").GetString())
        .ToHashSet(StringComparer.Ordinal);
    var missing = required.AsValueEnumerable().Where(name => !found.Contains(name)).ToArray();
    foreach (var name in missing)
        Console.WriteLine($"{language}: {name} wasn't measured (see coverlet's warnings above).");
    var failed = coverage < floor || missing.Length > 0;
    Console.WriteLine(
        $"{language} line coverage: {coverage.ToString(CultureInfo.InvariantCulture)} % "
            + $"(floor {floor.ToString(CultureInfo.InvariantCulture)} %){(coverage < floor ? ": below the floor" : "")}"
    );
    return failed;
}

// Merges the .profraw files and exports them as lcov, which ReportGenerator reads with the C#
// results. Returns the lcov path.
string NativeReport()
{
    var raw = Directory.GetFiles(profiles, "*.profraw");
    var lcov = Path.Combine(profiles, "native.lcov");
    if (raw.Length == 0)
    {
        Console.WriteLine("No native profile: no test loaded the instrumented library.");
        File.WriteAllText(lcov, "");
        return lcov;
    }

    var llvm = LlvmBin();
    var profdata = Path.Combine(profiles, "native.profdata");
    Run(
        Path.Combine(llvm, "llvm-profdata"),
        $"merge -sparse {raw.AsValueEnumerable().Select(f => $"\"{f}\"").JoinToString(" ")} -o \"{profdata}\""
    );

    // The instrumented binaries the preset builds, by name: a glob would also pick up what another
    // OS's build left in the folder, and miss Unix executables, which have no extension. The
    // native tests (decision 128) run our sources too, so their profile counts.
    string[] binaries =
    [
        "loum_native"
            + (
                OperatingSystem.IsWindows() ? ".dll"
                : OperatingSystem.IsMacOS() ? ".dylib"
                : ".so"
            ),
        "loum_native_tests" + (OperatingSystem.IsWindows() ? ".exe" : ""),
    ];
    var objects = binaries
        .AsValueEnumerable()
        .Select(b => Path.Combine(nativeBuild, b))
        .Where(File.Exists)
        .Select(f => $"-object \"{f}\"");
    // Flecs and Tracy, by their folder: llvm-cov searches the whole path, so a bare "extern" also dropped every
    // file of a clone under /mnt/external/ or ~/externals/ (native coverage 0 %, below any floor).
    var common =
        $"-instr-profile=\"{profdata}\" -ignore-filename-regex=\"Loum[/\\\\]Native[/\\\\]extern[/\\\\]\" {objects.JoinToString(" ")}";
    Console.WriteLine("Native, by file (llvm-cov counts a lambda's lines twice: the floor uses the report's numbers):");
    Run(Path.Combine(llvm, "llvm-cov"), $"report {common}");
    File.WriteAllText(lcov, Capture(Path.Combine(llvm, "llvm-cov"), $"export -format=lcov {common}"));
    return lcov;
}

// The LLVM tools of the pinned toolchain the preset was configured with.
string LlvmBin()
{
    var cache = File.ReadAllLines(Path.Combine(nativeBuild, "CMakeCache.txt"));
    return Path.Combine(
        cache.AsValueEnumerable().First(l => l.StartsWith("LOUM_LLVM_DIR:", StringComparison.Ordinal)).Split('=', 2)[1],
        "bin"
    );
}

static string FindRoot()
{
    for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir != null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, "Messy.slnx")))
            return dir.FullName;
    }

    throw new InvalidOperationException("Run from inside the Messy repo (no Messy.slnx found above).");
}

void Run(string file, string arguments, string? workingDirectory = null, Dictionary<string, string>? environment = null)
{
    Console.WriteLine($"> {Path.GetFileName(file)} {arguments}");
    using var process = Start(file, arguments, workingDirectory, environment, redirect: false);
    process.WaitForExit();
    if (process.ExitCode != 0)
    {
        Console.Error.WriteLine($"{Path.GetFileName(file)} failed with exit code {process.ExitCode}.");
        Environment.Exit(process.ExitCode);
    }
}

string Capture(string file, string arguments)
{
    using var process = Start(file, arguments, null, null, redirect: true);
    var text = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0)
        Environment.Exit(process.ExitCode);
    return text;
}

Process Start(
    string file,
    string arguments,
    string? workingDirectory,
    Dictionary<string, string>? environment,
    bool redirect
)
{
    var info = new ProcessStartInfo(file, arguments)
    {
        WorkingDirectory = workingDirectory ?? root,
        RedirectStandardOutput = redirect,
    };
    foreach (var (key, value) in environment ?? [])
        info.Environment[key] = value;
    return Process.Start(info)!; // !: null only when UseShellExecute reuses a process, which is off here
}
