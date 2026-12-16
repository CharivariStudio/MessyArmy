using Godot;

namespace MessyArmy;

/// <summary>A state a signal carries as an enum: Godot passes it as a whole number.</summary>
internal enum BenchMoving
{
    /// <summary>Standing.</summary>
    Standing,

    /// <summary>Walking.</summary>
    Walking,
}

/// <summary>The shapes of signal timed: from no argument to three, and a string.</summary>
internal enum SignalShape
{
    /// <summary>No argument.</summary>
    NoArgs,

    /// <summary>A <c>long</c>, an id.</summary>
    Long,

    /// <summary>A <c>long</c> and an enum.</summary>
    LongEnum,

    /// <summary>A <c>long</c>, an enum and a cached <c>StringName</c>.</summary>
    LongEnumName,

    /// <summary>A <c>string</c>, as a refusal's reason.</summary>
    Text,
}

/// <summary>The ways of emitting timed.</summary>
internal enum EmitWay
{
    /// <summary>The generated <c>EmitSignal&lt;Name&gt;</c> helper, whatever it calls in this Godot.</summary>
    Helper,

    /// <summary><c>EmitSignal(name, ReadOnlySpan&lt;Variant&gt;)</c>, the arguments on the stack.</summary>
    Span,

    /// <summary><c>EmitSignal(name, params Variant[])</c>, an array an emit.</summary>
    Array,
}

/// <summary>
/// A node with a signal of each shape, emitting them in loops from inside (the generated helpers are private) one of
/// the three ways, and counting what its own handlers receive.
/// </summary>
internal sealed partial class SignalSource : Node
{
    private const long Id = 42;
    private const string Reason = "move_unit.unreachable";
    private static readonly StringName Key = "under_construction";

    /// <summary>A signal with no argument.</summary>
    [Signal]
    public delegate void NoArgsEventHandler();

    /// <summary>A signal with an id.</summary>
    [Signal]
    public delegate void LongEventHandler(long id);

    /// <summary>A signal with an id and an enum.</summary>
    [Signal]
    public delegate void LongEnumEventHandler(long id, BenchMoving moving);

    /// <summary>A signal with an id, an enum and a name.</summary>
    [Signal]
    public delegate void LongEnumNameEventHandler(long id, BenchMoving moving, StringName key);

    /// <summary>A signal with a string.</summary>
    [Signal]
    public delegate void TextEventHandler(string reason);

    /// <summary>How many emits its handlers received.</summary>
    public long Received { get; private set; }

    /// <summary>Connects its own handlers to every signal by <c>+=</c>.</summary>
    public void ConnectAll()
    {
        NoArgs += OnNoArgs;
        Long += OnLong;
        LongEnum += OnLongEnum;
        LongEnumName += OnLongEnumName;
        Text += OnText;
    }

    /// <summary>Disconnects them.</summary>
    public void DisconnectAll()
    {
        NoArgs -= OnNoArgs;
        Long -= OnLong;
        LongEnum -= OnLongEnum;
        LongEnumName -= OnLongEnumName;
        Text -= OnText;
    }

    /// <summary>Emits <paramref name="shape"/> <paramref name="count"/> times, <paramref name="way"/>.</summary>
    public void Emit(SignalShape shape, EmitWay way, int count)
    {
        switch (way)
        {
            case EmitWay.Helper:
                ByHelper(shape, count);
                break;
            case EmitWay.Span:
                BySpan(shape, count);
                break;
            default:
                ByArray(shape, count);
                break;
        }
    }

    /// <summary>
    /// Emits the <c>long</c> signal <paramref name="count"/> times through the span overload, each behind
    /// <c>HasConnections</c>, which would skip it with nothing connected.
    /// </summary>
    public void EmitIfConnected(int count)
    {
        for (var i = 0; i < count; i++)
        {
            if (HasConnections(SignalName.Long))
                EmitSignal(SignalName.Long, [Id]);
        }
    }

    /// <summary>Asks <c>HasConnections</c> <paramref name="count"/> times; how many said yes.</summary>
    public int AskConnections(int count)
    {
        var yes = 0;
        for (var i = 0; i < count; i++)
        {
            if (HasConnections(SignalName.Long))
                yes++;
        }
        return yes;
    }

    private void ByHelper(SignalShape shape, int count)
    {
        switch (shape)
        {
            case SignalShape.NoArgs:
                for (var i = 0; i < count; i++)
                    EmitSignalNoArgs();
                break;
            case SignalShape.Long:
                for (var i = 0; i < count; i++)
                    EmitSignalLong(Id);
                break;
            case SignalShape.LongEnum:
                for (var i = 0; i < count; i++)
                    EmitSignalLongEnum(Id, BenchMoving.Walking);
                break;
            case SignalShape.LongEnumName:
                for (var i = 0; i < count; i++)
                    EmitSignalLongEnumName(Id, BenchMoving.Walking, Key);
                break;
            case SignalShape.Text:
                for (var i = 0; i < count; i++)
                    EmitSignalText(Reason);
                break;
        }
    }

    private void BySpan(SignalShape shape, int count)
    {
        switch (shape)
        {
            case SignalShape.NoArgs:
                for (var i = 0; i < count; i++)
                    EmitSignal(SignalName.NoArgs, ReadOnlySpan<Variant>.Empty);
                break;
            case SignalShape.Long:
                for (var i = 0; i < count; i++)
                    EmitSignal(SignalName.Long, [Id]);
                break;
            case SignalShape.LongEnum:
                for (var i = 0; i < count; i++)
                    EmitSignal(SignalName.LongEnum, [Id, (long)BenchMoving.Walking]);
                break;
            case SignalShape.LongEnumName:
                for (var i = 0; i < count; i++)
                    EmitSignal(SignalName.LongEnumName, [Id, (long)BenchMoving.Walking, Key]);
                break;
            case SignalShape.Text:
                for (var i = 0; i < count; i++)
                    EmitSignal(SignalName.Text, [Reason]);
                break;
        }
    }

    // An array made for each emit, as a params call with arguments makes one.
    private void ByArray(SignalShape shape, int count)
    {
        switch (shape)
        {
            case SignalShape.NoArgs:
                for (var i = 0; i < count; i++)
                    EmitSignal(SignalName.NoArgs); // params with no argument: C#'s cached empty array
                break;
            case SignalShape.Long:
                for (var i = 0; i < count; i++)
                    EmitSignal(SignalName.Long, new Variant[] { Id });
                break;
            case SignalShape.LongEnum:
                for (var i = 0; i < count; i++)
                    EmitSignal(SignalName.LongEnum, new Variant[] { Id, (long)BenchMoving.Walking });
                break;
            case SignalShape.LongEnumName:
                for (var i = 0; i < count; i++)
                    EmitSignal(SignalName.LongEnumName, new Variant[] { Id, (long)BenchMoving.Walking, Key });
                break;
            case SignalShape.Text:
                for (var i = 0; i < count; i++)
                    EmitSignal(SignalName.Text, new Variant[] { Reason });
                break;
        }
    }

    private void OnNoArgs() => Received++;

    private void OnLong(long id) => Received++;

    private void OnLongEnum(long id, BenchMoving moving) => Received++;

    private void OnLongEnumName(long id, BenchMoving moving, StringName key) => Received++;

    private void OnText(string reason) => Received++;
}
