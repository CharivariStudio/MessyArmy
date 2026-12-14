using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// A command's envelope (decision 374): the tick it runs on, the player who sent it, and that player's sequence number
/// for it, from 1. Commands run first in their tick, in (tick, player, sequence) order (decision 414), so the same
/// commands run alike on every machine whatever order they were sent in.
/// </summary>
/// <param name="Tick">The tick it runs on: the one after the tick it was sent, or its relay handed it on (decision 517).</param>
/// <param name="Player">Who sent it.</param>
/// <param name="Sequence">The player's own count of the commands sent, from 1: what a <see cref="CommandRejected"/> names it by.</param>
public readonly record struct CommandStamp(long Tick, int Player, long Sequence);

/// <summary>A command as it runs: its envelope and what the game's command kind says.</summary>
/// <typeparam name="T">The game's command kind, <c>MoveUnit</c>.</typeparam>
/// <param name="Stamp">Its envelope.</param>
/// <param name="Value">What it asks.</param>
public readonly record struct Command<T>(CommandStamp Stamp, T Value)
    where T : unmanaged;

/// <summary>
/// A command refused when it ran (decision 374), for the player who sent it: the sim checks a command again when it runs,
/// and one that no longer holds does nothing but this. A presenter's watcher reads it, by the player and sequence the
/// command was sent with.
/// </summary>
/// <param name="Player">Who sent it.</param>
/// <param name="Sequence">Its sequence number, as <see cref="Sim.Send{T}"/> gave it.</param>
/// <param name="Reason">Why, in the terms of the game's command kind: its handler's own codes, as the game documents them.</param>
[SavedEvent]
public readonly record struct CommandRejected(int Player, long Sequence, int Reason);

/// <summary>
/// Runs a game's commands of kind <typeparamref name="T"/> (decision 374): the system that handles them says so in its
/// constructor, <c>setup.Handle&lt;MoveUnit&gt;(this)</c>. Each tick, before any system runs, the sim hands it that tick's
/// commands, one call each, in (tick, player, sequence) order among every kind's.
/// </summary>
/// <typeparam name="T">The game's command kind.</typeparam>
public interface ICommandHandler<T>
    where T : unmanaged
{
    /// <summary>Runs <paramref name="command"/>, checking it again: what no longer holds is rejected. No allocation (CSharpRules X5).</summary>
    void Handle(in Tick tick, in Command<T> command);
}

/// <summary>What a command handler publishes a <see cref="CommandRejected"/> with: made at setup, used in its tick.</summary>
public sealed class CommandRejections
{
    private readonly Events<CommandRejected> _stream;

    internal CommandRejections(Events<CommandRejected> stream) => _stream = stream;

    /// <summary>Rejects the command sent as <paramref name="stamp"/>, for <paramref name="reason"/>, the handler's own code.</summary>
    [ChangesSim]
    public void Reject(in CommandStamp stamp, int reason) =>
        _stream.Publish(new CommandRejected(stamp.Player, stamp.Sequence, reason));
}

/// <summary>One command kind's handler and the values of its commands waiting.</summary>
internal interface ICommandKind
{
    /// <summary>Its kind in the command log (decision 414).</summary>
    LogKind Log { get; }

    /// <summary>Logs, then runs, the waiting command at <paramref name="index"/>, sent as <paramref name="stamp"/>.</summary>
    void Run(int index, in Tick tick, in CommandStamp stamp);

    /// <summary>Writes the waiting command at <paramref name="index"/> as the log's row into <paramref name="row"/>: a capture's pending command.</summary>
    void Write(int index, Span<byte> row);

    /// <summary>Keeps the command <paramref name="row"/> holds, a row of its kind's layout, until its tick: its place, for the queue's entry.</summary>
    int Add(ReadOnlySpan<byte> row);

    /// <summary>Forgets the commands waiting: they ran.</summary>
    void Clear();
}

/// <summary>A command kind's handler, and its waiting commands' values, grown once, as a stream's (decision 374).</summary>
internal sealed class CommandKind<T>(ICommandHandler<T> handler, CommandLog log, LogKind logged) : ICommandKind
    where T : unmanaged
{
    private T[] _values = new T[16];
    private int _count;

    /// <inheritdoc/>
    public LogKind Log => logged;

    /// <summary>Keeps <paramref name="value"/> until its tick: its place, for the queue's entry.</summary>
    public int Add(in T value)
    {
        if (_count == _values.Length)
            Array.Resize(ref _values, _values.Length * 2);
        _values[_count] = value;
        return _count++;
    }

    /// <inheritdoc/>
    public int Add(ReadOnlySpan<byte> row)
    {
        T value = default;
        row.CopyTo(MemoryMarshal.AsBytes(new Span<T>(ref value))); // the row is the value's own bytes, padding zeroed
        return Add(value);
    }

    /// <inheritdoc/>
    public void Run(int index, in Tick tick, in CommandStamp stamp)
    {
        log.Add(logged, stamp, _values[index]); // decision 414: as it runs, a rejection being part of the game
        handler.Handle(tick, new Command<T>(stamp, _values[index]));
    }

    /// <inheritdoc/>
    public void Write(int index, Span<byte> row) => logged.Write(_values[index], row);

    /// <inheritdoc/>
    public void Clear() => _count = 0;
}

/// <summary>
/// The sim's command queue (decisions 374 and 414): what <see cref="Sim.Send{T}"/> stamps for the next tick, run first in
/// it in (tick, player, sequence) order, each by its kind's handler. It's the one thing that allocates when used: it grows
/// once, as a stream does, and a tick with no command touches nothing. Each player's next sequence number is sim state,
/// which a save holds (<see cref="SaveSequenceEntry"/>, #108), so a loaded sim stamps on from where the save left off and
/// a <see cref="CommandRejected"/> after it names what the run that never saved would. Each command that runs joins the
/// command log as it runs (decision 414, #304), and a save holds the commands still waiting, which a load puts back.
/// </summary>
internal sealed partial class CommandQueue
{
    private readonly Dictionary<Type, ICommandKind> _kinds = []; // looked up only (D2)
    private readonly Dictionary<string, ICommandKind> _named = new(StringComparer.Ordinal); // by its name in the log, looked up only (D2)
    private readonly List<(Type Type, ICommandKind Kind)> _all = []; // the same, in the order their handlers came
    private (int Player, long Next)[] _next = new (int, long)[4]; // each player's next sequence number, by player
    private int _players;
    private (int Player, long Sequence, ICommandKind Kind, int Index)[] _waiting = new (int, long, ICommandKind, int)[
        16
    ];
    private int _count;

    /// <summary>Every command that ran, as it ran (decision 414).</summary>
    public CommandLog Log { get; } = new();

    /// <summary>True when kind <typeparamref name="T"/> has a handler.</summary>
    public bool Handles<T>()
        where T : unmanaged => _kinds.ContainsKey(typeof(T));

    /// <summary>
    /// Makes <paramref name="handler"/> the one that runs kind <typeparamref name="T"/>, which the log writes by
    /// <paramref name="layout"/>, the field list generated code noted for it: null when none did, so no save can hold
    /// one of its commands (<see cref="Sim.Capture()"/> refuses).
    /// </summary>
    /// <exception cref="InvalidOperationException">The kind has a handler already.</exception>
    public void Add<T>(ICommandHandler<T> handler, SavedLayout? layout)
        where T : unmanaged
    {
        if (_kinds.ContainsKey(typeof(T)))
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} has a handler already: each command kind is run by one system."
            );
        }
        var logged = Log.KindNamed(layout?.Name ?? SavedLayout.NameOf(typeof(T)), layout, Unsafe.SizeOf<T>());
        var kind = new CommandKind<T>(handler, Log, logged);
        _kinds.Add(typeof(T), kind);
        _named.Add(logged.Name, kind);
        _all.Add((typeof(T), kind));
    }

    /// <summary>How many kinds have a handler: what <see cref="Forget"/> goes back to.</summary>
    public int Count => _all.Count;

    /// <summary>Forgets the handlers added since there were <paramref name="count"/>: a system's whose factory failed.</summary>
    public void Forget(int count)
    {
        for (var i = count; i < _all.Count; i++)
        {
            _kinds.Remove(_all[i].Type);
            _named.Remove(_all[i].Kind.Log.Name);
        }
        _all.RemoveRange(count, _all.Count - count);
    }

    /// <summary>Each handled kind's field list, by name (D5), what the command log writes it by; a kind generated code noted none for left out.</summary>
    public SavedLayout[] Layouts() =>
        [
            .. _all.AsValueEnumerable()
                .Select(static k => k.Kind.Log.Layout)
                .OfType<SavedLayout>()
                .OrderBy(static l => l.Name, StringComparer.Ordinal),
        ];

    /// <summary>The handled kind the log names <paramref name="name"/>; null when no system handles it.</summary>
    public ICommandKind? Named(string name) => _named.GetValueOrDefault(name);

    /// <summary>
    /// Stamps a command of <paramref name="kind"/>, the one <paramref name="row"/> holds in its log's layout, for tick
    /// <paramref name="tick"/>, by <paramref name="player"/>, with <paramref name="given"/>, the number it ran with: a
    /// replay's send (#304), a relay's gaps kept (#384).
    /// </summary>
    /// <exception cref="InvalidOperationException">The sequence given is below the player's next.</exception>
    public CommandStamp Send(long tick, int player, ICommandKind kind, ReadOnlySpan<byte> row, long given)
    {
        var sequence = Take(player, given);
        Wait(player, sequence, kind, kind.Add(row));
        return new CommandStamp(tick, player, sequence);
    }

    /// <summary>The commands waiting, in (player, sequence) order: what a capture saves of them, by its kinds.</summary>
    public (int Player, long Sequence, ICommandKind Kind, int Index)[] Waiting()
    {
        var waiting = _waiting.AsSpan(0, _count).ToArray();
        // D5: a player's sequence numbers are its own and never repeat, so (player, sequence) breaks every tie.
        Array.Sort(
            waiting,
            static (a, b) => a.Player != b.Player ? a.Player.CompareTo(b.Player) : a.Sequence.CompareTo(b.Sequence)
        );
        return waiting;
    }

    private void Wait(int player, long sequence, ICommandKind kind, int index)
    {
        if (_count == _waiting.Length)
            Array.Resize(ref _waiting, _waiting.Length * 2);
        _waiting[_count++] = (player, sequence, kind, index);
    }

    /// <summary>Stamps <paramref name="command"/> for tick <paramref name="tick"/>, by <paramref name="player"/>, with its next sequence number.</summary>
    /// <remarks>
    /// <paramref name="given"/>, when above 0, is the sequence number a relay gave the command when it was sent, ticks
    /// before (decision 517): at least the player's next, which it moves past, so a player's numbers still never repeat.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// No system handles the kind; or the sequence given is below the player's next: another sent it.
    /// </exception>
    public CommandStamp Send<T>(long tick, int player, in T command, long given = 0)
        where T : unmanaged
    {
        if (!_kinds.TryGetValue(typeof(T), out var kind))
        {
            throw new InvalidOperationException(
                $"No system handles {typeof(T).Name}: a game's system says it does in its constructor, setup.Handle<{typeof(T).Name}>(this)."
            );
        }
        var sequence = Take(player, given);
        Wait(player, sequence, kind, ((CommandKind<T>)kind).Add(command));
        return new CommandStamp(tick, player, sequence);
    }

    // The player's next sequence number, taken: from 1, a player new to the queue put in its place among the others; or
    // `given`, when above 0, the numbers below it skipped.
    private long Take(int player, long given)
    {
        var at = PlaceOf(player);
        var known = at < _players && _next[at].Player == player;
        var next = known ? _next[at].Next : 1;
        if (given > 0 && given < next)
        {
            throw new InvalidOperationException(
                $"Player {player}'s command {given} was sent before: send a player's commands through one relay, whose numbers the sim's follow."
            );
        }
        var sequence = given > 0 ? given : next;
        if (known)
        {
            _next[at].Next = sequence + 1;
            return sequence;
        }
        if (_players == _next.Length)
            Array.Resize(ref _next, _next.Length * 2);
        Array.Copy(_next, at, _next, at + 1, _players - at);
        _next[at] = (player, sequence + 1);
        _players++;
        return sequence;
    }

    /// <summary>The sequence number <paramref name="player"/>'s next command gets: 1 for a player who sent none.</summary>
    public long Next(int player)
    {
        var at = PlaceOf(player);
        return at < _players && _next[at].Player == player ? _next[at].Next : 1;
    }

    // Where `player` is among the players, or would be: the first place whose player isn't below it.
    private int PlaceOf(int player)
    {
        int low = 0,
            high = _players;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (_next[middle].Player < player)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    /// <summary>Each player who sent a command and the sequence number its next one gets, by player: what a save holds (#108).</summary>
    public SaveSequenceEntry[] Sequences()
    {
        var sequences = new SaveSequenceEntry[_players];
        for (var i = 0; i < _players; i++)
            sequences[i] = new SaveSequenceEntry(_next[i].Player, _next[i].Next);
        return sequences;
    }

    /// <summary>
    /// Gives back what a save holds of <see cref="Sequences"/>, replacing the queue's: on a load, before any command is
    /// sent. The file's reader checked the list: players from 0, each once, in order, each next number from 1.
    /// </summary>
    public void Restore(IReadOnlyList<SaveSequenceEntry> sequences)
    {
        if (_next.Length < sequences.Count)
            _next = new (int, long)[sequences.Count];
        for (var i = 0; i < sequences.Count; i++)
            _next[i] = (sequences[i].Player, sequences[i].Next);
        _players = sequences.Count;
    }

    /// <summary>
    /// Runs every command waiting, all stamped for <paramref name="tick"/>, in (player, sequence) order, then forgets them.
    /// A handler that throws faults the sim, as a system does.
    /// </summary>
    public void Run(in Tick tick)
    {
        if (_count == 0)
            return;
        var waiting = _waiting.AsSpan(0, _count);
        // D5: a player's sequence numbers are its own and never repeat, so (player, sequence) breaks every tie.
        waiting.Sort(
            static (a, b) => a.Player != b.Player ? a.Player.CompareTo(b.Player) : a.Sequence.CompareTo(b.Sequence)
        );
        try
        {
            foreach (var (player, sequence, kind, index) in waiting)
                kind.Run(index, tick, new CommandStamp(tick.Number, player, sequence));
        }
        finally
        {
            waiting.Clear(); // no handler kept past its tick
            _count = 0;
            foreach (var (_, kind) in _all)
                kind.Clear();
        }
    }
}
