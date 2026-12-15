using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// One of the two sets of orders the presenter's thread hands a session's worker (decision 517 as amended, #402): the
/// commands sent and the asks made since the last set went, the ticks asked of it, a pause or a run, the restarts
/// ordered (#403), and, for the tests, a read of the sim. The presenter fills one while the worker carries the other
/// out; whoever holds a set is the only one to touch its part (<see cref="SimWorker"/> hands them over). Each kind of
/// command or query has one store for both sets, made the first time the kind is sent or asked, each set its own half
/// of it, so filling and carrying a set allocate nothing once a kind has been used, whichever set it lands in.
/// </summary>
internal sealed class WorkerOrders
{
    /// <summary>No change of the pause: <see cref="Pause"/>'s value when the presenter set none.</summary>
    public const int Unchanged = 0;

    /// <summary><see cref="Pause"/>'s value when the presenter paused the worker's clock.</summary>
    public const int Paused = 1;

    /// <summary><see cref="Pause"/>'s value when the presenter set the worker's clock running again.</summary>
    public const int Running = 2;

    // The kinds a set's store lists before its list grows: more kinds than a game sends and asks in one frame.
    private const int Kinds = 64;

    private readonly int _half; // which half of each store is this set's: 0 or 1

    // Both sets' stores, by the store's own type, so a command and a query of one type never meet; the presenter's
    // alone, looked up only (D2).
    private readonly Dictionary<Type, IKindOrders> _stores;
    private readonly List<IKindOrders> _held = new(Kinds); // the stores holding this set's orders, in the order given

    /// <summary>
    /// The set using half <paramref name="half"/> of each store in <paramref name="stores"/>, which both sets share.
    /// </summary>
    public WorkerOrders(int half, Dictionary<Type, IKindOrders> stores)
    {
        _half = half;
        _stores = stores;
    }

    /// <summary>One kind's orders, both sets' halves of them.</summary>
    internal interface IKindOrders
    {
        /// <summary>
        /// On the worker: the kind's orders in half <paramref name="half"/> carried out, on <paramref name="sim"/>, the
        /// game numbered <paramref name="game"/>.
        /// </summary>
        void Carry(int half, Sim sim, long game, CommandRelay relay, SentKinds sent, int player, SnapshotWriter writer);

        /// <summary>Forgets those of half <paramref name="half"/>.</summary>
        void Clear(int half);
    }

    /// <summary>The ticks asked of the worker, run at once whatever its clock: a paused game's steps.</summary>
    public long Ticks { get; set; }

    /// <summary>
    /// The ticks asked once the set held a restart (#403): run on the game it starts, as with the sim on the
    /// presenter's thread, whose step runs its restarts before its ticks. <see cref="Ticks"/>, asked before, go with
    /// the old game.
    /// </summary>
    public long TicksAfterRestart { get; set; }

    /// <summary>The pause last set: <see cref="Unchanged"/>, <see cref="Paused"/> or <see cref="Running"/>.</summary>
    public int Pause { get; set; }

    /// <summary>Whether it holds an ask: the worker takes the session's answers to carry it out.</summary>
    public bool Asks { get; private set; }

    /// <summary>For the tests alone: a read of the sim on the worker, between two ticks.</summary>
    public Action<Sim>? Read { get; set; }

    /// <summary>
    /// The restarts ordered (#403), in order, carried out after the set's commands and asks: those name the game the
    /// presenter showed as it made them, which goes with its sim.
    /// </summary>
    public List<Func<Sim, RestartResult>> Restarts { get; } = [];

    /// <summary>True when it holds nothing to hand over.</summary>
    public bool IsEmpty =>
        _held.Count == 0
        && Ticks == 0
        && TicksAfterRestart == 0
        && Pause == Unchanged
        && Read is null
        && Restarts.Count == 0;

    /// <summary>
    /// Adds <paramref name="command"/>, numbered <paramref name="sequence"/> for the game numbered
    /// <paramref name="game"/>, after those held: dropped as it's carried out when a restart has replaced that game
    /// since (#403).
    /// </summary>
    public void Command<T>(in T command, long sequence, long game)
        where T : unmanaged
    {
        if (!_stores.TryGetValue(typeof(CommandOrders<T>), out var store))
            _stores.Add(typeof(CommandOrders<T>), store = new CommandOrders<T>());
        var commands = (CommandOrders<T>)store;
        if (commands.Add(_half, command, sequence, game))
            _held.Add(commands);
    }

    /// <summary>Adds ask <paramref name="ticket"/> of <paramref name="kind"/>, <paramref name="query"/>.</summary>
    public void Ask<TQuery, TAnswer>(AskedAnswers<TQuery, TAnswer> kind, in TQuery query, long ticket)
        where TQuery : unmanaged, IQuery<TAnswer>
        where TAnswer : unmanaged
    {
        if (!_stores.TryGetValue(typeof(AskOrders<TQuery, TAnswer>), out var store))
            _stores.Add(typeof(AskOrders<TQuery, TAnswer>), store = new AskOrders<TQuery, TAnswer>(kind));
        var asks = (AskOrders<TQuery, TAnswer>)store;
        if (asks.Add(_half, query, ticket))
            _held.Add(asks);
        Asks = true;
    }

    /// <summary>
    /// On the worker: keeps each command in <paramref name="relay"/> for its tick, noting its kind in
    /// <paramref name="sent"/> for its rejection and its tick in <paramref name="writer"/> for the presenter's pending
    /// commands (#407), but those numbered for a game before <paramref name="game"/>, which a restart replaced; and
    /// answers each ask from <paramref name="sim"/>, every kind in the order first given.
    /// </summary>
    public void Carry(Sim sim, long game, CommandRelay relay, SentKinds sent, int player, SnapshotWriter writer)
    {
        foreach (var held in _held)
            held.Carry(_half, sim, game, relay, sent, player, writer);
    }

    /// <summary>Empties it.</summary>
    public void Clear()
    {
        foreach (var held in _held)
            held.Clear(_half);
        _held.Clear();
        Ticks = 0;
        TicksAfterRestart = 0;
        Pause = Unchanged;
        Asks = false;
        Read = null;
        Restarts.Clear();
    }

    // One command kind's commands, each with the number Send returned and the game it was numbered for, in each set's
    // half.
    private sealed class CommandOrders<T> : IKindOrders
        where T : unmanaged
    {
        private readonly T[][] _commands = [new T[4], new T[4]];
        private readonly long[][] _sequences = [new long[4], new long[4]];
        private readonly long[][] _games = [new long[4], new long[4]];
        private readonly int[] _counts = new int[2];

        // True when it's the half's first.
        public bool Add(int half, in T command, long sequence, long game)
        {
            var count = _counts[half];
            if (count == _commands[half].Length)
            {
                Array.Resize(ref _commands[half], count * 2);
                Array.Resize(ref _sequences[half], count * 2);
                Array.Resize(ref _games[half], count * 2);
            }
            _commands[half][count] = command;
            _sequences[half][count] = sequence;
            _games[half][count] = game;
            _counts[half] = count + 1;
            return count == 0;
        }

        public void Carry(
            int half,
            Sim sim,
            long game,
            CommandRelay relay,
            SentKinds sent,
            int player,
            SnapshotWriter writer
        )
        {
            var kind = RefusalNames.Of<T>();
            var (commands, sequences, games) = (_commands[half], _sequences[half], _games[half]);
            for (var i = 0; i < _counts[half]; i++)
            {
                if (games[i] != game)
                    continue; // #403: it names the entities of a game a restart replaced
                sent.Add(sequences[i], kind); // decision 515: the worker's alone, which reads the rejections
                writer.Took(relay.Keep(player, commands[i], sequences[i])); // #407: the presenter learns its tick
            }
        }

        public void Clear(int half) => _counts[half] = 0;
    }

    // One query kind's asks, each with its ticket, in each set's half.
    private sealed class AskOrders<TQuery, TAnswer>(AskedAnswers<TQuery, TAnswer> kind) : IKindOrders
        where TQuery : unmanaged, IQuery<TAnswer>
        where TAnswer : unmanaged
    {
        private readonly TQuery[][] _queries = [new TQuery[4], new TQuery[4]];
        private readonly long[][] _tickets = [new long[4], new long[4]];
        private readonly int[] _counts = new int[2];

        // True when it's the half's first.
        public bool Add(int half, in TQuery query, long ticket)
        {
            var count = _counts[half];
            if (count == _queries[half].Length)
            {
                Array.Resize(ref _queries[half], count * 2);
                Array.Resize(ref _tickets[half], count * 2);
            }
            _queries[half][count] = query;
            _tickets[half][count] = ticket;
            _counts[half] = count + 1;
            return count == 0;
        }

        public void Carry(
            int half,
            Sim sim,
            long game,
            CommandRelay relay,
            SentKinds sent,
            int player,
            SnapshotWriter writer
        )
        {
            var (queries, tickets) = (_queries[half], _tickets[half]);
            for (var i = 0; i < _counts[half]; i++)
                kind.Give(sim, queries[i], tickets[i]);
        }

        public void Clear(int half) => _counts[half] = 0;
    }
}
