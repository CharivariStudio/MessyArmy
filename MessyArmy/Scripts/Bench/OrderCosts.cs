using System.Diagnostics;
using Godot;

namespace MessyArmy;

/// <summary>
/// Orders (#429's step 4, decision 518's S5): what an order costs and allocates as a <c>RefCounted</c> with signals,
/// against a struct whose handlers a table keeps by number, by kind of handler; then <c>ToSignal</c>: what an await
/// allocates, where its continuation runs, and what a freed awaiting node or a freed source does to it.
/// </summary>
internal sealed class OrderCosts(GodotCosts bench, BenchReport report)
{
    private const int Orders = 10_000;
    private const string Reason = "move_unit.unreachable";

    private static long _staticAnswers; // what the static lambda counts: it can reach nothing else

    private bool _emitting; // set around the emits, read by the awaits' continuations
    private int _resumed;
    private int _resumedInsideEmit;
    private ulong _resumedFrame;
    private int _resumedThread;

    /// <summary>Runs the order measures, then the awaits'.</summary>
    public async Task Run()
    {
        var listener = new OrderListener();
        bench.AddChild(listener);
        await bench.NextFrame();

        var table = new CostTable(
            "Orders: one order and its answer",
            "order as",
            "ns an order",
            "managed bytes an order"
        );
        var orders = new OrderTable();
        Action<string> kept = listener.OnRefused; // made once, as a field would hold it

        Row(table, "a plain RefCounted (no script), made and freed", () => MadeAndFreed(Made.Plain));
        Row(table, "a scripted RefCounted with no signal, made and freed", () => MadeAndFreed(Made.Scripted));
        Row(table, "BenchOrder (RefCounted, 2 signals), made and freed", () => MadeAndFreed(Made.Order));
        Row(table, "BenchOrder, 2 named handlers by +=, refused, freed", () => RefCountedAnswered(listener));
        Row(
            table,
            "struct, a named method (a delegate made each +=)",
            () => Struct(orders, listener, Handler.Named, kept)
        );
        Row(
            table,
            "struct, a lambda capturing the order's state",
            () => Struct(orders, listener, Handler.Capturing, kept)
        );
        Row(table, "struct, a static lambda", () => Struct(orders, listener, Handler.Static, kept));
        Row(table, "struct, a delegate made once and kept", () => Struct(orders, listener, Handler.Kept, kept));
        table.Print();
        report.Check(
            // Each row runs twice, a warm-up and the timed run: four rows answer the node, one the static lambda.
            listener.Answers
                == 4L * 2 * Orders
                && _staticAnswers == 2L * Orders,
            $"every order's handler was called ({listener.Answers} by the node, {_staticAnswers} static)"
        );

        await Awaits();
        await bench.Clear(listener);
    }

    private enum Made
    {
        Plain,
        Scripted,
        Order,
    }

    private enum Handler
    {
        Named,
        Capturing,
        Static,
        Kept,
    }

    // Times one run of Orders orders, after a warm-up run, and spreads it over them.
    private static void Row(CostTable table, string name, Action run)
    {
        run();
        CostTable.Settle();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        run();
        var ticks = Stopwatch.GetTimestamp() - start;
        var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        table.Row(name, CostTable.Ns(ticks, Orders), CostTable.Bytes(bytes, Orders));
    }

    private static void MadeAndFreed(Made made)
    {
        for (var i = 0; i < Orders; i++)
        {
            using RefCounted order = made switch
            {
                Made.Plain => new RefCounted(),
                Made.Scripted => new BenchPlainRef(),
                _ => new BenchOrder(),
            };
        }
    }

    private static void RefCountedAnswered(OrderListener listener)
    {
        for (var i = 0; i < Orders; i++)
        {
            using var order = new BenchOrder();
            order.Ran += listener.OnRan;
            order.Refused += listener.OnRefused;
            order.Answer(Reason);
        }
    }

    private static void Struct(OrderTable orders, OrderListener listener, Handler handler, Action<string> kept)
    {
        for (var i = 0; i < Orders; i++)
        {
            var order = orders.Send();
            switch (handler)
            {
                case Handler.Named:
                    order.Refused += listener.OnRefused;
                    break;
                case Handler.Capturing:
                {
                    // A block of its own: the closure made on this path alone, not on entering the switch.
                    // Copied here, so that the lambda captures nothing of the method's scope.
                    var target = listener;
                    var unit = i; // what a handler written inline would want: the unit the order was for
                    order.Refused += reason =>
                    {
                        if (unit >= 0)
                            target.OnRefused(reason);
                    };
                    break;
                }
                case Handler.Static:
                    order.Refused += static _ => _staticAnswers++;
                    break;
                case Handler.Kept:
                    order.Refused += kept;
                    break;
            }
            orders.Answer(order.Number, Reason);
        }
    }

    private async Task Awaits()
    {
        BenchReport.Line("");
        BenchReport.Line("### Orders: awaiting a signal with ToSignal");
        BenchReport.Line("");

        const int Count = 1_000;
        var orders = new BenchOrder[Count];
        for (var i = 0; i < Count; i++)
            orders[i] = new BenchOrder();
        var tasks = new Task[Count];
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Count; i++)
            tasks[i] = AwaitRan(orders[i]);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        BenchReport.Line(
            $"- an `await ToSignal(order, Ran)` allocates {(double)bytes / Count:F0} managed bytes on starting "
                + "(its awaiter and the async method's state; the arguments' array, if any, comes with the signal)"
        );

        var emitFrame = Engine.GetProcessFrames();
        _emitting = true;
        foreach (var order in orders)
            order.Answer(null);
        _emitting = false;
        var duringEmit = _resumed;
        await bench.Frames(2);
        var where =
            duringEmit == Count ? "inside the emit, before EmitSignal returns"
            : duringEmit == 0 ? "after the emit, through Godot's synchronization context"
            : $"inside the emit for {duringEmit} of {Count}";
        BenchReport.Line(
            $"- its continuation runs {where}: {_resumedInsideEmit} of {_resumed} resumed while emitting, in frame "
                + $"{_resumedFrame} for an emit in frame {emitFrame}, "
                + $"{(_resumedThread == System.Environment.CurrentManagedThreadId ? "on the main thread" : "on another thread")}"
        );
        report.Check(_resumed == Count, $"every awaited order resumed ({_resumed} of {Count})");
        foreach (var order in orders)
            order.Dispose();

        // The awaiting node freed before the signal: ToSignal connects through the awaiting object.
        var awaiting = new AwaitingNode();
        bench.AddChild(awaiting);
        using var answered = new BenchOrder();
        var freedFirst = awaiting.Await(answered, BenchOrder.SignalName.Ran);
        awaiting.Free();
        answered.Answer(null);
        await bench.Frames(2);
        BenchReport.Line(
            $"- the awaiting node freed before the signal: {(awaiting.Resumed ? "resumed anyway" : "never resumed")}, "
                + $"its task {freedFirst.Status}"
        );

        // The source freed before the signal.
        var waiter = new AwaitingNode();
        var source = new SignalSource();
        bench.AddChild(waiter);
        bench.AddChild(source);
        var sourceFreed = waiter.Await(source, SignalSource.SignalName.NoArgs);
        source.Free();
        await bench.Frames(3);
        BenchReport.Line(
            $"- the source freed before the signal: {(waiter.Resumed ? "resumed" : "never resumed")}, its task "
                + $"{sourceFreed.Status}"
        );
        await bench.Clear(waiter);
    }

    private async Task AwaitRan(BenchOrder order)
    {
        await bench.ToSignal(order, BenchOrder.SignalName.Ran);
        _resumed++;
        if (_emitting)
            _resumedInsideEmit++;
        _resumedFrame = Engine.GetProcessFrames();
        _resumedThread = System.Environment.CurrentManagedThreadId;
    }
}
