// The tests against loum_native built with AddressSanitizer and UBSan (decision 53), Linux only.
// Run from anywhere:
//
//   dotnet run --file Loum/Tools/Sanitize/Sanitize.cs
//
// Builds the clang-sanitize preset with the pinned toolchain (Loum/Native/Native.targets, the same
// path as `dotnet build`), then runs every test with that library (LOUM_NATIVE_DIR). ASan's
// runtime must be the first library of a process, so it is preloaded into the test processes
// only, through VSTest's environment for them; the dotnet and MSBuild processes stay as they are.
// A finding (out of bounds, use after free, overflow, misaligned access...) aborts the run, with
// the stack, and the tool fails.

using System.Diagnostics;

if (!OperatingSystem.IsLinux())
{
    Console.Error.WriteLine("The sanitizers run on Linux only (see decision 53).");
    return 1;
}

var root = FindRoot();
var nativeBuild = Path.Combine(root, "artifacts", "native", "clang-sanitize");

Run(
    "dotnet",
    $"msbuild \"{Path.Combine(root, "Loum", "Loum.csproj")}\" -t:LoumBuildNative "
        + "-p:LoumNativePreset=clang-sanitize -nologo -v:minimal"
);

// The runtime of the toolchain that built the library, as its clang's linker picks it for this
// machine: another clang's wouldn't match the library.
var llvm = File.ReadAllLines(Path.Combine(nativeBuild, "CMakeCache.txt"))
    .AsValueEnumerable()
    .First(l => l.StartsWith("LOUM_LLVM_DIR:", StringComparison.Ordinal))
    .Split('=', 2)[1];
var runtime = Capture(Path.Combine(llvm, "bin", "clang"), "-print-file-name=libclang_rt.asan.so").Trim();
if (!File.Exists(runtime))
{
    Console.Error.WriteLine(
        $"No ASan runtime in {llvm} (clang answered {runtime}): the pinned LLVM must ship compiler-rt."
    );
    return 1;
}

// detect_leaks=0: the .NET runtime keeps memory until exit on purpose, so every run would "leak".
// handle_segv=0: .NET turns some SIGSEGVs into NullReferenceException; ASan must leave them to it.
// allocator_may_return_null=1: a size no machine has fails like an allocation, for the tests that
// provoke LOUM_OUT_OF_MEMORY (decision 385's buffers), instead of ending the run.
const string Options = "detect_leaks=0:handle_segv=0:allow_user_segv_handler=1:allocator_may_return_null=1";

// loum_native_tests (decision 128) has no .NET runtime to excuse: it runs with leak detection on,
// so a form of operator new or a realloc that loses its block fails the run. NativeTests.cs gives
// it these instead of the inherited ones.
const string NativeTestsOptions = "detect_leaks=1:allocator_may_return_null=1";
Run(
    "dotnet",
    $"test \"{Path.Combine(root, "Messy.slnx")}\" -- "
        + $"\"RunConfiguration.EnvironmentVariables.LD_PRELOAD={runtime}\" "
        + $"\"RunConfiguration.EnvironmentVariables.ASAN_OPTIONS={Options}\" "
        + $"\"RunConfiguration.EnvironmentVariables.LOUM_NATIVE_TESTS_ASAN_OPTIONS={NativeTestsOptions}\" "
        + $"\"RunConfiguration.EnvironmentVariables.UBSAN_OPTIONS=print_stacktrace=1\"",
    environment: new() { ["LOUM_NATIVE_DIR"] = nativeBuild }
);
Console.WriteLine("No sanitizer finding.");
return 0;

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
