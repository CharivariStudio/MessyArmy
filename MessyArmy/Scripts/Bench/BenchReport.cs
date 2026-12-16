using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Godot;

namespace MessyArmy;

/// <summary>
/// The bench's output: its header (the machine, the build, the date and the machine's load), its lines, checks and
/// findings, and at the end what goes against decision 518 and what failed. Markdown, so that a run's output pastes into an issue as it is.
/// </summary>
internal sealed class BenchReport
{
    private readonly List<string> _failures = [];
    private readonly List<string> _contradictions = [];

    /// <summary>Whether a check failed or a measure couldn't run.</summary>
    public bool Failed => _failures.Count > 0;

    /// <summary>
    /// The build, by its configuration's name, and whether its JIT optimises: a Debug build's code runs unoptimised,
    /// so its C# costs are an upper bound.
    /// </summary>
    public static string Build
    {
        get
        {
            var assembly = typeof(BenchReport).Assembly;
            var name = assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "unknown";
            var optimised = assembly.GetCustomAttribute<DebuggableAttribute>() is not { IsJITOptimizerDisabled: true };
            return $"{name} ({(optimised ? "JIT optimised" : "JIT not optimised")})";
        }
    }

    /// <summary>Prints what every table is read against: the machine, the build, how it ran, when, and its load.</summary>
    public static void Header(BenchOptions options)
    {
        var memory = OS.GetMemoryInfo();
        var physical = memory.TryGetValue("physical", out var bytes) ? bytes.AsInt64() : 0;
        var version = Engine.GetVersionInfo();
        Line("## Godot costs (#429)");
        Line("");
        Line(
            $"- Machine: {OS.GetProcessorName()}, {OS.GetProcessorCount()} threads, "
                + $"{physical / (1024.0 * 1024 * 1024):F0} GB RAM, {OS.GetName()}"
        );
        Line(
            $"- Build: {Build}; Godot "
                + $"{version["string"].AsString()}; .NET {System.Environment.Version}; "
                + $"{(DisplayServer.GetName() == "headless" ? "headless" : $"windowed ({DisplayServer.GetName()})")}"
        );
        Line($"- Date: {DateTime.Now:yyyy-MM-dd HH:mm}; load: {Load()}");
        if (EngineDebugger.IsActive())
        {
            // Under Godot's debugger, what Godot catches in a callback goes to the debugger, not to the bench's logger.
            Line(
                "- **Godot's debugger is attached: an error in a node's callback won't fail this run; read the debugger**"
            );
        }
        Line(
            $"- Frames: vsync {DisplayServer.WindowGetVsyncMode()}, max fps {Engine.MaxFps} (0: none); Godot's idle "
                + "sleep after a frame with no window to draw "
                + $"(low_processor_usage_mode_sleep_usec) {OS.LowProcessorUsageModeSleepUsec} µs"
        );
        Line(
            $"- Sizes: {string.Join(", ", options.Sizes)} nodes for following and the crowd (the signals' fan-out and "
                + $"input take 100, 1,000 and 10,000); {options.Frames} frames a timing, after {BenchOptions.Warmup} of "
                + "warm-up"
        );
    }

    /// <summary>Prints one line.</summary>
    public static void Line(string text) => GD.Print(text);

    /// <summary>Prints a check, failing the run when it didn't hold.</summary>
    public void Check(bool held, string what)
    {
        Line($"- {(held ? "yes" : "**NO**")}: {what}");
        if (!held)
            _failures.Add(what);
    }

    /// <summary>
    /// Prints what decision 518 assumed of Godot and this run measured: one that doesn't hold is said as contradicting
    /// the decision, and listed again at the end, without failing the run, which measured it fine: what the layer does
    /// about it is the decision's.
    /// </summary>
    public void Finding(bool held, string what)
    {
        Line($"- {(held ? "yes" : "**NO, against decision 518**")}: {what}");
        if (!held)
            _contradictions.Add(what);
    }

    /// <summary>Fails the run on each error Godot logged during <paramref name="section"/>.</summary>
    public void Errors(string section, List<string> errors)
    {
        foreach (var error in errors)
            Fail($"{section}: {error}");
    }

    /// <summary>Fails the run, saying why.</summary>
    public void Fail(string why)
    {
        GD.PrintErr($"bench: {why}");
        _failures.Add(why);
    }

    /// <summary>Prints the end: what contradicts the decision, then ok or what failed.</summary>
    public void End()
    {
        Line("");
        if (_contradictions.Count > 0)
        {
            Line("Against decision 518's assumptions:");
            foreach (var contradiction in _contradictions)
                Line($"- {contradiction}");
            Line("");
        }
        if (!Failed)
        {
            Line("bench: ok");
            return;
        }
        Line("bench: FAILED");
        foreach (var failure in _failures)
            Line($"- {failure}");
    }

    // The load average and the memory available, where Linux says them: a timing on a busy machine reads apart.
    private static string Load()
    {
        try
        {
            var load = File.ReadAllText("/proc/loadavg").Split(' ');
            var available = "";
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                if (!line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                    continue;
                var kilobytes = long.Parse(
                    line["MemAvailable:".Length..].Trim().Split(' ')[0],
                    CultureInfo.InvariantCulture
                );
                available = $", {kilobytes / (1024.0 * 1024):F1} GB available";
            }
            return $"{load[0]} {load[1]} {load[2]} (1, 5, 15 min){available}";
        }
        catch (IOException) // not Linux: no load said
        {
            return "unknown";
        }
        catch (UnauthorizedAccessException)
        {
            return "unknown";
        }
    }
}
