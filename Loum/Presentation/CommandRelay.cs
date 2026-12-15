using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// Hands the players' commands to a sim, each to run on the tick after the sim's current one plus an input delay of a
/// few ticks or none. With a delay, it keeps each command until its tick is the sim's next, then hands it over; each
/// tick, the sim runs that tick's commands first, every player's, by player, then in the order each player sent them.
/// A session makes its own from the input delay it's given, so a presenter sends through
/// <see cref="SimSession.Send{T}(in T)"/> and never needs one. Make one to send commands to a sim you step yourself, with no
/// session, as a headless run does: send a player's commands through it alone, and call <see cref="Deliver"/> right
/// before each step of the sim.
/// </summary>
/// <remarks>
/// <para>
/// Decision 517, #384: every game on Loum is lockstep, each peer running the whole sim on the same commands, so a
/// command goes through a relay that orders each tick's commands for every peer. This one is the loopback, for a game
/// on one machine. A relay over the network will keep the other peers' commands the same way, as they come, and hold a
/// step back until every peer's for it are in.
/// </para>
/// <para>
/// The commands it keeps are the session's, as network traffic would be, not the sim's: the sim's checksum doesn't
/// cover them and a save doesn't hold them, so a save taken while some wait drops them, and a load starts with an empty
/// relay. Each keeps the sequence <see cref="Send{T}"/> returned (the sim's internal <c>SendNumbered</c>), numbered on
/// from the sim's own, so a rejection names the number the sender holds. The delay is fixed for the relay's life, so a
/// player's commands always run in the order sent. With a delay of 0 it hands each command over at once, as the sim's
/// own <c>Send</c> does.
/// </para>
/// </remarks>
public sealed class CommandRelay
{
    private readonly Sim _sim;
    private readonly Dictionary<Type, IKept> _kinds = []; // looked up only (D2)
    private (int Player, long Next)[] _next = new (int, long)[4]; // each player's next number, by player
    private int _players;
    private (long Tick, int Player, long Sequence, IKept Kind, int Slot)[] _waiting = new (long, int, long, IKept, int)[
        16
    ]; // in (tick, player, sequence) order
    private int _count;

    /// <summary>A relay sending commands to <paramref name="sim"/>, each run <paramref name="inputDelay"/> ticks later than the next.</summary>
    /// <param name="sim">The sim it hands the commands to. The relay doesn't own it.</param>
    /// <param name="inputDelay">How many ticks after the next one a command sent runs on: 0 for the next.</param>
    /// <exception cref="ArgumentNullException"><paramref name="sim"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="inputDelay"/> is negative.</exception>
    public CommandRelay(Sim sim, int inputDelay = 0)
    {
        ArgumentNullException.ThrowIfNull(sim);
        ArgumentOutOfRangeException.ThrowIfNegative(inputDelay);
        _sim = sim;
        InputDelay = inputDelay;
    }

    /// <summary>
    /// How many ticks after the next one a command sent now runs on: 0, the default, for the next tick. A player sees
    /// an order taken that many ticks later.
    /// </summary>
    public int InputDelay { get; }

    /// <summary>The tick a command sent now runs on: the one after the sim's current tick, plus <see cref="InputDelay"/>.</summary>
    /// <exception cref="InvalidOperationException">The sim is on another thread.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    internal long RunsOn => _sim.Tick + 1 + InputDelay;

    /// <summary>How many commands it keeps for a later tick.</summary>
    internal int Waiting => _count;

    /// <summary>
    /// Sends one of the game's commands as <paramref name="player"/>, to run on the tick after the sim's current one
    /// plus <see cref="InputDelay"/>, where the sim checks it again and may reject it. Between two ticks, on the sim's
    /// thread.
    /// </summary>
    /// <typeparam name="T">One of the game's command types.</typeparam>
    /// <param name="player">Who sends it: 0 for the one player of a game on one machine.</param>
    /// <param name="command">The command.</param>
    /// <returns>Its stamp: the tick it runs on, its player, and its sequence, the number its rejection names.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="player"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">
    /// No system handles the kind; or the sim is stepping, faulted, or on another thread.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    public CommandStamp Send<T>(int player, in T command)
        where T : unmanaged
    {
        if (InputDelay == 0)
            return _sim.Send(player, command);
        ArgumentOutOfRangeException.ThrowIfNegative(player);
        if (!_sim.Handles<T>())
        {
            throw new InvalidOperationException(
                $"No system handles {typeof(T).Name}: a game's system says it does in its constructor, setup.Handle<{typeof(T).Name}>(this)."
            );
        }
        return Keep(player, command, Take(player));
    }

    /// <summary>
    /// Keeps a command numbered <paramref name="sequence"/> already, by its sender's own count, to run on the tick after
    /// the sim's current one plus <see cref="InputDelay"/>, whatever the delay: a session whose sim runs on a worker
    /// numbers its commands as they're sent and has the worker keep them here as it takes them (decision 517, #402).
    /// On the sim's thread. A relay kept this way numbers nothing itself: <see cref="Send{T}"/> isn't called on it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The sim is on another thread.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    internal CommandStamp Keep<T>(int player, in T command, long sequence)
        where T : unmanaged
    {
        var tick = RunsOn;
        if (!_kinds.TryGetValue(typeof(T), out var kept))
            _kinds.Add(typeof(T), kept = new Kept<T>());
        Keep(tick, player, sequence, kept, ((Kept<T>)kept).Add(command));
        return new CommandStamp(tick, player, sequence);
    }

    /// <summary>
    /// Hands the sim the commands it keeps for the sim's next tick, by player, then in the order each player sent them.
    /// Call it right before each step of the sim: a session does, so a presenter never calls it.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The sim stepped past a command's tick without this handing it over; the sim gave a command's number to another
    /// command of the player's since it was sent, one sent straight to the sim; or the sim is stepping, faulted, or on
    /// another thread. A command the sim refuses is dropped.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    public void Deliver()
    {
        if (_count == 0)
            return;
        var next = _sim.Tick + 1;
        if (_waiting[0].Tick < next)
        {
            throw new InvalidOperationException(
                $"The sim stepped past tick {_waiting[0].Tick} without its commands: call the relay's Deliver right before each step."
            );
        }
        var due = 0;
        try
        {
            while (due < _count && _waiting[due].Tick == next)
            {
                var (_, player, sequence, kind, slot) = _waiting[due++]; // gone whether the sim takes it or refuses it
                kind.Hand(_sim, player, sequence, slot);
            }
        }
        finally
        {
            Array.Copy(_waiting, due, _waiting, 0, _count - due);
            _waiting.AsSpan(_count - due, due).Clear(); // no kind held by a place no command is in
            _count -= due;
        }
    }

    // The player's next number, taken: on from the relay's last for it, or from the sim's, whichever is later.
    private long Take(int player)
    {
        var at = 0;
        while (at < _players && _next[at].Player < player)
            at++;
        var sims = _sim.NextSequence(player);
        if (at < _players && _next[at].Player == player)
        {
            var sequence = Math.Max(_next[at].Next, sims);
            _next[at].Next = sequence + 1;
            return sequence;
        }
        if (_players == _next.Length)
            Array.Resize(ref _next, _next.Length * 2);
        Array.Copy(_next, at, _next, at + 1, _players - at);
        _next[at] = (player, sims + 1);
        _players++;
        return sims;
    }

    // Keeps a command in its place, by (tick, player, sequence): last, unless it runs before some.
    private void Keep(long tick, int player, long sequence, IKept kind, int slot)
    {
        if (_count == _waiting.Length)
            Array.Resize(ref _waiting, _waiting.Length * 2);
        var at = _count;
        while (at > 0 && Before((tick, player, sequence), _waiting[at - 1]))
            at--;
        Array.Copy(_waiting, at, _waiting, at + 1, _count - at);
        _waiting[at] = (tick, player, sequence, kind, slot);
        _count++;
    }

    // True when `one` runs before `other`.
    private static bool Before(
        (long Tick, int Player, long Sequence) one,
        in (long Tick, int Player, long Sequence, IKept Kind, int Slot) other
    ) =>
        one.Tick != other.Tick ? one.Tick < other.Tick
        : one.Player != other.Player ? one.Player < other.Player
        : one.Sequence < other.Sequence;

    // A command kind's kept values.
    private interface IKept
    {
        // Hands the sim the command in `slot`, numbered `sequence`, and frees the slot.
        void Hand(Sim sim, int player, long sequence, int slot);
    }

    // A command kind's kept values, each in a slot freed when it's handed over and taken again by a later one: grown
    // once, so a send allocates nothing once the most commands kept at once have been.
    private sealed class Kept<T> : IKept
        where T : unmanaged
    {
        private T[] _values = new T[16];
        private int _count; // the slots ever taken
        private int[] _free = new int[16]; // the slots freed among them, the last freed taken first
        private int _freeCount;

        public int Add(in T value)
        {
            int slot;
            if (_freeCount > 0)
            {
                slot = _free[--_freeCount];
            }
            else
            {
                if (_count == _values.Length)
                    Array.Resize(ref _values, _values.Length * 2);
                slot = _count++;
            }
            _values[slot] = value;
            return slot;
        }

        public void Hand(Sim sim, int player, long sequence, int slot)
        {
            if (_freeCount == _free.Length)
                Array.Resize(ref _free, _free.Length * 2);
            _free[_freeCount++] = slot; // freed first: a refusal below leaves no slot taken by a command gone
            sim.SendNumbered(player, _values[slot], sequence);
        }
    }
}
