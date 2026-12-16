using System.Globalization;
using Godot;

namespace MessyArmy;

/// <summary>
/// What the Godot layer's shape (decision 518) costs in Godot itself, measured again whenever a machine or a Godot
/// asks for it (#429): one system's loop setting the nodes' positions against a <c>_Process</c> per node, signals and
/// their fan-out, an order as an object or a struct, a click dispatched to many nodes, the order
/// <c>PackedScene.Instantiate</c> constructs nodes in and a script on a generic base, a crowd as nodes and as a
/// <c>MultiMesh</c>, and spine-godot when its GDExtension is in the project. Local only, as the smoke runs are, and out
/// of Godot's export builds (<c>MessyArmy.csproj</c>, <c>export_presets.cfg</c>). Run on the Debug build, the one
/// <c>./godot</c> loads, its C# unoptimised:
/// <code>
/// ./godot --headless --path MessyArmy res://Scenes/Bench/GodotCosts.tscn -- [--sizes 1000,10000] [--frames 300]
///     [--only follow,signals,orders,input,construction,crowd,spine] [--spine res://folder/with/spineboy]
/// </code>
/// and optimised, as a shipped game's C# is, through the tool that puts an optimised build (Profile) in Debug's place
/// for one run: <c>dotnet run --file Messy/Tools/ProfileGame/ProfileGame.cs -- -- --headless --path MessyArmy
/// res://Scenes/Bench/GodotCosts.tscn -- ...</c> (a Release build put there by hand measures the same; the
/// header names the build). Without <c>--headless</c>, the window's frames are drawn. Prints the machine, the build and
/// the date, then a Markdown table a measure, and exits 0, or 1 naming each check that failed and each error Godot
/// logged: a mechanism the layer counts on that Godot doesn't hold to, or a measure that broke. What decision 518
/// assumed of Godot and doesn't hold is said apart, without failing the run. A timing never fails it: it's read.
/// </summary>
internal sealed partial class GodotCosts : Node
{
    /// <summary>Starts the run.</summary>
    public override void _Ready() => _ = Run();

    /// <summary>
    /// Resumes at the start of the next frame's process step: Godot emits <c>process_frame</c> before any node's
    /// <c>_Process</c>, and the await resumes inside that emit.
    /// </summary>
    internal SignalAwaiter NextFrame() => ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

    /// <summary>Waits <paramref name="frames"/> frames: what's freed is gone, what's added has run.</summary>
    internal async Task Frames(int frames)
    {
        for (var i = 0; i < frames; i++)
            await NextFrame();
    }

    /// <summary>
    /// Frees <paramref name="node"/> and everything under it. The garbage is collected by the next measure, once this
    /// one's locals are gone: they're the awaiting method's until it returns.
    /// </summary>
    internal async Task Clear(Node node)
    {
        node.QueueFree();
        await Frames(2);
    }

    // Never faulted: whatever its own code throws is caught and said, and what Godot catches in a node's callback is
    // said by the logger; the run ends either way.
    private async Task Run()
    {
        // A table reads the same whatever the machine's language: its numbers formatted as the invariant culture has them.
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        // With no window to draw, Godot sleeps this long after every frame (6.9 ms unless the project says): a headless
        // frame would then time the sleep. None, so it times the frame's work.
        OS.LowProcessorUsageModeSleepUsec = 0;
        var report = new BenchReport();
        var logger = new BenchLogger();
        OS.AddLogger(logger);
        try
        {
            var options = BenchOptions.Parse(OS.GetCmdlineUserArgs());
            BenchReport.Header(options);
            await Frames(2); // Godot's own start, out of the first measure
            if (options.Runs("follow"))
                await new FollowCosts(this, report, options).Run();
            report.Errors("follow", logger.Take());
            if (options.Runs("signals"))
                await new SignalCosts(this, report).Run();
            report.Errors("signals", logger.Take());
            if (options.Runs("orders"))
                await new OrderCosts(this, report).Run();
            report.Errors("orders", logger.Take());
            if (options.Runs("input"))
                await new InputCosts(this, report).Run();
            report.Errors("input", logger.Take());
            if (options.Runs("construction"))
                await new ConstructionChecks(this, report).Run();
            report.Errors("construction", logger.Take());
            if (options.Runs("crowd"))
                await new CrowdCosts(this, options).Run();
            report.Errors("crowd", logger.Take());
            if (options.Runs("spine"))
                await new SpineCheck(this, report, options).Run();
            report.Errors("spine", logger.Take());
        }
        catch (Exception error) // whatever failed, the run ends saying it: a bench that hangs measures nothing
        {
            report.Fail(error.ToString());
        }
        OS.RemoveLogger(logger);
        report.Errors("the end", logger.Take());
        report.End();
        GetTree().Quit(report.Failed ? 1 : 0);
    }
}
