using System.Globalization;
using System.Reflection;
using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// One of the player's commands the sim refused: which order it answers, <see cref="Sequence"/>, the number
/// <see cref="SimSession.Send{T}"/> returned for it, and why, in the command's own terms. Say why by
/// <see cref="Name"/> ("Unreachable"), or read the reason as the command's refusal enum with
/// <see cref="Is{TRefusal}"/>, where one command needs a reaction of its own. The snapshot's
/// <see cref="Snapshot.Rejections"/> holds a frame's.
/// </summary>
/// <remarks>
/// Decision 515, as amended: the sim's <c>CommandRejected</c> event is <c>Loum.Core</c>'s, which a presenter can't
/// read, and its reason a bare code. The session knows which command a rejection answers, having sent it under that
/// sequence, and the command's enum is its <c>[Refusals]</c>.
/// </remarks>
/// <example>
/// Every rejection said in one loop, a move's own reaction in it, and the answer to one order its sender kept:
/// <code source="Docs/Presenter/Snippets/Commands.cs" region="Rejection" lang="csharp"/>
/// </example>
public readonly struct Rejection : IEquatable<Rejection>
{
    /// <summary>
    /// A rejection of the command sent as <paramref name="sequence"/>, for <paramref name="refusal"/>.
    /// </summary>
    internal Rejection(long sequence, CommandRefusal refusal)
    {
        Sequence = sequence;
        Refusal = refusal;
    }

    /// <summary>
    /// Which command was refused: the number <see cref="SimSession.Send{T}"/> returned when it was sent. Keep that
    /// number to tell your order's rejection among the others.
    /// </summary>
    public long Sequence { get; }

    /// <summary>
    /// Why it was refused, in the command's terms: the same refusal of the same command is equal however often it
    /// comes, so it keys a table of messages.
    /// </summary>
    public CommandRefusal Refusal { get; }

    /// <summary>
    /// The reason's name in the command's refusal enum, "Unreachable", for a log line, a console or a table of
    /// messages. Empty when the session doesn't know the command (see <see cref="Is{TRefusal}"/>), when the command
    /// declares no refusal enum, or when the reason isn't one of its members.
    /// </summary>
    public string Name => Refusal.Name;

    /// <summary>
    /// Reads the reason as <typeparamref name="TRefusal"/>, the refusal enum of the command it expects:
    /// <c>r.Is(out MoveRefusal why)</c>, the enum inferred from the variable. False, <paramref name="reason"/> its
    /// default, when the refused command's refusal enum isn't <typeparamref name="TRefusal"/>. Reading a reason its
    /// enum declares allocates nothing.
    /// </summary>
    /// <remarks>
    /// The session knows a command's kind when it sent it, among its last 1024 commands: one sent before a save was
    /// loaded, or sent to the sim another way, has no kind, and this is false for every enum. The sim's event carries
    /// no kind, and a handler rejects by the command's stamp alone, which a rejection after the command's tick would
    /// have kept, so Loum can't say the kind as it rejects without changing the saved event (decision 515).
    /// </remarks>
    /// <typeparam name="TRefusal">The command's refusal enum, Messy's <c>MoveRefusal</c> say.</typeparam>
    /// <param name="reason">The reason, when it's <typeparamref name="TRefusal"/>'s.</param>
    /// <returns>True when the refused command's refusal enum is <typeparamref name="TRefusal"/>.</returns>
    public bool Is<TRefusal>(out TRefusal reason)
        where TRefusal : struct, Enum => Refusal.Is(out reason);

    /// <summary>The command's number and the reason, "3: Unreachable", for a log line.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Sequence}: {Refusal}");

    /// <summary>True when <paramref name="other"/> refuses the same command for the same reason.</summary>
    public bool Equals(Rejection other) => Sequence == other.Sequence && Refusal == other.Refusal;

    /// <summary>True when <paramref name="obj"/> is a rejection of the same command for the same reason.</summary>
    public override bool Equals(object? obj) => obj is Rejection other && Equals(other);

    /// <summary>A hash of the command's number and the reason.</summary>
    public override int GetHashCode() => HashCode.Combine(Sequence, Refusal);

    /// <summary>True when both refuse the same command for the same reason.</summary>
    public static bool operator ==(Rejection left, Rejection right) => left.Equals(right);

    /// <summary>True when they refuse different commands, or for different reasons.</summary>
    public static bool operator !=(Rejection left, Rejection right) => !left.Equals(right);
}

/// <summary>
/// Why the sim refused a command, in the command's own terms: its kind and the reason's value in its refusal enum.
/// Equal for the same reason of the same kind of command, so it keys a table of messages; <see cref="Name"/> says it,
/// <see cref="Is{TRefusal}"/> reads it typed. A <see cref="Rejection"/> carries one.
/// </summary>
/// <remarks>
/// Decision 515, as amended. The command's kind is the session's: the kind of the command it sent under that sequence.
/// </remarks>
public readonly struct CommandRefusal : IEquatable<CommandRefusal>
{
    private readonly RefusalNames? _kind; // null: a command the session didn't send

    /// <summary>
    /// The reason <paramref name="value"/> of the command kind <paramref name="kind"/>, null when unknown.
    /// </summary>
    internal CommandRefusal(RefusalNames? kind, int value)
    {
        _kind = kind;
        Value = value;
    }

    /// <summary>
    /// The reason's value as the command's handler gave it: the member of its refusal enum as a number. Say it by
    /// <see cref="Name"/>, or read it typed with <see cref="Is{TRefusal}"/>; the number alone is for a reason with no
    /// name.
    /// </summary>
    public int Value { get; }

    /// <summary>
    /// The reason's name in the command's refusal enum, "Unreachable". Empty when the session doesn't know the
    /// command, when the command declares no refusal enum, or when the reason isn't one of its members.
    /// </summary>
    public string Name => _kind?.NameOf(Value) ?? "";

    /// <summary>
    /// Reads the reason as <typeparamref name="TRefusal"/>, the refusal enum of the command it expects. False,
    /// <paramref name="reason"/> its default, when the refused command's refusal enum isn't
    /// <typeparamref name="TRefusal"/>, or is unknown. Reading a reason its enum declares allocates nothing.
    /// </summary>
    /// <remarks>
    /// A code the enum doesn't declare, a handler's mistake, is read as a cast would and costs a boxing.
    /// </remarks>
    /// <typeparam name="TRefusal">The command's refusal enum, Messy's <c>MoveRefusal</c> say.</typeparam>
    /// <param name="reason">The reason, when it's <typeparamref name="TRefusal"/>'s.</param>
    /// <returns>True when the refused command's refusal enum is <typeparamref name="TRefusal"/>.</returns>
    public bool Is<TRefusal>(out TRefusal reason)
        where TRefusal : struct, Enum
    {
        if (_kind is not { } kind || kind.Reasons != typeof(TRefusal))
        {
            reason = default;
            return false;
        }
        // The member at the code's place among the enum's, in the order its names were read: no reinterpreted memory
        // (CSharpRules A3), whatever the enum's width.
        var place = kind.PlaceOf(Value);
        reason = place >= 0 ? Members<TRefusal>.All[place] : (TRefusal)Enum.ToObject(typeof(TRefusal), Value);
        return true;
    }

    /// <summary>The reason's name, or its value when it has none, for a log line.</summary>
    public override string ToString() =>
        Name is { Length: > 0 } name ? name : Value.ToString(CultureInfo.InvariantCulture);

    /// <summary>True when <paramref name="other"/> is the same reason of the same kind of command.</summary>
    public bool Equals(CommandRefusal other) => ReferenceEquals(_kind, other._kind) && Value == other.Value;

    /// <summary>True when <paramref name="obj"/> is the same reason of the same kind of command.</summary>
    public override bool Equals(object? obj) => obj is CommandRefusal other && Equals(other);

    /// <summary>A hash of the command's kind and the reason's value.</summary>
    public override int GetHashCode() => HashCode.Combine(_kind, Value);

    /// <summary>True when both are the same reason of the same kind of command.</summary>
    public static bool operator ==(CommandRefusal left, CommandRefusal right) => left.Equals(right);

    /// <summary>True when they're different reasons, or of different kinds of command.</summary>
    public static bool operator !=(CommandRefusal left, CommandRefusal right) => !left.Equals(right);

    // An enum's members in the order Enum.GetNames gives them, sorted by value, as RefusalNames reads them: read once.
    private static class Members<TRefusal>
        where TRefusal : struct, Enum
    {
        public static readonly TRefusal[] All = Enum.GetValues<TRefusal>();
    }
}

/// <summary>
/// A command kind's refusals (decision 515): its <c>[Refusals]</c> enum and each member's name by value, made once per
/// kind, the first time the session sends one. A kind is one object, so a refusal's kind compares by reference.
/// </summary>
internal sealed class RefusalNames
{
    private readonly (int Value, string Name)[] _names;

    private RefusalNames(Type? reasons, (int Value, string Name)[] names)
    {
        Reasons = reasons;
        _names = names;
    }

    /// <summary>The command's refusal enum; null when it declares none.</summary>
    public Type? Reasons { get; }

    /// <summary>
    /// The kind of command <typeparamref name="TCommand"/>: made the first time, the same object after.
    /// </summary>
    public static RefusalNames Of<TCommand>()
        where TCommand : unmanaged => Kind<TCommand>.Names;

    /// <summary>The name of the enum's member with <paramref name="value"/>, empty when none has it.</summary>
    public string NameOf(int value) => PlaceOf(value) is >= 0 and var place ? _names[place].Name : "";

    /// <summary>
    /// The place of the enum's member with <paramref name="value"/> among its members sorted by value, the order of
    /// <see cref="Enum.GetValues{TEnum}()"/>; -1 when none has it.
    /// </summary>
    public int PlaceOf(int value)
    {
        for (var place = 0; place < _names.Length; place++)
        {
            if (_names[place].Value == value)
                return place;
        }
        return -1;
    }

    // Read once per command kind, as the console's catalogue is written once per game: the one reflection here, at a
    // kind's first send, never per command.
    private static RefusalNames Make(Type command)
    {
        var reasons = command.GetCustomAttribute<RefusalsAttribute>(inherit: false)?.Reasons;
        if (reasons is not { IsEnum: true })
            return new RefusalNames(null, []);
        var names = Enum.GetNames(reasons);
        var values = Enum.GetValuesAsUnderlyingType(reasons);
        var byValue = new (int Value, string Name)[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            var value = values.GetValue(i)!; // !: an enum's underlying values are never null
            byValue[i] = ((int)Convert.ToInt64(value, CultureInfo.InvariantCulture), names[i]);
        }
        return new RefusalNames(reasons, byValue);
    }

    // One per command kind, made by the runtime once, safely across threads.
    private static class Kind<TCommand>
        where TCommand : unmanaged
    {
        public static readonly RefusalNames Names = Make(typeof(TCommand));
    }
}

/// <summary>
/// The kind of each command a session sent, by its sequence, for the last <see cref="Remembered"/> (decision 515):
/// which command a rejection answers. A slot per sequence modulo the count, so sending allocates nothing.
/// </summary>
internal sealed class SentKinds
{
    /// <summary>How many sends back a rejection still finds its command's kind.</summary>
    public const int Remembered = 1024;

    private readonly (long Sequence, RefusalNames? Kind)[] _sent = new (long, RefusalNames?)[Remembered];

    /// <summary>Notes that the command sent as <paramref name="sequence"/> is of <paramref name="kind"/>.</summary>
    public void Add(long sequence, RefusalNames kind) => _sent[(int)(sequence % Remembered)] = (sequence, kind);

    /// <summary>
    /// The kind of the command sent as <paramref name="sequence"/>; null when the session didn't send it, or more than
    /// <see cref="Remembered"/> sends ago.
    /// </summary>
    public RefusalNames? Of(long sequence)
    {
        var (sent, kind) = _sent[(int)(sequence % Remembered)];
        return sent == sequence ? kind : null;
    }
}

/// <summary>
/// The player's rejections since the last snapshot (decision 515), kept by a watcher until the snapshot is built, then
/// the snapshot's: so it changes nothing of the sim (decision 406). A sim none of whose systems rejects has none.
/// </summary>
internal sealed class SnapshotRejections : IWatcher
{
    /// <summary>How many are kept between two snapshots: past it, the oldest are dropped.</summary>
    public const int Kept = 1024;

    private readonly WatchReader<CommandRejected>? _reader;
    private readonly int _player;
    private readonly SentKinds _sent;
    private readonly Queue<CommandRejected> _since = new(); // grown once, then reused: no allocation a tick
    private Rejection[] _taken = new Rejection[8];
    private int _count;

    /// <summary>
    /// The rejections of <paramref name="player"/>'s commands in the sim <paramref name="setup"/> watches.
    /// </summary>
    public SnapshotRejections(WatchSetup setup, int player, SentKinds sent)
    {
        _reader = setup.Publishes<CommandRejected>() ? setup.Events<CommandRejected>() : null;
        _player = player;
        _sent = sent;
    }

    /// <summary>The rejections of the ticks the last snapshot covers, in the order the sim refused them.</summary>
    public ReadOnlySpan<Rejection> Taken => _taken.AsSpan(0, _count);

    /// <inheritdoc/>
    public void Watch(in Tick tick)
    {
        if (_reader is null)
            return;
        foreach (var rejected in _reader.Read())
        {
            if (rejected.Player != _player)
                continue;
            if (_since.Count == Kept)
                _since.Dequeue();
            _since.Enqueue(rejected);
        }
    }

    /// <summary>The rejections kept since the last snapshot, as the snapshot's, each with its command's kind.</summary>
    public void Take()
    {
        _count = _since.Count;
        if (_taken.Length < _count)
            Array.Resize(ref _taken, Math.Max(_count, _taken.Length * 2));
        for (var i = 0; i < _count; i++)
        {
            var (_, sequence, reason) = _since.Dequeue();
            _taken[i] = new Rejection(sequence, new CommandRefusal(_sent.Of(sequence), reason));
        }
    }

    /// <summary>None: a frame that ran no tick.</summary>
    public void Clear() => _count = 0;
}
