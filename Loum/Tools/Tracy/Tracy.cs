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
//
// Headless (decision 493), a run recorded to a file with no viewer, its zones then exported to CSV:
//
//   dotnet run --file Loum/Tools/Tracy/Tracy.cs -- --capture artifacts/tracy/run.tracy
//   dotnet run -c Profile --project Messy/Cli -- run Messy/Data
//
// builds Tracy's own `capture` and `csvexport` from the same submodule, with the same toolchain,
// into artifacts/tracy/capture/ and csvexport/ (no GUI library needed), waits for the Profile run on
// 127.0.0.1 and records it until it ends, then writes each zone's statistics (count, total, mean,
// min, max, by name and source line) to the file beside it, `run.csv`. The `.tracy` file opens in
// the viewer: File > Open. `--port 8197` listens on a port of its own, the run given it as
// `TRACY_PORT=8197`: another Profile process on the machine (tests, a CI runner) holds Tracy's 8086
// first, and the capture would record that one instead.

using System.Diagnostics;

var root = FindRoot();
var openIt = !args.AsValueEnumerable().Contains("--build");
var at = Array.IndexOf(args, "--capture");
if (at >= 0 && (at + 1 >= args.Length || args[at + 1].StartsWith("--", StringComparison.Ordinal)))
{
    Console.Error.WriteLine("usage: Tracy.cs [--build | --capture <file.tracy> [--port <port>]]");
    return 1;
}
var captureTo = at >= 0 ? Path.GetFullPath(args[at + 1]) : null;

// The port the capture listens for: Tracy's own, 8086, unless said. Another Profile process on the machine (a test
// run, CI's runner) takes 8086 first, and the capture would record it: a port of its own, given the run as TRACY_PORT,
// records that run alone.
var portAt = Array.IndexOf(args, "--port");
var port = 8086;
if (
    portAt >= 0
    && (
        captureTo is null
        || portAt + 1 >= args.Length
        || !int.TryParse(args[portAt + 1], out port)
        || port is < 1 or > 65535
    )
)
{
    Console.Error.WriteLine("usage: Tracy.cs [--build | --capture <file.tracy> [--port <port>]]");
    return 1;
}
if (captureTo is not null && string.Equals(Path.GetExtension(captureTo), ".csv", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("The capture is a .tracy file: its zones go to the .csv beside it.");
    return 1;
}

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

if (captureTo is not null)
{
    // Decision 493: the capture and the export, then the run they wait for.
    var capture = Built("capture", "tracy-capture");
    var csvexport = Built("csvexport", "tracy-csvexport");
    _ = Directory.CreateDirectory(Path.GetDirectoryName(captureTo)!); // !: a full path has a folder
    var asPort = port == 8086 ? "" : $"TRACY_PORT={port} ";
    Console.WriteLine(
        $"Waiting for a Profile run on 127.0.0.1:{port} to record it to {captureTo}: "
            + $"{asPort}dotnet run -c Profile --project Messy/Cli -- run Messy/Data"
    );
    Run(capture, $"-o \"{captureTo}\" -a 127.0.0.1 -p {port} -f");
    var csv = Path.ChangeExtension(captureTo, ".csv");
    var exporting = new ProcessStartInfo(csvexport, $"\"{captureTo}\"")
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
    };
    using (var export = Process.Start(exporting)!) // !: Start returns null only for a shell-executed document
    {
        File.WriteAllText(csv, export.StandardOutput.ReadToEnd());
        export.WaitForExit();
        if (export.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"tracy-csvexport exited with {export.ExitCode}: see its output above."
            );
        }
    }
    Console.WriteLine($"Recorded {captureTo}; its zones in {csv}.");
    return 0;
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

// One of Tracy's command-line programs, the submodule's `folder`, built as the viewer is, configured
// again only when its options changed, into artifacts/tracy/<folder>: the program's path. It needs no
// GUI library; on Windows the same flags as the viewer's but its GUI libraries'.
string Built(string folder, string program)
{
    var into = Path.Combine(root, "artifacts", "tracy", folder);
    var options =
        $"-S \"{Path.Combine(root, "Loum", "Native", "extern", "tracy", folder)}\" -B \"{into}\" -G Ninja "
        + "-DCMAKE_BUILD_TYPE=Release "
        + $"\"-DCMAKE_C_COMPILER={clang}\" "
        + $"\"-DCMAKE_CXX_COMPILER={clangxx}\" "
        + $"\"-DCMAKE_MAKE_PROGRAM={ninja}\" "
        + $"\"-DCPM_SOURCE_CACHE={Path.Combine(root, "artifacts", "tracy", "cpm").Replace('\\', '/')}\" "
        + "-DCMAKE_POLICY_VERSION_MINIMUM=3.5 -DNO_LTO=ON"
        + (
            OperatingSystem.IsWindows()
                ? " -DNO_ISA_EXTENSIONS=ON -DCMAKE_C_FLAGS=-march=native "
                    + $"\"-DCMAKE_CXX_FLAGS=-march=native -include \\\"{mingw}\\\"\" "
                    + "\"-DCMAKE_EXE_LINKER_FLAGS=-static -lsecur32\""
                : ""
        );
    var stamp = Path.Combine(into, ".loum-configured");
    if (!File.Exists(Path.Combine(into, "build.ninja")) || !File.Exists(stamp) || File.ReadAllText(stamp) != options)
    {
        Run(cmake, "--fresh " + options);
        File.WriteAllText(stamp, options);
    }
    Run(cmake, $"--build \"{into}\" --parallel");
    return Path.Combine(into, program + exe);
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

static void Run(string file, string arguments)
{
    Console.WriteLine($"> {Path.GetFileName(file)} {arguments}");
    using var process = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false })!; // !: Start returns null only for a shell-executed document
    process.WaitForExit();
    if (process.ExitCode != 0)
    {
        throw new InvalidOperationException(
            $"{Path.GetFileName(file)} exited with {process.ExitCode}: see its output above. On Linux, "
                + "./setup.sh names the GUI development packages the viewer needs (the capture needs none)."
        );
    }
}
