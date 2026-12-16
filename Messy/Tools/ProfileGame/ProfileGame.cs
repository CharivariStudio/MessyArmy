// The Godot game run as its profiling build, `-c Profile` (decision 369), so Tracy sees its frames (#416). Run from
// anywhere:
//
//   dotnet run --file Messy/Tools/ProfileGame/ProfileGame.cs [-- [--capture <file.tracy>] [--port <port>]
//       [--data <folder> | --no-build] [-- <Godot's arguments>]]
//
// Godot's editor binary loads the game's assemblies from MessyArmy/.godot/mono/temp/bin/Debug/ and nowhere else,
// whatever the build, so this builds `MessyArmy/MessyArmy.csproj -c Profile` (into its .godot/mono/temp/bin/Profile/),
// moves the Debug folder aside, puts a copy of the Profile build in its place, and runs `./godot` with Godot's
// arguments (`--path MessyArmy res://Scenes/Main.tscn` unless given) and TRACY_PORT set (Tracy's 8086 unless
// `--port`). With `--capture`, Tracy's headless capture (Loum/Tools/Tracy/Tracy.cs, decision 493) records the run to
// that file, its zones' statistics in the .csv beside it; without, open Tracy's viewer first. `--data` bakes the
// Profile build from
// another data folder, relative to the repo's root, as SmokeJpsw does; the Debug build keeps its own content, and
// Messy.Game's committed trait components, which that build wrote from the folder, are written from Messy/Data again.
// `--no-build` runs the Profile build as it is, so that runs measured one after the other don't each build first.
//
// The Debug folder is put back once the run ends, failing or not. Ctrl+C stops the run, and on Linux and macOS SIGTERM
// and SIGHUP do too; none stops the putting back, which only moves folders. A hard kill (SIGKILL, a crash, Windows
// closing the console) leaves the Profile build in Debug's place: this tool's next run puts Debug back first, and so
// does the next `dotnet build MessyArmy/MessyArmy.csproj`, its files all differing. It refuses to start while a Godot editor has the
// project open (Linux, by the editor's command line), as that editor would load the Profile build. Its exit code is
// Godot's, or the first failing step's. CI builds it (`fast`), never runs it: Godot isn't on the runners.

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

var root = FindRoot();
var game = Path.Combine(root, "MessyArmy"); // Godot's project (decision 519)
var bin = Path.Combine(game, ".godot", "mono", "temp", "bin");
var debug = Path.Combine(bin, "Debug");
var profile = Path.Combine(bin, "Profile");
var kept = Path.Combine(bin, "Debug.kept-by-profile-game"); // the Debug build, aside while the Profile one runs
var stamp = Path.Combine(bin, "profile-game.swapped"); // there while a run has Debug set aside
string[] traitComponents =
[
    "run",
    "--project",
    "Loum/Tools/TraitComponents",
    "--",
    "Messy/Data",
    "Messy/Game/Generated/TraitComponents.g.cs",
    "Messy.Game.TraitComponents",
    "write",
];
const string Usage =
    "usage: ProfileGame.cs [--capture <file.tracy>] [--port <port>] [--data <folder> | --no-build] "
    + "[-- <Godot's arguments>]";

// The tool's own arguments, then Godot's after a `--`.
var split = Array.IndexOf(args, "--");
var own = split >= 0 ? args[..split] : args;
string[] godotArgs = split >= 0 ? args[(split + 1)..] : ["--path", "MessyArmy", "res://Scenes/Main.tscn"];
string? capture = null;
string? data = null;
var build = true;
var port = 8086;
for (var i = 0; i < own.Length; i++)
{
    var value = i + 1 < own.Length ? own[i + 1] : null;
    switch (own[i])
    {
        case "--capture" when value is not null:
            capture = Path.GetFullPath(value);
            i++;
            break;
        case "--port" when int.TryParse(value, CultureInfo.InvariantCulture, out port) && port is > 0 and < 65536:
            i++;
            break;
        case "--data" when value is not null:
            data = value;
            i++;
            break;
        case "--no-build":
            build = false;
            break;
        default:
            Console.Error.WriteLine(Usage);
            return 1;
    }
}

if (EditorOpen() is { } editor)
{
    Console.Error.WriteLine(
        $"A Godot editor has this project open (process {editor}): it would load the Profile build in Debug's place. "
            + "Close it first."
    );
    return 1;
}
if (!PutBack(leftOver: true))
    return 1;
if (!File.Exists(Path.Combine(debug, "MessyArmy.dll")))
{
    Console.Error.WriteLine("No Debug build to set aside: run `dotnet build MessyArmy/MessyArmy.csproj` first.");
    return 1;
}

var gate = new Lock();
var running = new List<Process>(); // the steps running, which a signal stops
var stopped = false; // a signal came: no further step, only the putting back

// Ctrl+C reaches the steps running too, which stop; SIGTERM and SIGHUP reach this process alone, which stops them.
// None ends this process, which puts Debug back. Windows ends a process on its close and shutdown events whatever a
// handler says, so those two are Unix's alone.
Console.CancelKeyPress += (_, press) =>
{
    press.Cancel = true;
    Stop(kill: false);
};
using var term = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stopped);
using var hangUp = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGHUP, HungUp);

if (build)
{
    List<string> building = ["build", "MessyArmy/MessyArmy.csproj", "-c", "Profile"];
    if (data is not null)
        building.Add($"-p:LoumBakeData={data}");
    var built = Wait(Start("dotnet", [.. building]));
    if (built != 0)
        return built;
}
else if (data is not null)
{
    Console.Error.WriteLine("--data bakes the Profile build: it goes without --no-build.");
    return 1;
}
if (!File.Exists(Path.Combine(profile, "MessyArmy.dll")))
{
    Console.Error.WriteLine("No Profile build to run: leave out --no-build.");
    return 1;
}
var code = 0;

Process? capturing = null;
try
{
    Swap();
    if (capture is not null)
    {
        capturing = Start(
            "dotnet",
            ["run", "--file", "Loum/Tools/Tracy/Tracy.cs", "--", "--capture", capture, "--port", Text(port)],
            readyWhen: "Waiting for a Profile run"
        );
        if (capturing is null)
            return 1;
    }
    code = OperatingSystem.IsWindows()
        ? Wait(Start("pwsh", ["-NoProfile", "-File", "godot.ps1", .. godotArgs], port: port))
        : Wait(Start("./godot", godotArgs, port: port));
    if (capturing is not null)
    {
        // The capture ends as the game's Tracy disconnects; a game that never ran Tracy leaves it waiting.
        if (!capturing.WaitForExit(TimeSpan.FromMinutes(1)))
        {
            Console.Error.WriteLine("The capture saw no Profile run end within a minute of Godot's: stopped.");
            Kill(capturing);
            code = code == 0 ? 1 : code;
        }
        capturing.WaitForExit();
        if (capturing.ExitCode != 0)
            code = code == 0 ? capturing.ExitCode : code;
    }
}
finally
{
    if (capturing is { HasExited: false })
        Kill(capturing);
    capturing?.Dispose();
    if (!PutBack(leftOver: false))
        code = 1;
    // Messy.Game's trait components are one committed file for every build, its stamp each configuration's: written
    // from the other data by the Profile build, a Debug build would never write them back.
    if (data is not null && RunToEnd("dotnet", traitComponents) != 0)
    {
        Console.Error.WriteLine(
            $"Messy/Game/Generated/TraitComponents.g.cs may still be {data}'s: "
                + $"run `dotnet {string.Join(' ', traitComponents)}`."
        );
        code = 1;
    }
}
return code;

// SIGTERM: this process stays, to put Debug back, and stops the steps running.
void Stopped(PosixSignalContext signal)
{
    signal.Cancel = true;
    Stop(kill: true);
}

// SIGHUP: as SIGTERM, and the terminal is gone, so a write to it would fail: none any more.
void HungUp(PosixSignalContext signal)
{
    Console.SetOut(TextWriter.Null);
    Console.SetError(TextWriter.Null);
    Stopped(signal);
}

void Stop(bool kill)
{
    lock (gate)
    {
        stopped = true;
        if (kill)
        {
            foreach (var step in running)
                Kill(step);
        }
    }
}

// The Debug build aside and a copy of the Profile build in its place, the record of it written first, so that a run
// ending hard anywhere in between is put right by the next.
void Swap()
{
    File.WriteAllText(stamp, $"{debug} set aside as {kept}");
    Directory.Move(debug, kept);
    Copy(profile, debug);
    Console.WriteLine($"The Profile build is in Debug's place, the Debug build in {kept} until the run ends.");
}

// Debug back in place from where Swap set it aside: at the end, or at the start after a run that ended hard
// (`leftOver`). A Debug build made since then is kept, and the old one dropped. False, said, when it can't.
bool PutBack(bool leftOver)
{
    if (!File.Exists(stamp))
    {
        if (!Directory.Exists(kept))
            return true;
        Console.Error.WriteLine($"{kept} is there with no record of a run: move or delete it by hand.");
        return false;
    }
    try
    {
        // The editor's assembly, which only a Debug build copies: there again, Debug was built over the Profile copy.
        var rebuilt = File.Exists(Path.Combine(debug, "GodotSharpEditor.dll"));
        if (Directory.Exists(kept) && rebuilt)
        {
            Console.WriteLine("The Debug build was made again since the Profile one was put in its place: kept.");
            Directory.Delete(kept, recursive: true);
        }
        else if (Directory.Exists(kept)) // else the run ended before it set Debug aside: nothing to put back
        {
            if (Directory.Exists(debug))
                Directory.Delete(debug, recursive: true);
            Directory.Move(kept, debug);
            Console.WriteLine(
                leftOver
                    ? "A run before ended without putting the Debug build back: put back."
                    : "The Debug build is back."
            );
        }
        File.Delete(stamp);
        return true;
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine(
            $"Couldn't put the Debug build back ({error.Message}): run `dotnet build MessyArmy/MessyArmy.csproj` before the editor."
        );
        return false;
    }
}

static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

static void Copy(string from, string to)
{
    _ = Directory.CreateDirectory(to);
    foreach (var file in Directory.GetFiles(from))
        File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
    foreach (var folder in Directory.GetDirectories(from))
        Copy(folder, Path.Combine(to, Path.GetFileName(folder)));
}

// A step started from the repo's root, none once a signal came. `port`: Tracy's, for the game. `readyWhen`: a line
// its output says once it's ready, waited for, the output echoed; null when the step ended or a signal came first.
Process? Start(string file, string[] arguments, int? port = null, string? readyWhen = null)
{
    lock (gate)
    {
        if (stopped)
            return null;
    }
    Console.WriteLine($"> {file} {string.Join(' ', arguments)}");
    var info = new ProcessStartInfo(file) { WorkingDirectory = root, RedirectStandardOutput = readyWhen is not null };
    foreach (var argument in arguments)
        info.ArgumentList.Add(argument);
    if (port is { } tracy)
        info.Environment["TRACY_PORT"] = Text(tracy);
    var process = Process.Start(info)!; // !: null only when UseShellExecute reuses a process, which is off here
    lock (gate)
    {
        running.Add(process);
        if (stopped) // a signal between the check and the start
            Kill(process);
    }
    if (readyWhen is null)
        return process;
    // Its output echoed as long as it runs, the wait ended by the line or by its end.
    var ready = new TaskCompletionSource();
    process.OutputDataReceived += (_, line) =>
    {
        if (line.Data is null)
        {
            ready.TrySetResult(); // the step ended
            return;
        }
        Console.WriteLine(line.Data);
        if (line.Data.Contains(readyWhen, StringComparison.Ordinal))
            ready.TrySetResult();
    };
    process.BeginOutputReadLine();
    ready.Task.Wait();
    lock (gate)
    {
        if (!process.HasExited && !stopped)
            return process;
    }
    Console.Error.WriteLine($"{file} ended before it was ready.");
    return null;
}

// A step run to its end, signal or not, as the putting back is: its exit code.
int RunToEnd(string file, string[] arguments)
{
    Console.WriteLine($"> {file} {string.Join(' ', arguments)}");
    var info = new ProcessStartInfo(file) { WorkingDirectory = root };
    foreach (var argument in arguments)
        info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!; // !: null only when UseShellExecute reuses a process, which is off here
    process.WaitForExit();
    return process.ExitCode;
}

// The step's exit code once it ends; 1 for a step never started.
int Wait(Process? process)
{
    if (process is null)
        return 1;
    process.WaitForExit();
    lock (gate)
        running.Remove(process);
    if (process.ExitCode != 0)
        Console.Error.WriteLine($"{process.StartInfo.FileName} failed with exit code {process.ExitCode}.");
    var exit = process.ExitCode;
    process.Dispose();
    return exit;
}

// Ends `process` and what it started, already gone or not: a failure here must never end this process before it puts
// Debug back.
static void Kill(Process process)
{
    try
    {
        process.Kill(entireProcessTree: true);
    }
    catch (Exception error) when (error is InvalidOperationException or Win32Exception or AggregateException)
    {
        Console.Error.WriteLine($"Couldn't stop a step: {error.Message}");
    }
}

// A Godot editor with this project open, by its process id; Linux only, by the editor's command line (`-e` or
// `--editor`, and `--path` naming Godot's project, or that project its folder): null when none or when it can't be told.
string? EditorOpen()
{
    if (!OperatingSystem.IsLinux())
        return null;
    foreach (var proc in Directory.GetDirectories("/proc"))
    {
        var id = Path.GetFileName(proc);
        if (!int.TryParse(id, CultureInfo.InvariantCulture, out var pid) || pid == Environment.ProcessId)
            continue;
        string[] line;
        string folder;
        try
        {
            line = File.ReadAllText(Path.Combine(proc, "cmdline")).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (line.Length == 0 || !line[0].Contains("godot", StringComparison.OrdinalIgnoreCase))
                continue;
            if (new DirectoryInfo(Path.Combine(proc, "cwd")).ResolveLinkTarget(returnFinalTarget: true) is not { } cwd)
                continue;
            folder = cwd.FullName;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            continue; // gone meanwhile, or another user's
        }
        if (!line.AsSpan().Contains("-e") && !line.AsSpan().Contains("--editor"))
            continue;
        var path = Array.IndexOf(line, "--path");
        var project = path >= 0 && path + 1 < line.Length ? Path.GetFullPath(line[path + 1], folder) : folder;
        if (string.Equals(Path.TrimEndingDirectorySeparator(project), game, StringComparison.Ordinal))
            return id;
    }
    return null;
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
