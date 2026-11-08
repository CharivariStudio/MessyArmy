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
// check. Windows needs nothing else: TracyMingw.hpp supplies what its toolchain lacks. `--build`
// builds without opening it.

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

// Forward slashes: CMake reads a backslash in a path it's given as an escape.
var clang = Path.Combine(llvm, "bin", "clang" + exe).Replace('\\', '/');
var clangxx = Path.Combine(llvm, "bin", "clang++" + exe).Replace('\\', '/');
var mingw = Path.Combine(root, "Loum", "Tools", "Tracy", "TracyMingw.hpp").Replace('\\', '/');

// The viewer's build runs a CMake of its own for a helper, `embed`, given no compiler or Ninja of
// ours, and Windows has none on its PATH: only the environment can tell it. It then runs the helper,
// which finds the toolchain's C++ library on that PATH.
if (OperatingSystem.IsWindows())
{
    Environment.SetEnvironmentVariable("CC", clang);
    Environment.SetEnvironmentVariable("CXX", clangxx);
    Environment.SetEnvironmentVariable(
        "PATH",
        string.Join(
            Path.PathSeparator,
            Path.Combine(llvm, "bin"),
            Path.GetDirectoryName(ninja),
            Environment.GetEnvironmentVariable("PATH")
        )
    );
}

// Wayland unless no Wayland session runs: the viewer's X11 backend is its LEGACY one.
var x11 = OperatingSystem.IsLinux() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
var build = Path.Combine(root, "artifacts", "tracy", x11 ? "x11" : "build");
var configure =
    $"-S \"{Path.Combine(root, "Loum", "Native", "extern", "tracy", "profiler")}\" -B \"{build}\" -G Ninja "
    + "-DCMAKE_BUILD_TYPE=Release "
    + $"\"-DCMAKE_C_COMPILER={clang}\" "
    + $"\"-DCMAKE_CXX_COMPILER={clangxx}\" "
    + $"\"-DCMAKE_MAKE_PROGRAM={ninja}\" "
    + $"\"-DCPM_SOURCE_CACHE={Path.Combine(root, "artifacts", "tracy", "cpm").Replace('\\', '/')}\" "
    // Some of the libraries CMake fetches for it still ask for CMake older than 3.5.
    + "-DCMAKE_POLICY_VERSION_MINIMUM=3.5 "
    // No link-time optimisation: it needs LLVM's linker plugin, which the pinned LLVM
    // doesn't ship (our library links with the system's linker too).
    + "-DNO_LTO=ON"
    + (x11 ? " -DLEGACY=ON" : "")
    // Windows: Tracy's CMake gives every compiler there MSVC's /arch:AVX2, so what Linux gets
    // is asked for by hand. The viewer carries the C++ library, so it runs from anywhere, and
    // links what Tracy's CMake asks only of its client (secur32). Its libraries are all
    // fetched, never a pkg-config's that some other tool put on the PATH.
    + (
        OperatingSystem.IsWindows()
            ? " -DNO_ISA_EXTENSIONS=ON -DCMAKE_C_FLAGS=-march=native "
                + $"\"-DCMAKE_CXX_FLAGS=-march=native -include \\\"{mingw}\\\"\" "
                + "\"-DCMAKE_EXE_LINKER_FLAGS=-static -lsecur32\" "
                + "-DDOWNLOAD_GLFW=ON -DDOWNLOAD_FREETYPE=ON -DDOWNLOAD_LIBCURL=ON -DDOWNLOAD_PUGIXML=ON"
            : ""
    );

// CMake reads its options only as it configures, so what it was last configured with is kept: a
// changed one, or a folder from before, configures again, as Native.targets does for the library.
// From scratch: a new compiler over an old cache would drop every other option, and still succeed.
var configured = Path.Combine(build, ".loum-configured");
if (
    !File.Exists(Path.Combine(build, "build.ninja"))
    || !File.Exists(configured)
    || File.ReadAllText(configured) != configure
)
{
    Run(cmake, "--fresh " + configure);
    File.WriteAllText(configured, configure);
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
