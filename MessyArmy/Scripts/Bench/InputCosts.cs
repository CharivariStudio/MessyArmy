using System.Diagnostics;
using Godot;

namespace MessyArmy;

/// <summary>
/// Input (#429's step 5, decision 518's S9): a click pushed to the viewport and dispatched by Godot to every node that
/// overrides <c>_UnhandledInput</c>, timed; and the order the nodes and a <c>Commander</c> placed after them receive it
/// in, the commander handling it or not.
/// </summary>
internal sealed class InputCosts(GodotCosts bench, BenchReport report)
{
    private const int Clicks = 21; // a timing's clicks, the median kept

    private enum Commander
    {
        None,
        Passive,
        Handling,
    }

    /// <summary>Runs every size and case.</summary>
    public async Task Run()
    {
        var table = new CostTable(
            "Input: a click dispatched to N nodes' _UnhandledInput",
            "nodes",
            "commander after them",
            "ms a click (median of 21)",
            "ns a node reached",
            "managed bytes a click",
            "reached first",
            "nodes reached a click"
        );
        foreach (var size in (int[])[100, 1_000, 10_000])
        {
            foreach (var commander in Enum.GetValues<Commander>())
                await Measure(table, size, commander);
        }
        table.Print();
    }

    private async Task Measure(CostTable table, int size, Commander commander)
    {
        var log = new ClickLog();
        var run = new Node { Name = "Input" };
        var units = new Node2D { Name = "Units" };
        var takers = new ClickTaker[size];
        for (var i = 0; i < size; i++)
        {
            takers[i] = new ClickTaker(log);
            units.AddChild(takers[i]);
        }
        run.AddChild(units);
        var leader =
            commander == Commander.None ? null : new ClickCommander(log, handles: commander == Commander.Handling);
        if (leader is not null)
            run.AddChild(leader); // after the units: unhandled input reaches the last node in the tree first
        bench.AddChild(run);
        await bench.NextFrame();

        var click = new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Left,
            Pressed = true,
            Position = new Vector2(10, 10),
        };
        var viewport = bench.GetViewport();
        viewport.PushInput(click); // warm-up
        CostTable.Settle();
        var ticks = new long[Clicks];
        long bytes = 0;
        for (var i = 0; i < Clicks; i++)
        {
            log.Count = 0;
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            viewport.PushInput(click);
            ticks[i] = Stopwatch.GetTimestamp() - start;
            bytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        var reached = log.Count - (leader is null ? 0 : 1);
        var first =
            leader?.Place == 1 ? "the commander"
            : takers[^1].Place == 1 ? "the last unit in the tree"
            : takers[0].Place == 1 ? "the first unit in the tree"
            : "none";
        table.Row(
            $"{size:N0}",
            commander switch
            {
                Commander.None => "none",
                Commander.Passive => "lets it through",
                _ => "SetInputAsHandled",
            },
            CostTable.Ms(CostTable.Median(ticks)),
            reached == 0 ? "" : CostTable.Ns(CostTable.Median(ticks), reached),
            CostTable.Bytes(bytes, Clicks),
            first,
            $"{reached:N0}"
        );

        var expected = commander == Commander.Handling ? 0 : size;
        if (reached != expected || (leader is not null && leader.Place != 1))
        {
            report.Fail(
                $"input at {size} with commander {commander}: {reached} units reached, not {expected}, the "
                    + $"commander {(leader is null ? "absent" : $"reached at place {leader.Place}")}"
            );
        }
        click.Dispose();
        await bench.Clear(run);
    }
}
