using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// A game's searches for the way on, run on dedicated workers across ticks (decision 415): a system asks on one
/// tick for an answer it will take on a later one, <see cref="Ask"/>, and on that tick every answer due is there,
/// <see cref="Deliver"/> waiting for a search still running, so what a tick finds never depends on how fast a
/// thread ran. A system makes one with <see cref="SystemSetup.PathSearches"/>; the sim owns its threads and stops
/// them when it's disposed.
/// </summary>
/// <remarks>
/// <para>
/// While its maps aren't edited it holds no state of the sim's. An answer is <see cref="Map.WayOn"/>, the route's
/// next few turns, a pure function of the map, the kind and the two points, so asking only starts the search early:
/// <see cref="Answer"/> gives the same turns for a request never asked, searched then on the sim's thread. What's in
/// flight is therefore the asking system's to keep, in a component (the unit, where from, where to and the tick
/// it's due), and a save holds it there: after a load the system asks again, or doesn't, and gets the same answers
/// on the same ticks. An answer carries <see cref="MostTurns"/> turns at most, what a game pulls its route straight
/// across (decision 420's note). Across an <see cref="Edit(Map, int, int, int, int, ReadOnlySpan{byte})"/> it holds too: an edit drops what was asked of the map
/// before it and not yet delivered, and asks each again on the map as edited, due on the same tick (decision 450), so
/// a load between the two, asking again of the map it has, the edited one, gives the same answers.
/// </para>
/// <para>
/// The workers are threads of their own, not the pool Loum's passes split over (decision 183), so they search while
/// a tick's passes run, and between ticks. How many is the sim's setting (<see cref="Sim.DefaultPathWorkers"/>, 1),
/// whatever its threads: never more than a map has searches at once less the sim's own, started the first time a
/// system asks; with none, the searches run when the answers are due. The sim's thread searches too rather than wait
/// idle: what's due and not begun, it takes itself. A worker reads its map and nothing else of the sim: never Flecs.
/// The answers due on a tick are kept by unit, then in the order asked, whatever order the searches ended in.
/// </para>
/// <para>
/// The second place Loum makes threads (rule D4), after <c>Workers.cs</c>. A tick that asks and takes allocates
/// nothing once the lists have grown to its requests (X5). To be sure of it, nothing on a tick's path takes a
/// <c>System.Threading.Lock</c> or waits on an event: the requests are guarded by a spin lock, held for a few moves
/// of memory, and the sim's thread spins, giving its turn away, while a worker ends a search it waits for. A
/// <c>Lock</c> makes its wait event the first time a thread has to block for it, managed bytes that would land in
/// some later tick: 280 in a tick of the coverage build, where the lock is held longer. The sim's thread can still
/// give way in two places, neither of which allocates: the spin lock's own back-off, when a worker is put aside
/// while it holds it, and the OS's semaphore a request wakes a sleeping worker through (<see cref="Wakes"/>, never
/// a monitor, whose waits allocate now and then on .NET 11: #191). Only a worker with nothing to search sleeps.
/// </para>
/// <para>
/// A map changes through <see cref="Edit(Map, int, int, int, int, ReadOnlySpan{byte})"/> alone (decision 432), which takes its turn among the searches: no search
/// begins while it waits, and those a worker began end first. Then every request of the map not yet delivered is
/// asked again, of the map as edited, due on the tick it was (decision 450): what's due after an edit is the edited
/// map's answer, whenever it was asked, and an answer is still a pure function of the map as it is when it's due. In
/// a dev build a sim can check each edit against a fresh build of the edited map, on a worker (decision 430,
/// <c>Sim.CheckMapEdits</c>).
/// </para>
/// </remarks>
public sealed partial class PathSearches : IDisposable
{
    /// <summary>
    /// The most turns an answer carries: what a route is pulled straight across at most before the unit asks again
    /// from the turn it reached. On open ground a route has two or three, a diagonal and a straight leg, so it comes
    /// whole; across mixed terrain a line that replaces more than a few turns seldom costs no more, and the next
    /// answer pulls on from where the last one reached. 64 bytes a request.
    /// </summary>
    public const int MostTurns = 8;

    private const int Waiting = 0, // asked, no search begun
        Started = 1, // a thread is searching it
        Done = 2,
        Parked = 3; // asked, no search begun, held from the workers while an edit waits (decision 450)

    // An answer's turns, inline: a request moves as one value.
    [InlineArray(MostTurns)]
    private struct Turns
    {
        private MapPoint _first;
    }

    // A request, from its asking to the tick it's due.
    private struct Request
    {
        public long Due;
        public long Unit;
        public long Sequence; // its place among everything asked: a unit's own requests in the order it asked them
        public Map Map;
        public Exception? Error; // what its search threw, on whichever thread: thrown on the tick it's due
        public Turns Next; // the route's next turns, the first `Count` of them
        public MapPoint From;
        public MapPoint Goal;
        public int Kind;
        public int Count; // how many turns the answer has, MostTurns at most: 0 for no route
        public int State;
    }

    // The requests' lock, held for the length of a `using`: taken as it's made, given back as it's disposed.
    private readonly ref struct Held
    {
        private readonly ref SpinLock _gate;
        private readonly bool _taken;

        public Held(ref SpinLock gate)
        {
            _gate = ref gate;
            _taken = false;
            _gate.Enter(ref _taken);
        }

        public void Dispose()
        {
            if (_taken)
                _gate.Exit(useMemoryBarrier: false);
        }
    }

    private readonly Wakes _work = new(); // woken once a request is asked: a worker wakes for it
    private readonly Thread?[] _threads; // the workers, each made at the first request

    // Guards the requests, their count and what's next; a search runs outside it. Not readonly: a spin lock is a
    // struct that changes as it's taken. No owner tracking: nothing takes it twice, and it costs a thread's id each time.
    private SpinLock _gate = new(enableThreadOwnerTracking: false);
    private Request[] _requests = new Request[64]; // asked and not yet delivered, in the order asked
    private int _count;
    private int _next; // no request before this one is waiting for a search
    private Request[] _due = new Request[64]; // this tick's answers, by unit then sequence
    private int _dueCount;
    private long _sequence;
    private long _delivered; // the last tick delivered: a request is due after it
    private long _workerBytes; // what the workers allocated since the last delivery (decision 188)
    private long _searchedByWorkers;
    private long _failed;
    private long _unasked; // answers searched on the sim's thread for a request never asked (#119)
    private volatile bool _stopping;
    private volatile bool _hold; // a test's, see HoldWorkers
    private volatile bool _waited; // a delivery waits for the workers: a test's held workers go on
    private Map? _editing; // decision 450: the map an edit is under way of, every request held meanwhile
    private long _editNumber; // which edit is under way, so a scope ended or copied can't touch a later one

    /// <summary>
    /// Searches with <paramref name="workers"/> path workers: 0 to one less than a map has searches at once
    /// (<see cref="Map.MaxSearches"/>), the sim's thread being the other, so none ever waits for a search's
    /// state on a map the sim made.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="workers"/> is negative, or more than <see cref="MostWorkers"/>.</exception>
    internal PathSearches(int workers)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(workers);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(workers, MostWorkers);
        _threads = new Thread?[workers];
    }

    /// <summary>The most path workers a sim has: with its own thread, a map's searches at once.</summary>
    public static int MostWorkers => Map.MaxSearches - 1;

    /// <summary>The workers, the sim's thread not counted: none when the setting is 0.</summary>
    public int Workers => _threads.Length;

    /// <summary>The workers started so far: for tests of the lazy start.</summary>
    internal int StartedWorkers => _threads.AsValueEnumerable().Count(static t => t is not null);

    /// <summary>How many searches the workers ran so far, the sim's thread's not counted: for tests that check they did.</summary>
    internal long SearchedByWorkers => Interlocked.Read(ref _searchedByWorkers);

    /// <summary>How many searches threw so far, on any thread: for tests that check none ran on a map already freed.</summary>
    internal long Failed => Interlocked.Read(ref _failed);

    /// <summary>How many requests were asked so far: for tests and measures.</summary>
    internal long Asked => _sequence;

    /// <summary>
    /// How many answers <see cref="Answer"/> searched on the sim's thread for a request never asked (#119). By design
    /// on a load's first tick, one for each unit whose answer is due on it (the system asks again what's due later):
    /// anywhere else it's a system that forgot to ask, which the sim's determinism hides, every search being inside
    /// the tick. A game's tests assert it: 0, or the units due on a load's first tick.
    /// </summary>
    internal long UnaskedAnswers => _unasked;

    /// <summary>How many deliveries waited for a search a worker was still running: for tests that check a tick waits.</summary>
    internal long Waits { get; private set; }

    /// <summary>How many edits were made so far: for tests and measures.</summary>
    internal long Edits { get; private set; }

    /// <summary>
    /// How many requests an edit found asked of its map and not yet delivered, and asked again on the map as edited, due
    /// on the tick they were (decision 450): for tests that check it does.
    /// </summary>
    internal long AskedAgain { get; private set; }

    /// <summary>
    /// A test's: from now on a worker holds the request it takes, unsearched, until a delivery waits for the workers,
    /// so the answer of a request taken while none does is surely not ready when it's due, and its tick surely waits
    /// for it (decision 415). One taken while a delivery waits goes straight on. For good: a worker held couldn't be
    /// let go by turning it off.
    /// </summary>
    internal void HoldWorkers() => _hold = true;

    /// <summary>
    /// Asks the way on for a unit of kind <paramref name="kind"/> at <paramref name="from"/> of
    /// <paramref name="map"/> going to <paramref name="goal"/>, for <paramref name="unit"/>, wanted on tick
    /// <paramref name="due"/>: a worker begins the search as soon as one is free. On the sim's thread, in a tick.
    /// </summary>
    /// <param name="due">The tick the answer is taken on, after the last one delivered: the tick asked on plus the game's delay.</param>
    /// <param name="unit">Who asks: the answers of a tick are kept by unit.</param>
    /// <param name="map">The map to search, one the sim owns.</param>
    /// <param name="kind">The unit's kind of movement, by its place among the map's.</param>
    /// <param name="from">The point the route starts on, in milli-tiles.</param>
    /// <param name="goal">The point it leads to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A point is off the map, <paramref name="kind"/> isn't one of its kinds, or <paramref name="due"/> is a tick already delivered.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    [ChangesSim]
    public void Ask(long due, SimId unit, Map map, int kind, MapPoint from, MapPoint goal)
    {
        ArgumentNullException.ThrowIfNull(map);
        ObjectDisposedException.ThrowIf(_stopping, this);
        ArgumentOutOfRangeException.ThrowIfNegative(kind);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(kind, map.Kinds);
        if (!map.Holds(from))
            throw new ArgumentOutOfRangeException(nameof(from), from, "The point is off the map.");
        if (!map.Holds(goal))
            throw new ArgumentOutOfRangeException(nameof(goal), goal, "The point is off the map.");
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(due, _delivered);
        ThrowIfEditing();
        using (Locked())
        {
            if (_count == _requests.Length)
                Array.Resize(ref _requests, _requests.Length * 2);
            _requests[_count++] = new Request
            {
                Due = due,
                Unit = unit.Value,
                Sequence = ++_sequence,
                Map = map,
                Kind = kind,
                From = from,
                Goal = goal,
                State = Waiting,
            };
        }
        if (_threads.Length == 0)
            return;
        StartThreads();
        _work.Wake();
    }

    /// <summary>
    /// Edits <paramref name="map"/>, in its turn among the searches (decisions 432 and 450): the tiles of the rectangle
    /// <paramref name="width"/> by <paramref name="height"/> whose first tile is (<paramref name="left"/>,
    /// <paramref name="top"/>) are given <paramref name="costs"/>, a kind's rectangle after another's, each row by
    /// row, what crossing each tile costs that kind, 0 for a tile it doesn't cross. No search begins while it waits,
    /// and what a worker began is waited for; then every request of the map asked and not yet delivered is dropped and
    /// asked again of the map as edited, due on the tick it was. So what's due after an edit is the edited map's
    /// answer, whoever searched it and whenever (decision 415), and a load between the two, asking again of the map
    /// it has, gives the same. On the sim's thread, as a command runs or in the system's tick. Under the Mosaic the
    /// tables are rebuilt where the edit reaches, to what a fresh build gives (decision 430); under JPSW each kind the
    /// edit changes gets a new grid.
    /// </summary>
    /// <param name="map">The map to edit, one the sim owns.</param>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The rectangle isn't whole on the map, or the costs aren't one a tile of it and kind.</exception>
    /// <exception cref="InsufficientMemoryException">The memory can't be had: the map then answers no route.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    [ChangesSim]
    public void Edit(Map map, int left, int top, int width, int height, ReadOnlySpan<byte> costs) =>
        Edit(map, left, top, width, height, costs, [], []);

    /// <summary>
    /// <see cref="Edit(Map, int, int, int, int, ReadOnlySpan{byte})"/> with what stands on the rectangle (m5b, decision
    /// 457): <paramref name="masks"/>, its tiles' masks row by row, or none for none masked, and
    /// <paramref name="objects"/>, the map objects standing in it, by their points, which replace those there. The
    /// rectangle covers every tile whose mask changes.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">As the other's, or the masks aren't none or one a tile with no bit past the sub-tiles squared, or an object stands outside the rectangle or is of no kind of the map's ground.</exception>
    /// <exception cref="InsufficientMemoryException">The memory can't be had: the map then answers no route.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    [ChangesSim]
    public void Edit(
        Map map,
        int left,
        int top,
        int width,
        int height,
        ReadOnlySpan<byte> costs,
        ReadOnlySpan<ulong> masks,
        ReadOnlySpan<MapObject> objects
    )
    {
        using var editing = Editing(map);
        editing.Edit(left, top, width, height, costs, masks, objects);
    }

    /// <summary>
    /// Begins an edit of <paramref name="map"/> in several bands (decisions 432 and 450), what one large rectangle is
    /// handed over in: no search begins from now until the scope is disposed, and what a worker began is waited for,
    /// so none sees the map half edited; each <see cref="MapEditing.Edit(int, int, int, int, ReadOnlySpan{byte})"/> is a band, as <see cref="Edit(Map, int, int, int, int, ReadOnlySpan{byte})"/> is; once
    /// disposed, every request of the map asked and not yet delivered is asked again of the map as edited, once,
    /// whatever the bands. Nothing is asked or delivered meanwhile. On the sim's thread.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> is null.</exception>
    /// <exception cref="InvalidOperationException">An edit is under way already.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    [ChangesSim]
    public MapEditing Editing(Map map)
    {
        ArgumentNullException.ThrowIfNull(map);
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (_editing is not null)
            throw new InvalidOperationException("An edit of a map is under way: end it before another begins.");
        Settle();
        _editing = map;
        return new MapEditing(this, map, ++_editNumber);
    }

    /// <summary>A band of the edit <paramref name="number"/> of <paramref name="map"/>, under way (<see cref="MapEditing.Edit(int, int, int, int, ReadOnlySpan{byte})"/>).</summary>
    /// <exception cref="InvalidOperationException">That edit has ended.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    internal void EditBand(
        Map map,
        long number,
        int left,
        int top,
        int width,
        int height,
        ReadOnlySpan<byte> costs,
        ReadOnlySpan<ulong> masks,
        ReadOnlySpan<MapObject> objects
    )
    {
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (number != _editNumber || !ReferenceEquals(_editing, map))
            throw new InvalidOperationException("This edit of the map has ended: begin another.");
        map.Edit(left, top, width, height, costs, masks, objects);
        Edits++;
#if LOUM_NAMES
        Edited(map);
#endif
    }

    /// <summary>
    /// Ends the edit <paramref name="number"/> of <paramref name="map"/>: its map's requests asked again, once. A band
    /// refused changed nothing of its own. Nothing for an edit ended already, or once the sim is disposed.
    /// </summary>
    internal void EndEdit(Map map, long number)
    {
        if (number != _editNumber || !ReferenceEquals(_editing, map))
            return; // ended already
        _editing = null;
        if (_stopping)
            return; // the workers are gone, and the requests with the sim
        AskAgain(map);
    }

    // No search begun from now until AskAgain: every request waiting is held from the workers, and what a worker began
    // is waited for, as a delivery waits. After it no thread is in a search, and none takes one.
    private void Settle()
    {
        using (Locked())
        {
            for (var i = _next; i < _count; i++)
            {
                if (_requests[i].State == Waiting)
                    _requests[i].State = Parked;
            }
        }
        var first = 0;
        if (!AnyStarted(long.MaxValue, ref first))
            return;
        _waited = true; // a test's held workers go on, now that the edit waits for them
        var spinner = new SpinWait();
        while (AnyStarted(long.MaxValue, ref first))
            spinner.SpinOnce(sleep1Threshold: -1);
        _waited = false;
    }

    // Decision 450: every request of `map` not yet delivered, searched or not, waits again for a search of the map as it
    // now is, due on the tick it was; the other maps' held ones wait again as they were. The workers wake for them.
    private void AskAgain(Map map)
    {
        var waiting = 0;
        using (Locked())
        {
            for (var i = 0; i < _count; i++)
            {
                ref var request = ref _requests[i];
                if (ReferenceEquals(request.Map, map) && request.State is Done or Parked)
                {
                    AskedAgain++;
                    request.Next = default;
                    request.Count = 0;
                    request.Error = null;
                    request.State = Parked;
                }
                if (request.State != Parked)
                    continue;
                request.State = Waiting;
                waiting++;
            }
            _next = 0;
        }
        if (_threads.Length == 0 || waiting == 0)
            return;
        StartThreads();
        _work.Wake(waiting);
    }

    /// <summary>
    /// Makes ready the answers due on <paramref name="tick"/>, the system's first call of its tick: every request due
    /// on it is searched, by this thread when no worker began it, and a search a worker is still running is waited
    /// for (decision 415). Then <see cref="Answer"/> gives each. What was due on an earlier tick and never taken is
    /// dropped, unsearched unless a worker had begun it.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="tick"/> isn't after the last one delivered.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    /// <remarks>
    /// What a search threw comes out of here on the tick its request is due, on the sim's thread, whichever thread
    /// searched it and whenever: the first of the tick's by unit, then in the order asked. It faults the sim as a
    /// system's error does.
    /// </remarks>
    [ChangesSim]
    public void Deliver(in Tick tick)
    {
        ObjectDisposedException.ThrowIf(_stopping, this);
        var now = tick.Number;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(now, _delivered, nameof(tick));
        ThrowIfEditing();
        _delivered = now;
        _dueCount = 0;
#if LOUM_NAMES
        CheckEdited(now); // decision 430: what this tick's commands edited, checked on a worker from here on
#endif
        // What's due and no worker began: this thread's, which would only wait otherwise.
        while (Take(now, out var mine))
        {
            if (mine.Due == now)
                Search(ref mine); // one due on a tick gone by is dropped below: not searched for nothing
            using (Locked())
                Keep(mine);
        }
        // What a worker began, for this tick or one gone by: waited for, never skipped, so no request goes while a
        // worker is on it. Spinning, its turn given to whoever is ready, never asleep: at most one search a worker,
        // tens of microseconds to a few milliseconds, and nothing else of the tick can go on.
        var first = 0;
        if (AnyStarted(now, ref first))
        {
            Waits++;
            _waited = true; // a test's held workers go on, now that the tick waits for them
            var spinner = new SpinWait();
            while (AnyStarted(now, ref first))
                spinner.SpinOnce(sleep1Threshold: -1);
            _waited = false;
        }
        using (Locked())
            Gather(now);
        Allocations.AddWorkerBytes(Interlocked.Exchange(ref _workerBytes, 0)); // counted as this thread's (decision 188)
        var due = _due.AsSpan(0, _dueCount);
        // D5: a unit's requests by the order it asked them; a sequence is never given twice.
        due.Sort(static (a, b) => a.Unit != b.Unit ? a.Unit.CompareTo(b.Unit) : a.Sequence.CompareTo(b.Sequence));
        foreach (ref readonly var answer in due)
        {
            if (answer.Error is { } error)
                ExceptionDispatchInfo.Throw(error);
        }
    }

    /// <summary>
    /// The way on for <paramref name="unit"/>, of kind <paramref name="kind"/>, from <paramref name="from"/> of
    /// <paramref name="map"/> to <paramref name="goal"/>, as <see cref="Map.WayOn"/> gives it with room for
    /// <see cref="MostTurns"/> turns, into <paramref name="turns"/>, as many as it holds: the answer delivered this
    /// tick when the unit asked it, and the same turns searched now, on this thread, when it didn't, as after a
    /// load. Returns how many turns the answer has, 0 for no route. After <see cref="Deliver"/>, in the same tick.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A point is off the map, or <paramref name="kind"/> isn't one of its kinds.</exception>
    /// <exception cref="Interop.LoumNativeException">The map is freed.</exception>
    public int Answer(SimId unit, Map map, int kind, MapPoint from, MapPoint goal, Span<MapPoint> turns)
    {
        ArgumentNullException.ThrowIfNull(map);
        ThrowIfEditing();
        var due = _due.AsSpan(0, _dueCount);
        int low = 0,
            high = due.Length - 1;
        while (low <= high) // the unit's first answer
        {
            var middle = low + ((high - low) / 2);
            if (due[middle].Unit < unit.Value)
                low = middle + 1;
            else
                high = middle - 1;
        }
        for (var i = low; i < due.Length && due[i].Unit == unit.Value; i++)
        {
            ref readonly var answer = ref due[i];
            if (answer.From != from || answer.Goal != goal || answer.Kind != kind || !ReferenceEquals(answer.Map, map))
                continue;
            ((ReadOnlySpan<MapPoint>)answer.Next)[..Math.Min(answer.Count, turns.Length)].CopyTo(turns);
            return answer.Count;
        }
        _unasked++; // on the sim's thread, as every call of this is
        // With the room a worker's search has, whatever the caller's: an answer never hangs on who searched it.
        Span<MapPoint> searched = stackalloc MapPoint[MostTurns];
        var count = map.WayOn(kind, from, goal, searched);
        searched[..Math.Min(count, turns.Length)].CopyTo(turns);
        return count;
    }

    /// <summary>
    /// This tick's answers, as <see cref="Deliver"/> left them: each one's unit, its two points and the first turn
    /// answered, null for no route, by unit then in the order asked. For tests of the order.
    /// </summary>
    internal (SimId Unit, MapPoint From, MapPoint Goal, MapPoint? Next)[] Delivered() =>
        [
            .. _due.AsSpan(0, _dueCount)
                .ToArray()
                .AsValueEnumerable()
                .Select(static r => (new SimId(r.Unit), r.From, r.Goal, r.Count > 0 ? r.Next[0] : (MapPoint?)null)),
        ];

    /// <summary>How many requests are asked and not yet delivered: for tests.</summary>
    internal int Pending
    {
        get
        {
            using (Locked())
                return _count;
        }
    }

    /// <summary>How many requests a thread is searching now, or holds to search: for tests that catch a worker at it.</summary>
    internal int Searching
    {
        get
        {
            using (Locked())
            {
                var searching = 0;
                for (var i = 0; i < _count; i++)
                    searching += _requests[i].State == Started ? 1 : 0;
                return searching;
            }
        }
    }

    /// <summary>
    /// Stops the workers, each once the search it's on has ended, once: its sim's call when it's disposed, before it
    /// frees its maps. Asking after it is refused.
    /// </summary>
    public void Dispose()
    {
        if (_stopping)
            return;
        _stopping = true; // a test's held workers go on too, and end
        foreach (var thread in _threads)
        {
            if (thread is not null)
                _work.Wake(); // one each: a worker that wakes sees it's stopping
        }
        foreach (var thread in _threads)
            thread?.Join();
        _work.Dispose();
    }

    private Held Locked() => new(ref _gate);

    private void ThrowIfEditing()
    {
        if (_editing is not null)
        {
            throw new InvalidOperationException(
                "An edit of a map is under way: nothing is asked or delivered until it ends."
            );
        }
    }

    // Every worker's thread, made and started the first time a system asks.
    private void StartThreads()
    {
        if (_threads[0] is not null)
            return;
        for (var worker = 0; worker < _threads.Length; worker++)
        {
            var thread = new Thread(Loop) { IsBackground = true, Name = $"Loum path worker {worker + 1}" };
            thread.Start(worker + 1);
            _threads[worker] = thread;
        }
    }

    // A worker's thread: waits for a request, searches it outside the lock, keeps the answer.
    private void Loop(object? state)
    {
        var worker = (int)state!; // !: Start always passes the worker's number
        Tracy.NameThread($"Loum path worker {worker}"); // decision 369: named in Tracy, in the Profile build
        Wakes.Prepare(); // its first wait's bytes now, not in a search a tick counts: a spin lock's back-off sleeps
        while (true)
        {
            _work.Wait();
            if (_stopping)
                return;
            var before = GC.GetAllocatedBytesForCurrentThread();
            if (Take(long.MaxValue, out var mine))
            {
                if (_hold)
                    Hold();
                Search(ref mine);
                Interlocked.Increment(ref _searchedByWorkers);
                using (Locked())
                    Keep(mine);
            }
#if LOUM_NAMES
            else if (TakeCheck() is { } check)
            {
                Run(check); // decision 430: a dev build's, when nothing waits to be searched
                continue; // its bytes are a check's, not a tick's: never counted as the sim's (decision 188)
            }
#endif
            Interlocked.Add(ref _workerBytes, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }

    // A test's (HoldWorkers): this worker kept from the search it took until a delivery waits for the workers, or
    // they stop. It looks again every millisecond or so, spinning first: no event, whose first wait would make its
    // lock in some search's count.
    private void Hold()
    {
        var spinner = new SpinWait();
        while (!_waited && !_stopping)
            spinner.SpinOnce();
    }

    // The first request waiting for a search and due by `due`, marked as begun: false when there's none.
    private bool Take(long due, out Request taken)
    {
        using (Locked())
        {
            while (_next < _count && _requests[_next].State != Waiting)
                _next++;
            for (var i = _next; i < _count; i++)
            {
                ref var request = ref _requests[i];
                if (request.State != Waiting || request.Due > due)
                    continue;
                request.State = Started;
                taken = request;
                return true;
            }
        }
        taken = default;
        return false;
    }

    // The search itself, outside the lock. What it throws is kept with the request, for the tick it's due: a worker
    // has no one to tell, and the tick a sim faults on mustn't hang on which thread searched.
    private void Search(ref Request request)
    {
        try
        {
            request.Count = request.Map.WayOn(request.Kind, request.From, request.Goal, request.Next);
        }
        catch (Exception error)
        {
            request.Error = error;
            Interlocked.Increment(ref _failed);
        }
    }

    // `searched`'s answer written to its request, found again by its sequence: the requests move down when a tick's
    // are delivered, and stay in the order asked. Under the lock.
    private void Keep(in Request searched)
    {
        int low = 0,
            high = _count - 1;
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            ref var request = ref _requests[middle];
            if (request.Sequence == searched.Sequence)
            {
                request.Next = searched.Next;
                request.Count = searched.Count;
                request.Error = searched.Error;
                request.State = Done;
                return;
            }
            if (request.Sequence < searched.Sequence)
                low = middle + 1;
            else
                high = middle - 1;
        }
    }

    // True when a worker is still searching a request due by `due`, looked for from `first` on, which moves up to
    // the one found. Nothing before it is one, and nothing there becomes one while a delivery waits: this thread
    // took every request due by now that was waiting, only it asks, and only it moves the requests.
    private bool AnyStarted(long due, ref int first)
    {
        using (Locked())
        {
            for (; first < _count; first++)
            {
                if (_requests[first].State == Started && _requests[first].Due <= due)
                    return true;
            }
        }
        return false;
    }

    // The requests due on `due` moved to this tick's answers, those due before it dropped, the others moved down in
    // the order asked. Under the lock, once no thread is on a request due by now: none goes under a worker.
    private void Gather(long due)
    {
        var kept = 0;
        var next = -1;
        for (var i = 0; i < _count; i++)
        {
            if (_requests[i].Due > due)
            {
                if (next < 0 && i >= _next)
                    next = kept;
                _requests[kept++] = _requests[i];
                continue;
            }
            if (_requests[i].Due < due)
                continue;
            if (_dueCount == _due.Length)
                Array.Resize(ref _due, _due.Length * 2);
            _due[_dueCount++] = _requests[i];
        }
        Array.Clear(_requests, kept, _count - kept); // no map kept past its request
        _count = kept;
        _next = next < 0 ? kept : next;
    }
}

/// <summary>
/// An edit of a map under way (<see cref="PathSearches.Editing"/>), in bands: no search runs until it's disposed, which
/// asks again, once, every request of the map not yet delivered (decision 450).
/// </summary>
public readonly ref struct MapEditing
{
    private readonly PathSearches? _searches; // null for `default`, which edits nothing
    private readonly Map _map;
    private readonly long _number;

    internal MapEditing(PathSearches searches, Map map, long number)
    {
        _searches = searches;
        _map = map;
        _number = number;
    }

    /// <summary>A band of the edit, as <see cref="PathSearches.Edit(Map, int, int, int, int, ReadOnlySpan{byte})"/> takes it.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The rectangle isn't whole on the map, or the costs aren't one a tile of it and kind.</exception>
    /// <exception cref="InsufficientMemoryException">The memory can't be had: the map then answers no route.</exception>
    /// <exception cref="InvalidOperationException">The edit has ended, or this is no edit's, a <c>default</c>.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    [ChangesSim]
    public void Edit(int left, int top, int width, int height, ReadOnlySpan<byte> costs) =>
        Edit(left, top, width, height, costs, [], []);

    /// <summary>
    /// A band of the edit, as <see cref="Edit(int, int, int, int, ReadOnlySpan{byte})"/>, with what stands on it (m5b,
    /// decision 457): <paramref name="masks"/>, the band's tiles' masks row by row, or none for none masked, and
    /// <paramref name="objects"/>, the map objects standing in it, by their points, which replace those there. The
    /// band covers every tile whose mask changes.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">As the other's, or the masks aren't none or one a tile with no bit past the sub-tiles squared, or an object stands outside the band or is of no kind of the map's ground.</exception>
    /// <exception cref="InsufficientMemoryException">The memory can't be had: the map then answers no route.</exception>
    /// <exception cref="InvalidOperationException">The edit has ended, or this is no edit's, a <c>default</c>.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    [ChangesSim]
    public void Edit(
        int left,
        int top,
        int width,
        int height,
        ReadOnlySpan<byte> costs,
        ReadOnlySpan<ulong> masks,
        ReadOnlySpan<MapObject> objects
    )
    {
        if (_searches is null)
            throw new InvalidOperationException("No edit: begin one with PathSearches.Editing.");
        _searches.EditBand(_map, _number, left, top, width, height, costs, masks, objects);
    }

    /// <summary>Ends the edit: what was asked of the map is asked again of it as edited. Once; a copy ended does nothing.</summary>
    public void Dispose() => _searches?.EndEdit(_map, _number);
}
