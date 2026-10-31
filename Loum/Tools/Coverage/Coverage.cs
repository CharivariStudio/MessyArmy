// Coverage of the whole repo: C# (coverlet) and our native sources (Clang source-based coverage),
// in one HTML report under artifacts/coverage/report. Run from anywhere:
//
//   dotnet run --file Loum/Tools/Coverage/Coverage.cs                  C# and native
//   dotnet run --file Loum/Tools/Coverage/Coverage.cs -- --no-native   C# only
//
// Native: builds the clang-coverage preset with the pinned toolchain (Loum/Native/Native.targets,
// the same path as `dotnet build`), then points the tests at that library through
// LOUM_NATIVE_DIR. Every process that loads it writes a .profraw (LLVM_PROFILE_FILE), so C#
// tests and future C++ test executables (listed by name below) all count. Flecs is never measured.

using System.Diagnostics;

var root = FindRoot();
var output = Path.Combine(root, "artifacts", "coverage");
var native = !args.Contains("--no-native");
var nativeBuild = Path.Combine(root, "artifacts", "native", "clang-coverage");
var profiles = Path.Combine(output, "native");

if (Directory.Exists(output)) Directory.Delete(output, recursive: true);
Directory.CreateDirectory(profiles);

Run("dotnet", "tool restore");

var environment = new Dictionary<string, string>();
if (native)
{
    Run("dotnet", $"msbuild \"{Path.Combine(root, "Loum", "Loum.csproj")}\" -t:LoumBuildNative " +
                  "-p:LoumNativePreset=clang-coverage -nologo -v:minimal");
    environment["LOUM_NATIVE_DIR"] = nativeBuild;
    environment["LLVM_PROFILE_FILE"] = Path.Combine(profiles, "%p.profraw");
}

Run("dotnet", $"test \"{Path.Combine(root, "Messy.slnx")}\" --collect \"XPlat Code Coverage\" " +
              $"--settings \"{Path.Combine(root, "Loum", "Tools", "Coverage", "coverage.runsettings")}\" " +
              $"--results-directory \"{Path.Combine(output, "csharp")}\"", environment: environment);

var reports = Path.Combine(output, "csharp", "**", "coverage.cobertura.xml");
if (native) reports += ";" + NativeReport();

Run("dotnet", $"reportgenerator \"-reports:{reports}\" \"-targetdir:{Path.Combine(output, "report")}\" " +
              "-reporttypes:Html;TextSummary \"-title:Loum and Messy\"");

Console.WriteLine();
Console.WriteLine(File.ReadAllText(Path.Combine(output, "report", "Summary.txt")));
Console.WriteLine($"Report: {Path.Combine(output, "report", "index.html")}");
return 0;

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
    Run(Path.Combine(llvm, "llvm-profdata"),
        $"merge -sparse {string.Join(" ", raw.Select(f => $"\"{f}\""))} -o \"{profdata}\"");

    // The instrumented binaries the preset builds, by name: a glob would also pick up what another
    // OS's build left in the folder, and miss Unix executables, which have no extension. A C++
    // test target, when there is one, is added here.
    string[] binaries =
        ["loum_native" + (OperatingSystem.IsWindows() ? ".dll" : OperatingSystem.IsMacOS() ? ".dylib" : ".so")];
    var objects = binaries.Select(b => Path.Combine(nativeBuild, b)).Where(File.Exists)
        .Select(f => $"-object \"{f}\"");
    var common = $"-instr-profile=\"{profdata}\" -ignore-filename-regex=\"extern\" {string.Join(" ", objects)}";
    Run(Path.Combine(llvm, "llvm-cov"), $"report {common}");
    File.WriteAllText(lcov, Capture(Path.Combine(llvm, "llvm-cov"), $"export -format=lcov {common}"));
    return lcov;
}

// The LLVM tools of the pinned toolchain the preset was configured with.
string LlvmBin()
{
    var cache = File.ReadAllLines(Path.Combine(nativeBuild, "CMakeCache.txt"));
    return Path.Combine(cache.First(l => l.StartsWith("LOUM_LLVM_DIR:")).Split('=', 2)[1], "bin");
}

static string FindRoot()
{
    for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir != null; dir = dir.Parent)
        if (File.Exists(Path.Combine(dir.FullName, "Messy.slnx"))) return dir.FullName;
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
    if (process.ExitCode != 0) Environment.Exit(process.ExitCode);
    return text;
}

Process Start(string file, string arguments, string? workingDirectory, Dictionary<string, string>? environment, bool redirect)
{
    var info = new ProcessStartInfo(file, arguments)
    {
        WorkingDirectory = workingDirectory ?? root,
        RedirectStandardOutput = redirect,
    };
    foreach (var (key, value) in environment ?? []) info.Environment[key] = value;
    return Process.Start(info)!;   // !: null only when UseShellExecute reuses a process, which is off here
}
