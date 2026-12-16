// The Godot smoke run under JPSW (decision 433) on the data with its units as points (#213). Run from anywhere:
//
//   dotnet run --file Messy/Tools/SmokeJpsw/SmokeJpsw.cs [-- <more of the game's arguments, e.g. --seed 7 or --worker>]
//
// JPSW refuses a unit with a body (decision 474), and the game runs on the content baked into Messy.Content, so this
// writes `points`' copy of Messy/Data into artifacts/data-points, bakes the game from it, runs
// `./godot --headless --path MessyArmy res://Scenes/Main.tscn -- --smoke --search jpsw`, and bakes Messy/Data back,
// failing or not: a game left baked without bodies would weaken the next Mosaic smoke run without a word. Ctrl+C
// stops the step running, and on Linux and macOS SIGTERM and SIGHUP do too, the bake back still run (after a hangup,
// its output in artifacts/smoke-jpsw-bake-back.log, the terminal gone). A Ctrl+C during the bake back stops it, said
// so, and a hard kill (SIGKILL, a crash, Windows closing the console) leaves the game baked from the copy until the
// next `dotnet build`. Its exit code is the smoke run's, or the first failing step's. A JPSW that keeps bodies would
// retire it, with `points`. CI builds it (`fast`), so it can't rot unseen.

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

var root = FindRoot();
const string Points = "artifacts/data-points";
const string BakeBackLog = "artifacts/smoke-jpsw-bake-back.log";

// The game's scene, where the smoke run lives: the project's main scene is the Bootstrap, which stops at the main menu.
const string MainScene = "res://Scenes/Main.tscn";
var gate = new Lock();
Process? running = null; // the step running, which a signal stops
var stopped = false; // a signal came: no further step, only the bake back
var hungUp = false; // the terminal is gone: nothing written to it any more

// Ctrl+C reaches the step running too, which stops; SIGTERM and SIGHUP reach this process alone, which stops the step.
// None ends this process, which bakes Messy/Data back. Windows ends a process on its close and shutdown events whatever
// a handler says, so those two are Unix's alone.
Console.CancelKeyPress += (_, press) =>
{
    press.Cancel = true;
    Stop(killStep: false);
};
using var term = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stopped);
using var hangUp = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGHUP, HungUp);

var code = 1;
try
{
    code = Step("dotnet", ["run", "--project", "Messy/Cli", "--", "points", "Messy/Data", Points]);
    if (code == 0)
        code = Step("dotnet", ["build", "MessyArmy/MessyArmy.csproj", $"-p:LoumBakeData={Points}"]);
    if (code == 0)
    {
        code = OperatingSystem.IsWindows()
            ? Step(
                "pwsh",
                [
                    "-NoProfile",
                    "-File",
                    "godot.ps1",
                    "--headless",
                    "--path",
                    "MessyArmy",
                    MainScene,
                    "--",
                    "--smoke",
                    "--search",
                    "jpsw",
                    .. args,
                ]
            )
            : Step(
                "./godot",
                ["--headless", "--path", "MessyArmy", MainScene, "--", "--smoke", "--search", "jpsw", .. args]
            );
    }
}
finally
{
    // The game's own content back, whatever happened above, a signal's stop among it.
    if (Run("dotnet", ["build", "MessyArmy/MessyArmy.csproj"], stoppable: false) != 0)
    {
        Console.Error.WriteLine(
            "The game is still baked from the points copy: run `dotnet build MessyArmy/MessyArmy.csproj` before another smoke run."
        );
        Environment.ExitCode = 1;
    }
}
Console.WriteLine(
    code == 0 ? "JPSW smoke run on the points copy: passed." : "JPSW smoke run on the points copy: FAILED."
);
return code != 0 ? code : Environment.ExitCode;

// SIGTERM: this process stays, to bake back, and stops the step running.
void Stopped(PosixSignalContext signal)
{
    signal.Cancel = true;
    Stop(killStep: true);
}

// SIGHUP: as SIGTERM, and the terminal is gone, so a write to it would fail: none any more, this process's or a step's.
void HungUp(PosixSignalContext signal)
{
    Console.SetOut(TextWriter.Null);
    Console.SetError(TextWriter.Null);
    lock (gate)
        hungUp = true;
    Stopped(signal);
}

void Stop(bool killStep)
{
    lock (gate)
    {
        stopped = true;
        if (killStep && running is { } step)
            Kill(step);
    }
}

// Ends `process` and what it started, already gone or not: a failure here must never end this process before its bake
// back.
static void Kill(Process process)
{
    try
    {
        process.Kill(entireProcessTree: true);
    }
    catch (Exception error) when (error is InvalidOperationException or Win32Exception or AggregateException)
    {
        Console.Error.WriteLine($"Couldn't stop the step: {error.Message}");
    }
}

// A step of the run: none once a signal came.
int Step(string file, string[] arguments)
{
    lock (gate)
    {
        if (stopped)
            return 1;
    }
    return Run(file, arguments, stoppable: true);
}

int Run(string file, string[] arguments, bool stoppable)
{
    Console.WriteLine($"> {file} {string.Join(' ', arguments)}");
    var info = new ProcessStartInfo(file) { WorkingDirectory = root };
    foreach (var argument in arguments)
        info.ArgumentList.Add(argument);
    StreamWriter? log = null;
    lock (gate)
    {
        if (hungUp) // its output to a file, as the terminal is gone
        {
            log = new StreamWriter(Path.Combine(root, BakeBackLog), append: true) { AutoFlush = true };
            info.RedirectStandardOutput = info.RedirectStandardError = info.RedirectStandardInput = true;
        }
    }
    using (log)
    {
        using var process = Process.Start(info)!; // !: null only when UseShellExecute reuses a process, which is off here
        if (log is not null)
        {
            process.OutputDataReceived += (_, line) => Logged(log, line.Data);
            process.ErrorDataReceived += (_, line) => Logged(log, line.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.StandardInput.Close();
        }
        if (stoppable)
        {
            lock (gate)
            {
                running = process;
                if (stopped) // a signal between the step's check and its start
                    Kill(process);
            }
        }
        process.WaitForExit();
        lock (gate)
            running = null;
        if (process.ExitCode != 0)
            Console.Error.WriteLine($"{file} failed with exit code {process.ExitCode}.");
        return process.ExitCode;
    }
}

static void Logged(StreamWriter log, string? line)
{
    if (line is null)
        return;
    lock (log)
        log.WriteLine(line);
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
