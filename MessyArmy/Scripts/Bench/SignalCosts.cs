using System.Diagnostics;
using Godot;

namespace MessyArmy;

/// <summary>
/// Signals (#429's step 3, decision 518's S4 and S6): what an emit costs and allocates by shape and by way of emitting;
/// the fan-out of one signal on the sim's object with every entity's node listening, against a signal raised on the
/// nodes whose state changed alone; and what becomes of a freed node's handler.
/// </summary>
internal sealed class SignalCosts(GodotCosts bench, BenchReport report)
{
    private const int Emits = 20_000; // a row's emits, timed together
    private const int Rounds = 5; // a timing's rounds, the median kept

    private static readonly string[] Ways =
    [
        "generated EmitSignal<Name>(...)",
        "EmitSignal(name, ReadOnlySpan<Variant>)",
        "EmitSignal(name, params Variant[])",
    ];

    // How the nodes listen in a fan-out measure.
    private enum Listening
    {
        Handlers, // each node's method by += on the sim's generated event: a C# delegate on the sim
        Connections, // each node's method by Connect(signal, Callable.From(...)): a Godot connection each
        OwnSignal, // each node's own MovingChanged, raised on the changed nodes alone
    }

    /// <summary>Runs the three measures.</summary>
    public async Task Run()
    {
        await Emitting();
        await FanOut();
        await Freed();
    }

    private async Task Emitting()
    {
        var source = new SignalSource();
        bench.AddChild(source);
        await bench.NextFrame();
        var table = new CostTable(
            "Signals: an emit, by shape and way",
            "signal",
            "emitted through",
            "C# handlers (+=)",
            "ns an emit (median of 5)",
            "managed bytes an emit"
        );
        foreach (var handlers in (int[])[0, 1])
        {
            if (handlers == 1)
                source.ConnectAll();
            foreach (var shape in Enum.GetValues<SignalShape>())
            {
                foreach (var way in Enum.GetValues<EmitWay>())
                {
                    var (ticks, bytes) = Time(source, shape, way);
                    table.Row(
                        shape.ToString(),
                        Ways[(int)way],
                        $"{handlers}",
                        CostTable.Ns(ticks, Emits),
                        CostTable.Bytes(bytes, Emits)
                    );
                }
            }
        }

        source.DisconnectAll();
        var answers = source.AskConnections(1) == 1;
        var asked = Timed(() => source.AskConnections(Emits));
        table.Row(
            "Long",
            $"HasConnections alone (answers {(answers ? "true" : "false")})",
            "0",
            CostTable.Ns(asked.Ticks, Emits),
            CostTable.Bytes(asked.Bytes, Emits)
        );
        var skipped = Timed(() => source.EmitIfConnected(Emits));
        table.Row(
            "Long",
            $"if (HasConnections) span emit ({(answers ? "emitted" : "skipped")})",
            "0",
            CostTable.Ns(skipped.Ticks, Emits),
            CostTable.Bytes(skipped.Bytes, Emits)
        );
        table.Print();
        // Each emit with a handler reached it: 5 shapes, 3 ways, a warm-up and the rounds each.
        var expected = 5L * 3 * ((Emits / 10) + (Rounds * Emits));
        report.Check(
            source.Received == expected,
            $"every emit with a handler reached it ({source.Received} of {expected})"
        );
        // Decision 518 (its S6) emits the sim's signals skipped when nothing listens.
        report.Finding(
            !answers,
            "HasConnections tells a C# [Signal] with no += handler from one with handlers, so an emit can be skipped "
                + $"when nothing listens (it answers {(answers ? "true" : "false")} with none)"
        );
        await bench.Clear(source);
    }

    // One shape's emits, warmed up, then timed over rounds: the median time and the last round's bytes.
    private static (double Ticks, long Bytes) Time(SignalSource source, SignalShape shape, EmitWay way)
    {
        source.Emit(shape, way, Emits / 10);
        CostTable.Settle();
        var ticks = new long[Rounds];
        long bytes = 0;
        for (var round = 0; round < Rounds; round++)
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            source.Emit(shape, way, Emits);
            ticks[round] = Stopwatch.GetTimestamp() - start;
            bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        return (CostTable.Median(ticks), bytes);
    }

    // A call, warmed up once, then timed over rounds: the median time and the last round's bytes.
    private static (double Ticks, long Bytes) Timed(Action call)
    {
        call();
        CostTable.Settle();
        var ticks = new long[Rounds];
        long bytes = 0;
        for (var round = 0; round < Rounds; round++)
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            call();
            ticks[round] = Stopwatch.GetTimestamp() - start;
            bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        return (CostTable.Median(ticks), bytes);
    }

    private async Task FanOut()
    {
        var table = new CostTable(
            "Signals: one signal on the sim with every node listening, against a signal on the changed nodes alone",
            "nodes",
            "emits in a frame",
            "how the nodes listen",
            "ms (median of 5)",
            "handler calls a round",
            "managed bytes a round"
        );
        foreach (var size in (int[])[100, 1_000, 10_000])
        {
            foreach (var emits in (int[])[1, 300])
            {
                foreach (var listening in Enum.GetValues<Listening>())
                {
                    var measured = await Round(size, emits, listening);
                    table.Row(
                        $"{size:N0}",
                        $"{emits}",
                        listening switch
                        {
                            Listening.Handlers =>
                                "ISim's signal, each node's method by += (one Godot emit calls one C# multicast "
                                    + "delegate), filtering by id",
                            Listening.Connections =>
                                "ISim's signal, each node's method by Connect(signal, Callable.From) (a Godot "
                                    + "connection each), filtering by id",
                            _ => "MovingChanged raised on each changed node, its own handler",
                        },
                        CostTable.Ms(measured.Ticks),
                        $"{measured.Calls:N0}",
                        $"{measured.Bytes}"
                    );
                }
            }
        }
        table.Print();
    }

    // One fan-out measure: the nodes made and listening, a round's emits timed in one frame, rounds over frames.
    private async Task<(double Ticks, long Calls, long Bytes)> Round(int size, int emits, Listening listening)
    {
        using var sim = new SimSignals();
        var units = new Node2D { Name = "Units" };
        var nodes = new SignalledNode[size];
        for (var i = 0; i < size; i++)
        {
            nodes[i] = new SignalledNode { Id = i + 1 };
            units.AddChild(nodes[i]);
            switch (listening)
            {
                case Listening.Handlers:
                    sim.EntityChanged += nodes[i].OnEntityChanged;
                    break;
                case Listening.Connections:
                    sim.Connect(SimSignals.SignalName.EntityChanged, Callable.From<long>(nodes[i].OnEntityChanged));
                    break;
                default:
                    nodes[i].Listen();
                    break;
            }
        }
        bench.AddChild(units);
        await bench.NextFrame();
        CostTable.Settle(); // the measure before is gone by now: its garbage collected out of this one

        var ticks = new long[Rounds];
        long bytes = 0;
        for (var round = -1; round < Rounds; round++) // round -1 warms up
        {
            await bench.NextFrame();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            for (var k = 0; k < emits; k++)
            {
                var slot = (int)((long)k * size / emits);
                if (listening == Listening.OwnSignal)
                    nodes[slot].RaiseMovingChanged(true);
                else
                    sim.Raise(slot + 1);
            }
            var took = Stopwatch.GetTimestamp() - start;
            if (round < 0)
                continue;
            ticks[round] = took;
            bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }

        long calls = 0;
        long hits = 0;
        foreach (var node in nodes)
        {
            calls += node.Calls;
            hits += node.Hits;
        }
        var rounds = Rounds + 1;
        var expectedCalls = listening == Listening.OwnSignal ? (long)emits * rounds : (long)emits * size * rounds;
        if (calls != expectedCalls || hits != (long)emits * rounds)
        {
            report.Fail(
                $"fan-out at {size} with {emits} emits ({listening}): {calls} calls and {hits} hits, not "
                    + $"{expectedCalls} and {emits * rounds}"
            );
        }
        await bench.Clear(units);
        return (CostTable.Median(ticks), calls / rounds, bytes);
    }

    private async Task Freed()
    {
        BenchReport.Line("");
        BenchReport.Line("### Signals: a handler whose node is freed");
        BenchReport.Line("");
        using (var none = new SimSignals())
        {
            BenchReport.Line(
                $"- a C# [Signal] with no handler at all has {none.Connections} Godot connection(s) of its own: its "
                    + "C# event's handlers aren't Godot connections"
            );
        }

        // Decision 518 (its S6) counts on Godot dropping a named handler connected by += with its node.
        var (before, after, calls) = await FreedAfter(static (sim, node) => sim.EntityChanged += node.OnEntityChanged);
        report.Finding(
            calls == 0,
            $"a node's named method connected by += on a generated [Signal] event is dropped when the node is freed "
                + $"({before} connection(s) before the free, {after} after, called {calls} time(s) after)"
        );
        var (_, _, callableCalls) = await FreedAfter(
            static (sim, node) =>
                sim.Connect(SimSignals.SignalName.EntityChanged, Callable.From<long>(node.OnEntityChanged))
        );
        BenchReport.Line(
            $"- Connect(signal, Callable.From(node.OnEntityChanged)), the node freed: called {callableCalls} time(s) "
                + "after"
        );
        var (_, _, methodCalls) = await FreedAfter(
            static (sim, node) =>
                sim.Connect(
                    SimSignals.SignalName.EntityChanged,
                    new Callable(node, SignalledNode.MethodName.OnEntityChanged)
                )
        );
        BenchReport.Line(
            $"- Connect(signal, new Callable(node, MethodName.OnEntityChanged)), the node freed: called {methodCalls} "
                + "time(s) after"
        );

        // A lambda capturing the node: its target is the closure, not the node. Godot catches and logs what a handler
        // throws, so the lambda catches its own to say it.
        var lambdaCalls = 0;
        var threw = false;
        await FreedAfter(
            (sim, node) =>
                sim.EntityChanged += id =>
                {
                    lambdaCalls++;
                    try
                    {
                        _ = node.Name; // a Godot call on the freed node
                    }
                    catch (ObjectDisposedException)
                    {
                        threw = true;
                    }
                }
        );
        BenchReport.Line(
            $"- a lambda capturing the node, by +=, the node freed: called {lambdaCalls} time(s) after, a Godot call "
                + $"on the node inside {(threw ? "threw ObjectDisposedException" : "didn't throw")}"
        );

        // A plain C# event: nothing of Godot's sees the node go.
        var plain = new PlainEvents();
        var listening = new SignalledNode { Id = 1 };
        bench.AddChild(listening);
        plain.EntityChanged += listening.OnEntityChanged;
        listening.Free();
        plain.Raise(1);
        BenchReport.Line(
            $"- a plain C# event, its handler's node freed: called {listening.Calls} time(s) after (C# keeps the "
                + "delegate)"
        );
        await bench.NextFrame();
    }

    // A node connected to a new emitter the way given, freed, then the signal emitted: the emitter's Godot connections
    // before and after the free, and how many times the node's handler ran after it.
    private async Task<(int Before, int After, long Calls)> FreedAfter(Action<SimSignals, SignalledNode> connect)
    {
        using var sim = new SimSignals();
        var node = new SignalledNode { Id = 1 };
        bench.AddChild(node);
        connect(sim, node);
        var before = sim.Connections;
        node.Free();
        var after = sim.Connections;
        sim.Raise(1);
        await bench.NextFrame();
        return (before, after, node.Calls);
    }

    /// <summary>A plain C# event, beside Godot's signals.</summary>
    private sealed class PlainEvents
    {
        /// <summary>An entity's state changed: its id.</summary>
        public event Action<long>? EntityChanged;

        /// <summary>Raises <see cref="EntityChanged"/> for <paramref name="id"/>.</summary>
        public void Raise(long id) => EntityChanged?.Invoke(id);
    }
}
