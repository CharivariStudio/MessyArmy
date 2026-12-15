using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// One of the player's orders the session sent that the sim hasn't run yet: what a view draws ahead of the sim's
/// answer, a flag where a unit was sent, a building's outline where it was placed. Read them with
/// <see cref="SimSession.Pending{T}"/>. A pending order is a promise, not the game: the sim checks it again on its tick
/// and may refuse it, and what it does then is the snapshot's to show.
/// </summary>
/// <remarks>
/// #407, decision 517 as amended: lockstep without rollback, so a command takes effect only after the input delay, and
/// the screen shows what was sent meanwhile.
/// </remarks>
/// <typeparam name="T">The command's kind, Messy's <c>MoveUnit</c> say.</typeparam>
/// <param name="Sequence">
/// Its number, as <see cref="SimSession.Send{T}(in T)"/> returned it: what its rejection, or its place in
/// <see cref="Snapshot.Ran"/>, names it by.
/// </param>
/// <param name="RunsOn">
/// The tick it runs on: the one after the sim's tick when it was taken, or <see cref="SimSession.InputDelay"/> ticks
/// after that. With the sim on a thread of its own it's 0 until a snapshot says it, the first the sim publishes after
/// taking the order: with no input delay that's the snapshot of the tick the order runs on, so it stays 0 for as long
/// as the order is pending; with a delay, it's known a tick or so after the send. Handle 0: a countdown shows none.
/// </param>
/// <param name="Command">The command as it was sent: a move's unit and point, a building's key and tile.</param>
public readonly record struct PendingCommand<T>(long Sequence, long RunsOn, T Command)
    where T : unmanaged;

/// <summary>
/// A session's pending commands, by kind, and the numbers of those that ran in the ticks the frame's snapshot covers
/// (#407): on the presenter's thread alone. A command is added as it's sent, with the game it was sent to; each frame's
/// snapshot settles them: those numbered up to the last command the sim had taken leave for <see cref="Ran"/>, those of
/// a game a restart replaced are dropped, and the others learn their tick when the sim's thread says it.
/// </summary>
internal sealed class PendingCommands
{
    private readonly Dictionary<Type, Kind> _byKind = []; // looked up only (D2)
    private readonly List<Kind> _kinds = []; // the same, in the order first sent
    private long[] _ran = new long[16];
    private long[] _ranOn = new long[16]; // the tick each of _ran ran on: a callback's outcome says it
    private int _ranCount;

    /// <summary>
    /// The numbers of the commands that ran in the ticks the frame's snapshot covers, in the order they ran.
    /// </summary>
    public ReadOnlySpan<long> Ran => _ran.AsSpan(0, _ranCount);

    /// <summary>
    /// Adds <paramref name="command"/>, numbered <paramref name="sequence"/>, sent to the game numbered
    /// <paramref name="game"/>, to run on <paramref name="runsOn"/>, 0 while unknown.
    /// </summary>
    public void Add<T>(long sequence, long runsOn, in T command, long game)
        where T : unmanaged
    {
        if (!_byKind.TryGetValue(typeof(T), out var kind))
        {
            kind = new Kind<T>();
            _byKind.Add(typeof(T), kind);
            _kinds.Add(kind);
        }
        ((Kind<T>)kind).Add(new PendingCommand<T>(sequence, runsOn, command), game);
    }

    /// <summary>
    /// The pending commands of kind <typeparamref name="T"/>, in the order sent; none for a kind never sent.
    /// </summary>
    public ReadOnlySpan<PendingCommand<T>> Of<T>()
        where T : unmanaged => _byKind.TryGetValue(typeof(T), out var kind) ? ((Kind<T>)kind).Items : [];

    /// <summary>
    /// A new snapshot taken, of the game numbered <paramref name="game"/>: every command that game's sim had taken,
    /// those numbered up to <paramref name="taken"/>, ran and leaves for <see cref="Ran"/>; those of another game, one
    /// a restart replaced, are dropped; those still waiting take the tick <paramref name="ticks"/> gives their number,
    /// when it gives one.
    /// </summary>
    public void Settle(long game, long taken, ReadOnlySpan<CommandStamp> ticks)
    {
        _ranCount = 0;
        foreach (var kind in _kinds)
            kind.Settle(game, taken, ticks, this);
        _ran.AsSpan(0, _ranCount).Sort(_ranOn.AsSpan(0, _ranCount)); // each kind's in order, then all: by number
    }

    /// <summary>A frame whose snapshot covers no tick: none ran.</summary>
    public void ClearRan() => _ranCount = 0;

    /// <summary>
    /// The tick the command numbered <paramref name="sequence"/> ran on, among <see cref="Ran"/>; 0 when it isn't.
    /// </summary>
    public long TickOf(long sequence)
    {
        for (var i = 0; i < _ranCount; i++)
        {
            if (_ran[i] == sequence)
                return _ranOn[i];
        }
        return 0;
    }

    // Notes that the command numbered `sequence` ran, on `tick`.
    private void AddRan(long sequence, long tick)
    {
        if (_ranCount == _ran.Length)
        {
            Array.Resize(ref _ran, _ran.Length * 2);
            Array.Resize(ref _ranOn, _ranOn.Length * 2);
        }
        _ranOn[_ranCount] = tick;
        _ran[_ranCount++] = sequence;
    }

    // One kind's pending commands.
    private abstract class Kind
    {
        public abstract void Settle(long game, long taken, ReadOnlySpan<CommandStamp> ticks, PendingCommands into);
    }

    // One kind's pending commands, in the order sent, each with the game it was sent to: grown once, so sending and
    // settling allocate nothing once the most commands pending at once have been.
    private sealed class Kind<T> : Kind
        where T : unmanaged
    {
        private PendingCommand<T>[] _items = new PendingCommand<T>[4];
        private long[] _games = new long[4];
        private int _count;

        public ReadOnlySpan<PendingCommand<T>> Items => _items.AsSpan(0, _count);

        public void Add(in PendingCommand<T> item, long game)
        {
            if (_count == _items.Length)
            {
                Array.Resize(ref _items, _count * 2);
                Array.Resize(ref _games, _count * 2);
            }
            _items[_count] = item;
            _games[_count] = game;
            _count++;
        }

        public override void Settle(long game, long taken, ReadOnlySpan<CommandStamp> ticks, PendingCommands into)
        {
            var kept = 0;
            for (var i = 0; i < _count; i++)
            {
                var item = _items[i];
                if (_games[i] != game)
                    continue; // sent to a game a restart replaced: gone with it
                if (item.RunsOn == 0) // its tick, said by the sim's thread with the snapshot that runs it at the latest
                {
                    foreach (var stamp in ticks)
                    {
                        if (stamp.Sequence == item.Sequence)
                            item = item with { RunsOn = stamp.Tick };
                    }
                }
                if (item.Sequence <= taken)
                {
                    into.AddRan(item.Sequence, item.RunsOn);
                    continue;
                }
                _items[kept] = item;
                _games[kept] = game;
                kept++;
            }
            _count = kept;
        }
    }
}
