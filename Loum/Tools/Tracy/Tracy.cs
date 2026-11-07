// Tracy's viewer, built from the very submodule the Profile build's client comes from (decision
// 370), so the two are always the same version. Run from anywhere, while or before a Profile run:
//
//   dotnet run --file Loum/Tools/Tracy/Tracy.cs
//   dotnet run -c Profile --project Messy/Cli -- run Messy/Data
//
// The first time it builds the clang-profile library (for the pinned toolchain's paths), then the
// viewer with the same CMake, Ninja and clang into artifacts/tracy/ (a few minutes: CMake fetches
// the viewer's own libraries), and opens it, connecting to 127.0.0.1, where the Profile build's
// client listens. Later runs rebuild only what changed. Linux uses Wayland, or X11 when no Wayland
// session runs (the viewer's LEGACY backend); its GUI development libraries are setup.sh's to
// check. `--build` builds without opening it.

using System.Diagnostics;

var root = FindRoot();
var openIt = !args.AsValueEnumerable().Contains("--build");

Run(
    "dotnet",
    $"msbuild \"{Path.Combine(root, "Loum", "Loum.csproj")}\" -t:LoumBuildNative "
        + "-p:LoumNativePreset=clang-profile -nologo -v:minimal"
);

// The pinned toolchain the library was built with, as its CMake cache names it.
var cache = File.ReadAllLines(Path.Combine(root, "artifacts", "native", "clang-profile", "CMakeCache.txt"));
string Cached(string name) =>
    cache.AsValueEnumerable().First(l => l.StartsWith($"{name}:", StringComparison.Ordinal)).Split('=', 2)[1];
var llvm = Cached("LOUM_LLVM_DIR");
var cmake = Cached("CMAKE_COMMAND");
var ninja = Cached("CMAKE_MAKE_PROGRAM");
var exe = OperatingSystem.IsWindows() ? ".exe" : "";

// Wayland unless no Wayland session runs: the viewer's X11 backend is its LEGACY one.
var x11 = OperatingSystem.IsLinux() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
var build = Path.Combine(root, "artifacts", "tracy", x11 ? "x11" : "build");
if (!File.Exists(Path.Combine(build, "build.ninja")))
{
    Run(
        cmake,
        $"-S \"{Path.Combine(root, "Loum", "Native", "extern", "tracy", "profiler")}\" -B \"{build}\" -G Ninja "
            + "-DCMAKE_BUILD_TYPE=Release "
            + $"\"-DCMAKE_C_COMPILER={Path.Combine(llvm, "bin", "clang" + exe)}\" "
            + $"\"-DCMAKE_CXX_COMPILER={Path.Combine(llvm, "bin", "clang++" + exe)}\" "
            + $"\"-DCMAKE_MAKE_PROGRAM={ninja}\" "
            + $"\"-DCPM_SOURCE_CACHE={Path.Combine(root, "artifacts", "tracy", "cpm")}\" "
            // Some of the libraries CMake fetches for it still ask for CMake older than 3.5.
            + "-DCMAKE_POLICY_VERSION_MINIMUM=3.5 "
            // No link-time optimisation: it needs LLVM's linker plugin, which the pinned LLVM
            // doesn't ship (our library links with the system's linker too).
            + "-DNO_LTO=ON"
            + (x11 ? " -DLEGACY=ON" : "")
    );
}
Run(cmake, $"--build \"{build}\" --parallel");

var viewer = Path.Combine(build, "tracy-profiler" + exe);
if (!openIt)
{
    Console.WriteLine($"Built {viewer}.");
    return 0;
}

// Connects to the client on this machine: the Profile build listens there only (decision 358).
using var opened = Process.Start(
    new ProcessStartInfo(viewer, "-a 127.0.0.1") { UseShellExecute = false, WorkingDirectory = root }
);
Console.WriteLine(
    $"Opened Tracy's viewer on 127.0.0.1. Run a Profile build to see it: dotnet run -c Profile --project Messy/Cli -- run Messy/Data"
);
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

static void Run(string file, string arguments)
{
    Console.WriteLine($"> {Path.GetFileName(file)} {arguments}");
    using var process = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false })!; // !: Start returns null only for a shell-executed document
    process.WaitForExit();
    if (process.ExitCode != 0)
    {
        throw new InvalidOperationException(
            $"{Path.GetFileName(file)} exited with {process.ExitCode}: see its output above. On Linux, "
                + "./setup.sh names the GUI development packages the viewer needs."
        );
    }
}
