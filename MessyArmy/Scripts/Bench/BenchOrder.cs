using Godot;

namespace MessyArmy;

/// <summary>An order as the object decision 518 set aside: a <c>RefCounted</c> per order with two signals.</summary>
internal sealed partial class BenchOrder : RefCounted
{
    /// <summary>The order ran.</summary>
    [Signal]
    public delegate void RanEventHandler();

    /// <summary>The order was refused, with the reason.</summary>
    [Signal]
    public delegate void RefusedEventHandler(string reason);

    /// <summary>Answers the order: ran when <paramref name="refusal"/> is null, refused with it otherwise.</summary>
    public void Answer(string? refusal)
    {
        if (refusal is null)
            EmitSignal(SignalName.Ran, ReadOnlySpan<Variant>.Empty);
        else
            EmitSignal(SignalName.Refused, [refusal]);
    }
}

/// <summary>
/// An order as decision 518's <c>SimOrder</c>: a struct naming its number, whose events' handlers the table keeps by
/// number until its answer calls them and lets them go.
/// </summary>
internal readonly struct OrderHandle(OrderTable table, int number)
{
    /// <summary>The order's number.</summary>
    public int Number => number;

    /// <summary>Raised once, when the order ran.</summary>
    public event Action Ran
    {
        add => table.AddRan(number, value);
        remove => table.RemoveRan(number, value);
    }

    /// <summary>Raised once, when the order was refused, with the reason.</summary>
    public event Action<string> Refused
    {
        add => table.AddRefused(number, value);
        remove => table.RemoveRefused(number, value);
    }
}

/// <summary>The handlers of the last 1,024 orders, by number, as decision 518's host keeps them.</summary>
internal sealed class OrderTable
{
    private const int Kept = 1024;
    private readonly Action?[] _ran = new Action?[Kept];
    private readonly Action<string>?[] _refused = new Action<string>?[Kept];
    private int _next;

    /// <summary>Sends an order: its handle.</summary>
    public OrderHandle Send() => new(this, _next++);

    /// <summary>Answers order <paramref name="number"/>: its handlers called once, then dropped.</summary>
    public void Answer(int number, string? refusal)
    {
        var slot = number % Kept;
        var ran = _ran[slot];
        var refused = _refused[slot];
        _ran[slot] = null;
        _refused[slot] = null;
        if (refusal is null)
            ran?.Invoke();
        else
            refused?.Invoke(refusal);
    }

    /// <summary>Keeps <paramref name="handler"/> for order <paramref name="number"/>'s run.</summary>
    internal void AddRan(int number, Action handler) => _ran[number % Kept] += handler;

    /// <summary>Lets go of <paramref name="handler"/> for order <paramref name="number"/>'s run.</summary>
    internal void RemoveRan(int number, Action handler) => _ran[number % Kept] -= handler;

    /// <summary>Keeps <paramref name="handler"/> for order <paramref name="number"/>'s refusal.</summary>
    internal void AddRefused(int number, Action<string> handler) => _refused[number % Kept] += handler;

    /// <summary>Lets go of <paramref name="handler"/> for order <paramref name="number"/>'s refusal.</summary>
    internal void RemoveRefused(int number, Action<string> handler) => _refused[number % Kept] -= handler;
}
