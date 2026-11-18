using System.Diagnostics;
using Loum.Tests.Support;

namespace Loum.Tests.Interop;

/// <summary>
/// The C++ tests of what C# can't reach (CppRules T3, decision 128), such as the forms of operator
/// new our code never calls: <c>loum_native_tests</c>, run beside the library under test, so each
/// build the C# tests run against (Release, debug, sanitized, coverage) runs them too.
/// </summary>
public sealed class NativeTests
{
    private const string NativeTestsAsanOptions = "LOUM_NATIVE_TESTS_ASAN_OPTIONS";

    private static string Executable() =>
        Path.Combine(
            Repository.NativeFolder,
            OperatingSystem.IsWindows() ? "loum_native_tests.exe" : "loum_native_tests"
        );

    // Each its own process: a stop of Tracy comes once a process (profile_tests.cpp); decision 447's 10,000 short
    // pairs of a map, a run of their own, 10 to 20 s optimised here, given three minutes for a slower runner and
    // the sanitized build (mosaic_tests.cpp); decision 426's 200 pairs of a 512 by 512 map with #137's routes
    // on per-tile noise and walks, 3 s optimised and 37 unoptimised, given as long; and m5b's routes on wooded maps
    // and edits with objects (#132, leaves_tests.cpp), 4 s optimised and 54 unoptimised, given as long.
    [Theory]
    [InlineData("")]
    [InlineData("stop-first")]
    [InlineData("stop-while-starting")]
    [InlineData("mosaic-routes")]
    [InlineData("short-routes-labs")]
    [InlineData("short-routes-tile-by-tile")]
    [InlineData("mosaic-woods")]
    public async Task The_native_tests_pass(string scenario)
    {
        var path = Executable();
        Assert.True(File.Exists(path), $"{path} isn't there: `dotnet build` builds it with the library.");

        var info = new ProcessStartInfo(path, scenario) { RedirectStandardOutput = true, RedirectStandardError = true };
        // The sanitized run's options for this executable (Sanitize.cs), not the test host's,
        // which turn leak detection off for the .NET runtime.
        if (Environment.GetEnvironmentVariable(NativeTestsAsanOptions) is { Length: > 0 } options)
            info.Environment["ASAN_OPTIONS"] = options;
        using var process = Process.Start(info)!; // !: null only when UseShellExecute reuses a process, which is off here
        var minutes =
            scenario.StartsWith("short-routes", StringComparison.Ordinal)
            || scenario.StartsWith("mosaic-", StringComparison.Ordinal)
                ? 3
                : 1;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(minutes));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token); // both read at once: a full pipe would block the other
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            Assert.Fail($"loum_native_tests {scenario} ran over {minutes} minutes.");
        }

        // 127: the executable couldn't start. The sanitized one needs the ASan runtime, which only
        // Sanitize.cs preloads: run it through that tool, not by hand.
        Assert.True(
            process.ExitCode == 0,
            $"loum_native_tests exited with {process.ExitCode}:\n{await output}{await errors}"
        );
    }
}
