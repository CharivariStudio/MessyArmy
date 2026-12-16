using Godot;

namespace MessyArmy;

/// <summary>
/// Following the sim (#429's step 2, decision 518's S4): one system's loop against a <c>_Process</c> per node, at each
/// size, with every entity walking and with a tenth walking. The host's step, which moves the positions and lists the
/// moved slots, runs before the phase's clock: what's timed is how the nodes get their positions. A row's "per node" is
/// its phase less the baseline's (the same nodes, nothing moving them), spread over the nodes.
/// </summary>
internal sealed class FollowCosts(GodotCosts bench, BenchReport report, BenchOptions options)
{
    private static readonly string[] Names =
    [
        "nothing (baseline)",
        "MoveSystem, change list",
        "MoveSystem, every node, setter",
        "MoveSystem, every node, C# compare",
        "MoveSystem, every node, getter compare",
        "_Process per node, empty",
        "_Process per node, ISim by slot",
        "_Process per node, ISim by Dictionary",
    ];

    /// <summary>Runs every way at every size, a table for each share walking.</summary>
    public async Task Run()
    {
        foreach (var walkingOneIn in (int[])[1, 10])
        {
            var table = new CostTable(
                walkingOneIn == 1
                    ? "Following the sim: every entity walking"
                    : "Following the sim: one entity in ten walking",
                "nodes",
                "how",
                "process phase, median (ms)",
                "frame, median (ms)",
                "per node over baseline (ns)",
                "managed bytes, all frames"
            );
            foreach (var size in options.Sizes)
            {
                double baseline = 0;
                foreach (var way in Enum.GetValues<FollowWay>())
                {
                    var recorder = await Measure(size, walkingOneIn, way);
                    if (way == FollowWay.Nothing)
                        baseline = recorder.PhaseMedian;
                    table.Row(
                        $"{size:N0}",
                        Names[(int)way],
                        CostTable.Ms(recorder.PhaseMedian),
                        CostTable.Ms(recorder.FrameMedian),
                        way == FollowWay.Nothing ? "" : CostTable.Ns(recorder.PhaseMedian - baseline, size),
                        $"{recorder.Bytes}"
                    );
                }
            }
            table.Print();
        }
    }

    private async Task<FrameRecorder> Measure(int size, int walkingOneIn, FollowWay way)
    {
        var positions = new Vector2[size];
        for (var slot = 0; slot < size; slot++)
            positions[slot] = WalkingFrame.Start(slot, size);
        IBenchSim? sim = way switch
        {
            FollowWay.SimBySlot => new SlotSim(positions),
            FollowWay.SimByLookup => new LookupSim(positions),
            _ => null,
        };

        var units = new Node2D { Name = "Units" };
        var nodes = new Node2D[size];
        for (var slot = 0; slot < size; slot++)
        {
            Node2D node = way switch
            {
                FollowWay.EmptyProcess => new EmptyProcessNode(),
                _ when sim is not null => new SelfFollowingNode(sim, new BenchId(slot + 1)),
                _ => new FollowedNode(),
            };
            node.Position = positions[slot];
            units.AddChild(node);
            nodes[slot] = node;
        }

        var frame = new WalkingFrame(positions, walkingOneIn);
        var recorder = new FrameRecorder(BenchOptions.Warmup, options.Frames, frame.Step);
        var run = new Node { Name = "Follow" };
        run.AddChild(new FrameProbe(recorder, opens: true));
        run.AddChild(new FollowSystem(way, nodes, positions, frame)); // before the units, processed before them
        run.AddChild(units);
        run.AddChild(new FrameProbe(recorder, opens: false));
        CostTable.Settle(); // the measure before is gone by now: its garbage collected out of this one
        bench.AddChild(run);
        await recorder.Done;

        // Slot 0 walks in every measure: a way that moves nodes must show its last position.
        if (way is not (FollowWay.Nothing or FollowWay.EmptyProcess) && nodes[0].Position != positions[0])
            report.Fail($"follow: {way} at {size} left slot 0 at {nodes[0].Position}, not {positions[0]}");
        await bench.Clear(run);
        return recorder;
    }
}
