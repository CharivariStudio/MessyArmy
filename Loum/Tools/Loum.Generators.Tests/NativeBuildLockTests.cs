using System.Diagnostics;
using System.Runtime.InteropServices;
using Loum.Build;

namespace Loum.Generators.Tests;

/// <summary>
/// The native build's lock and the repair of a truncated Ninja deps log (#182,
/// Loum/Tools/NativeBuild, LoumBuildNative in Loum/Native/Native.targets).
/// </summary>
public sealed class NativeBuildLockTests : IDisposable
{
    private readonly string _folder = Path.Combine(
        Path.GetTempPath(),
        "loum-native-lock-" + Guid.NewGuid().ToString("N")
    );

    public NativeBuildLockTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task A_second_holder_waits_until_the_first_lets_go_and_is_told_once()
    {
        var path = Path.Combine(_folder, "build", ".loum-build.lock"); // its folder made on the way
        using var first = NativeBuildLock.Wait(path, () => Assert.Fail("nothing holds it yet"), () => false);
        Assert.NotNull(first);

        var told = 0;
        var second = Task.Run(() => NativeBuildLock.Wait(path, () => Interlocked.Increment(ref told), () => false));
        // Once it has said it waits, it holds nothing: the lock is still the first's.
        for (var tries = 0; Volatile.Read(ref told) == 0 && tries < 500; tries++)
        {
            await Task.Delay(20);
        }
        Assert.Equal(1, Volatile.Read(ref told));
        await Task.Delay(300);
        Assert.False(second.IsCompleted, "the second holder took a lock already held");

        first.Dispose();
        using var held = await second.WaitAsync(TimeSpan.FromSeconds(10)); // throws if it never took it
        Assert.NotNull(held);
        Assert.Equal(1, told);
    }

    [Fact]
    public async Task A_wait_cancelled_gives_up_without_the_lock()
    {
        var path = Path.Combine(_folder, ".loum-build.lock");
        using var first = NativeBuildLock.Wait(path, () => { }, () => false);
        var cancelled = false;

        var second = Task.Run(() => NativeBuildLock.Wait(path, () => cancelled = true, () => cancelled));

        Assert.Null(await second.WaitAsync(TimeSpan.FromSeconds(10))); // throws if it went on waiting
    }

    [Fact]
    public async Task Two_native_builds_at_once_take_turns_and_a_truncated_deps_log_is_deleted()
    {
        // LoumBuildNative itself, twice at once on one folder, with stand-ins: CMake's build step
        // writes when it starts and ends and takes a second; Ninja's dry run says what Ninja says
        // of a truncated deps log.
        var build = Path.Combine(_folder, "build");
        Directory.CreateDirectory(build);
        File.WriteAllText(Path.Combine(build, "build.ninja"), "");
        File.WriteAllText(Path.Combine(build, ".ninja_deps"), "cut short");
        var calls = Path.Combine(_folder, "calls.log");
        var cmake = StandIn(
            "cmake",
            windows: $"""
            if not "%1"=="--build" exit /b 0
            echo start>>"{calls}"
            ping -n 2 127.0.0.1 >nul
            echo end>>"{calls}"
            """,
            unix: $"""
            [ "$1" = "--build" ] || exit 0
            echo start >> "{calls}"
            sleep 1
            echo end >> "{calls}"
            """
        );
        var ninja = StandIn(
            "ninja",
            windows: "echo ninja: warning: premature end of file; recovering",
            unix: "echo 'ninja: warning: premature end of file; recovering'"
        );

        var runs = await Task.WhenAll(Run(cmake, ninja, build), Run(cmake, ninja, build));

        foreach (var (exit, output) in runs)
        {
            Assert.True(exit == 0, output);
            Assert.DoesNotContain("warning", output, StringComparison.OrdinalIgnoreCase); // read, not raised
        }
        var turns = File.ReadAllLines(calls).AsValueEnumerable().Select(line => line.Trim()).ToArray();
        Assert.Equal(["start", "end", "start", "end"], turns);
        // The first to build finds the log cut and deletes it; the second finds none.
        Assert.Single(runs, run => run.Output.Contains("deps log was truncated", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(build, ".ninja_deps")));
    }

    // A program standing in for a tool: a .cmd on Windows, a shell script elsewhere.
    private string StandIn(string name, string windows, string unix)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            var script = Path.Combine(_folder, name + ".cmd");
            File.WriteAllText(script, $"@echo off\r\n{windows.ReplaceLineEndings("\r\n")}\r\nexit /b 0\r\n");
            return script;
        }

        var shell = Path.Combine(_folder, name);
        File.WriteAllText(shell, $"#!/bin/sh\n{unix.ReplaceLineEndings("\n")}\n");
        File.SetUnixFileMode(shell, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return shell;
    }

    private static Task<(int Exit, string Output)> Run(string cmake, string ninja, string build) =>
        Task.Run(async () =>
        {
            string[] arguments =
            [
                "msbuild",
                Path.Combine(Root, "Loum", "Loum.csproj"),
                "-t:LoumBuildNative",
                $"-p:LoumCMake={cmake}",
                $"-p:LoumNinja={ninja}",
                $"-p:LoumNativeBuildDir={build}",
                "-p:LoumLinkTools=false", // the checkout's own links, which two runs at once would race on
                "-nodeReuse:false",
                "-nologo",
                "-v:m",
            ];
            var start = new ProcessStartInfo(
                Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
                arguments
            )
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Root,
            };
            // The test host's MSBuild settings aren't this build's.
            foreach (var name in start.Environment.Keys.AsValueEnumerable().Where(IsMsBuildVariable).ToArray())
            {
                start.Environment.Remove(name);
            }

            using var process = Process.Start(start)!; // !: null only when a shell reuses a process, not here
            var error = process.StandardError.ReadToEndAsync();
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            return (process.ExitCode, output + await error);
        });

    private static bool IsMsBuildVariable(string name) =>
        name.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase);

    private static string Root { get; } = FindRoot();

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Messy.slnx")))
                return dir.FullName;
        }

        throw new InvalidOperationException("No Messy.slnx above the test's folder.");
    }
}
