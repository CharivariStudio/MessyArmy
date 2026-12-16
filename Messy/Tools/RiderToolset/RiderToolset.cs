#!/usr/bin/env dotnet
#:include RiderSettings.cs
// Points Rider at the repo's .NET (#442): its .NET CLI executable path (Settings → Build, Execution, Deployment →
// Toolset and Build), set for this clone in Rider's personal settings for the solution, Messy.sln.DotSettings.user at
// the root (Rider's own name for it, the solution being Messy.slnx; git ignores it, as every *.user). setup.sh and
// setup.ps1 run it; by hand, from anywhere in the repo:
//
//   dotnet run --file Messy/Tools/RiderToolset/RiderToolset.cs
//
// Only where setup installed the repo's .NET, .dotnet/ (.dotnet\dotnet.exe on Windows): where the system's SDK serves,
// Rider finds it itself, and the file is left alone. Rider sets DOTNET_ROOT from this path for the programs it runs on
// .NET (DotNetCoreRuntime.prepareEnvVars, unless the path is .NET's default install folder), its own Godot "Editor" and
// "Player" configurations among them, so Godot loads the game on the repo's .NET 11 with no system .NET 11. It doesn't
// put that .NET on PATH, where Godot's editor looks for the dotnet its Build runs.
//
// The entry is added, or its value replaced, and the rest of the file kept as it is, its byte order mark too; a file
// missing is created. Rider watches the file: an open Rider reloads it, and saves its own changes on top of what's on
// disk rather than over it. Never on CI. A failure only warns, as Rider then just keeps its own setting.

using Messy.Tools;

if (Environment.GetEnvironmentVariable("CI") is { Length: > 0 })
    return 0;

var root = FindRoot();
var cli = Path.Combine(root, ".dotnet", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
if (!File.Exists(cli))
    return 0;

var file = Path.Combine(root, "Messy.sln.DotSettings.user");

// Ending in .user, as git ignores it should it stay behind.
var written = $"{file}.{Environment.ProcessId}.user";
try
{
    var existing = File.Exists(file) ? File.ReadAllBytes(file) : null;
    var merged = RiderSettings.WithDotNetCli(existing, cli);
    if (merged is null)
    {
        Console.WriteLine(
            $"Rider's settings for this clone ({file}) aren't in the layout Rider writes, so they're left alone: set "
                + $"its .NET CLI executable path to {cli} yourself (Settings > Build, Execution, Deployment > Toolset and "
                + "Build)."
        );
        return 0;
    }
    if (existing is null || !merged.AsSpan().SequenceEqual(existing))
    {
        // Whole or not at all: an open Rider reloads the file as it changes, so it never sees it half written.
        File.WriteAllBytes(written, merged);
        File.Move(written, file, overwrite: true);
    }
    Console.WriteLine(
        $"Rider's .NET CLI for this clone is {cli} ({file}): an open Rider reloads it; if Toolset and Build doesn't "
            + "show it, reopen the solution."
    );
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException)
{
    Console.WriteLine($"Couldn't set Rider's .NET CLI in {file} ({e.Message}): set it to {cli} yourself.");
    try
    {
        File.Delete(written);
    }
    catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
    {
        // Left behind, ignored by git: harmless, the next run writing its own.
    }
}
return 0;

// The repo's root: the folder holding Godot.props, from the working folder up.
static string FindRoot()
{
    for (var folder = Environment.CurrentDirectory; folder is not null; folder = Path.GetDirectoryName(folder))
    {
        if (File.Exists(Path.Combine(folder, "Godot.props")))
            return folder;
    }
    throw new InvalidOperationException("Run this from the repo: no Godot.props here or above.");
}
