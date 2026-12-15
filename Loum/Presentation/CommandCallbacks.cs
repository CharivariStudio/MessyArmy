namespace Loum.Presentation;

/// <summary>
/// The callbacks of the commands a session sent with one (#407), on the presenter's thread alone: each kept with its
/// command's number, the game it was sent to and its state, until a snapshot shows what became of it. Kept by the
/// state's type, so a callback with a struct state is held without boxing; grown once, so sending and calling back
/// allocate nothing once the most callbacks waiting at once have been.
/// </summary>
internal sealed class CommandCallbacks
{
    private readonly Dictionary<Type, Store> _byState = []; // looked up only (D2)
    private readonly List<Store> _stores = []; // the same, in the order first used
    private Due[] _due = new Due[8];
    private int _waiting; // how many callbacks wait, all stores told
    private bool _ended; // the session was disposed: no callback is called again

    /// <summary>Whether any callback waits for its command's outcome.</summary>
    public bool Waiting => _waiting > 0;

    /// <summary>
    /// Keeps <paramref name="onDone"/> and <paramref name="state"/> for the command numbered
    /// <paramref name="sequence"/>, sent to the game numbered <paramref name="game"/>.
    /// </summary>
    public void Add<TState>(long sequence, long game, TState state, Action<TState, CommandOutcome> onDone)
    {
        if (!_byState.TryGetValue(typeof(TState), out var store))
        {
            store = new Store<TState>();
            _byState.Add(typeof(TState), store);
            _stores.Add(store);
        }
        ((Store<TState>)store).Add(sequence, game, state, onDone);
        _waiting++;
    }

    /// <summary>
    /// Calls back every command <paramref name="snapshot"/> shows the outcome of, in its game numbered
    /// <paramref name="game"/>: those of another game, dropped by a restart, first, then those the sim had taken,
    /// numbered up to the snapshot's last command taken, each by its number, refused when its rejections hold it. Each
    /// is let go before it's called, so a callback may send again. Every one is called whatever an earlier one threw.
    /// </summary>
    /// <returns>What the callbacks threw, the first and how many; null when none did.</returns>
    public CommandCallbackException? Answer(Snapshot snapshot, long game, PendingCommands pending)
    {
        var count = 0;
        var taken = snapshot.Sequence;
        foreach (var store in _stores)
            store.Gather(game, taken, ref _due, ref count);
        if (count == 0)
            return null;
        _due.AsSpan(0, count).Sort();
        Exception? first = null;
        var (firstSequence, threw) = (0L, 0);
        for (var i = 0; i < count && !_ended; i++) // a callback that disposed the session ends the calls
        {
            var (_, dropped, sequence, store, slot) = _due[i];
            _due[i] = default; // no store held by a place no callback is in
            var outcome = dropped
                ? new CommandOutcome(sequence, CommandHow.Dropped, 0, default)
                : Outcome(snapshot, pending, sequence);
            _waiting--;
            try
            {
                store.Call(slot, outcome);
            }
            catch (Exception e) // the others still called: none is lost
            {
                if (first is null)
                    (first, firstSequence) = (e, sequence);
                threw++;
            }
        }
        return first is null ? null : new CommandCallbackException(first, firstSequence, threw);
    }

    /// <summary>
    /// The session disposed, from a callback or not: every callback let go, its state with it, and none called again,
    /// those due in the step running among them.
    /// </summary>
    public void End()
    {
        _ended = true;
        _waiting = 0;
        foreach (var store in _stores)
            store.Clear();
        _due.AsSpan().Clear();
    }

    // A command the sim had taken: refused when the snapshot's rejections hold it, ran otherwise, on its tick.
    private static CommandOutcome Outcome(Snapshot snapshot, PendingCommands pending, long sequence)
    {
        var tick = pending.TickOf(sequence) is > 0 and var on ? on : snapshot.Tick;
        foreach (var rejection in snapshot.Rejections)
        {
            if (rejection.Sequence == sequence)
                return new CommandOutcome(sequence, CommandHow.Refused, tick, rejection.Refusal);
        }
        return new CommandOutcome(sequence, CommandHow.Ran, tick, default);
    }

    // A callback due, in calling order: dropped ones first, then by number.
    private readonly record struct Due(int Order, bool Dropped, long Sequence, Store Store, int Slot) : IComparable<Due>
    {
        public int CompareTo(Due other) =>
            Order != other.Order ? Order.CompareTo(other.Order) : Sequence.CompareTo(other.Sequence);
    }

    // One state type's callbacks.
    private abstract class Store
    {
        // Adds its callbacks due to `due`: those of another game than `game`, and those numbered up to `taken`.
        public abstract void Gather(long game, long taken, ref Due[] due, ref int count);

        // Lets the callback in `slot` go, then calls it with `outcome`.
        public abstract void Call(int slot, CommandOutcome outcome);

        // Lets every callback go.
        public abstract void Clear();

        protected void Note(ref Due[] due, ref int count, bool dropped, long sequence, int slot)
        {
            if (count == due.Length)
                Array.Resize(ref due, count * 2);
            due[count++] = new Due(dropped ? 0 : 1, dropped, sequence, this, slot);
        }
    }

    // One state type's callbacks, each in a slot freed as it's called and taken again by a later one.
    private sealed class Store<TState> : Store
    {
        private (long Sequence, long Game, TState State, Action<TState, CommandOutcome>? OnDone)[] _slots = new (
            long,
            long,
            TState,
            Action<TState, CommandOutcome>?
        )[4];
        private int _used; // the slots ever taken
        private int[] _free = new int[4]; // the slots freed among them
        private int _freeCount;

        public void Add(long sequence, long game, TState state, Action<TState, CommandOutcome> onDone)
        {
            int slot;
            if (_freeCount > 0)
            {
                slot = _free[--_freeCount];
            }
            else
            {
                if (_used == _slots.Length)
                    Array.Resize(ref _slots, _used * 2);
                slot = _used++;
            }
            _slots[slot] = (sequence, game, state, onDone);
        }

        public override void Gather(long game, long taken, ref Due[] due, ref int count)
        {
            for (var slot = 0; slot < _used; slot++)
            {
                var (sequence, of, _, onDone) = _slots[slot];
                if (onDone is null)
                    continue; // free
                if (of != game)
                    Note(ref due, ref count, dropped: true, sequence, slot);
                else if (sequence <= taken)
                    Note(ref due, ref count, dropped: false, sequence, slot);
            }
        }

        public override void Clear()
        {
            _slots.AsSpan().Clear();
            (_used, _freeCount) = (0, 0);
        }

        public override void Call(int slot, CommandOutcome outcome)
        {
            var (_, _, state, onDone) = _slots[slot];
            _slots[slot] = default; // let go first: the callback may send again, into this very slot
            if (_freeCount == _free.Length)
                Array.Resize(ref _free, _freeCount * 2);
            _free[_freeCount++] = slot;
            onDone!(state, outcome); // !: gathered as held
        }
    }
}
