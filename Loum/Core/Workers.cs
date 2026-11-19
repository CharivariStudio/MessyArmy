using System.Runtime.ExceptionServices;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>A pass's work on one part of a chunk, as a split pass hands it to each worker (decision 183).</summary>
internal interface IPartJob
{
    /// <summary>
    /// Works on <paramref name="part"/>'s rows, as worker <paramref name="worker"/> (0 is the sim's
    /// thread). <paramref name="tag"/> says which of the pass's queries the part comes from. Reads
    /// and writes the part's rows and the worker's own buffers only: never Flecs, never another
    /// worker's rows.
    /// </summary>
    void Run(Query.Chunk part, int tag, int worker);
}

/// <summary>
/// Loum's worker pool (decisions 182, 183, 185, 187 and 188): a fixed set of threads, made with
/// the sim, that splits a pass's rows. The sim's thread gathers the pass's chunks, cuts their rows
/// into one contiguous range per worker in chunk order, runs the first range itself while the
/// others run theirs, and waits at a barrier. A pass uses <c>min(threads, rows / M)</c> workers,
/// so a small one stays on the sim's thread and wakes nobody. Only the sim's thread calls Flecs
/// (decision 59): the workers read and write spans of the chunks it gathered. What a worker
/// throws comes out of <c>Run</c>, on the sim's thread, once every worker is done.
/// </summary>
/// <remarks>
/// The one place Loum makes threads (rule D4 keeps them out of every other file of the sim).
/// Each thread starts the first time a pass needs it, so a sim whose passes never split makes
/// none; a started thread lives until <see cref="Dispose"/>, which its owner must call. The
/// first pass that splits allocates: the threads it starts. No later pass does: a handover is a
/// <see cref="Wakes"/>, which spins a little and then sleeps on the OS's semaphore, never on a
/// monitor, which on .NET 11 allocates the first time a thread sleeps to enter it, at a moment no
/// warm-up bounds (#191), as a <c>CountdownEvent</c>'s lock once did inside some later tick.
/// </remarks>
internal sealed class Workers : IDisposable
{
    /// <summary>M: the fewest rows a worker gets before another one is woken (decision 187).</summary>
    internal const int DefaultRowsPerWorker = 2_048;

    private readonly int _rowsPerWorker;
    private readonly Thread?[] _threads; // workers 1 and on, each made when first needed; the sim's thread is worker 0
    private readonly Wakes[] _start; // one per thread: woken when it has a range to run
    private readonly Wakes _done = new(); // woken once by each worker done with its range
    private readonly Exception?[] _errors; // what each worker threw during the pass
    private readonly long[] _allocated; // what each worker allocated during the pass (decision 188)

    // The pass running: set by the sim's thread before it releases the workers, read by them after.
    private ChunkSet? _set;
    private IPartJob? _job;
    private int _used;
    private bool _running; // a pass is between its dispatch and its barrier
    private volatile bool _stopping;

    /// <summary>A pool of <paramref name="threads"/>, none started yet: each starts when a pass first needs it.</summary>
    /// <param name="threads">Threads in all, the sim's among them: 1 runs every pass on the sim's thread.</param>
    /// <param name="rowsPerWorker">M: the fewest rows a worker gets.</param>
    public Workers(int threads, int rowsPerWorker = DefaultRowsPerWorker)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(threads, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(rowsPerWorker, 1);
        _rowsPerWorker = rowsPerWorker;
        _errors = new Exception?[threads];
        _allocated = new long[threads];
        _start = new Wakes[threads - 1];
        _threads = new Thread?[threads - 1];
        for (var t = 0; t < _start.Length; t++)
            _start[t] = new Wakes();
    }

    /// <summary>The default number of threads (decision 187): half the cores, 2 to 4, the sim's among them.</summary>
    public static int DefaultThreads => Math.Clamp(Environment.ProcessorCount / 2, 2, 4);

    /// <summary>Threads in all, the sim's among them.</summary>
    public int Count => _threads.Length + 1;

    /// <summary>M: the fewest rows a worker gets, as made: a test loads a sim split as the one it was saved from.</summary>
    internal int RowsPerWorker => _rowsPerWorker;

    /// <summary>The passes split over more than one worker so far: for tests that check a split happened.</summary>
    internal long SplitPasses { get; private set; }

    /// <summary>The threads started so far, the sim's not counted: for tests of the lazy start.</summary>
    internal int Started => _threads.AsValueEnumerable().Count(static t => t is not null);

    /// <summary>
    /// Gathers <paramref name="query"/>'s chunks into <paramref name="set"/>, runs
    /// <paramref name="job"/> on every row, split over the workers, and ends the loop.
    /// </summary>
    public void Run(Query query, int tag, ChunkSet set, IPartJob job)
    {
        Refuse(); // before Add: a nested pass would add to the running one's set
        try
        {
            set.Add(query, tag);
            Run(set, job);
        }
        finally
        {
            set.Clear();
        }
    }

    /// <summary>
    /// Runs <paramref name="job"/> on every row of <paramref name="queries"/>, split over the
    /// workers, each part tagged with its query's index: as many queries per dispatch as the
    /// world has loop slots free, so one barrier for most passes and no limit on their number
    /// (decision 189). The queries are of one world.
    /// </summary>
    public void Run(ReadOnlySpan<Query> queries, ChunkSet set, IPartJob job)
    {
        Refuse(); // before Add: a nested pass would add to the running one's set
        for (var next = 0; next < queries.Length; )
        {
            // At least one: with no slot free, Add says why.
            var group = Math.Clamp(queries[next].World.FreeLoops, 1, queries.Length - next);
            try
            {
                for (var q = next; q < next + group; q++)
                    set.Add(queries[q], q);
                Run(set, job);
            }
            finally
            {
                set.Clear();
            }

            next += group;
        }
    }

    /// <summary>Runs <paramref name="job"/> on every row <paramref name="set"/> keeps, split over the workers; back once all are done.</summary>
    /// <exception cref="ObjectDisposedException">The pool is disposed.</exception>
    /// <exception cref="InvalidOperationException">A pass is running: a job can't dispatch another.</exception>
    public void Run(ChunkSet set, IPartJob job)
    {
        Refuse();
        var used = (int)Math.Clamp(set.Rows / _rowsPerWorker, 1, Count);
        for (var w = 1; w < used; w++)
            StartThread(w); // may throw: no worker released yet, nothing to undo
        _running = true;
        _set = set;
        _job = job;
        _used = used;
        try
        {
            if (used > 1)
            {
                SplitPasses++;
                for (var w = 1; w < used; w++)
                    _start[w - 1].Wake();
            }

            try
            {
                Share(0);
            }
            catch (Exception error)
            {
                _errors[0] = error;
            }

            if (used > 1)
            {
                for (var w = 1; w < used; w++)
                    _done.Wait(); // the others still read the set: never return before them
                var allocated = 0L;
                for (var w = 1; w < used; w++)
                    allocated += _allocated[w];
                Allocations.AddWorkerBytes(allocated); // counted as this thread's (decision 188)
            }
        }
        finally
        {
            _set = null;
            _job = null;
            _running = false;
        }

        for (var w = 0; w < used; w++)
        {
            var error = _errors[w];
            if (error is null)
                continue;
            Array.Clear(_errors);
            ExceptionDispatchInfo.Throw(error); // the first worker's, by rows: the same on every run
        }
    }

    /// <summary>Stops the threads. Between passes only: refused during one, as a query's loop refuses its Dispose.</summary>
    /// <exception cref="InvalidOperationException">A pass is running.</exception>
    public void Dispose()
    {
        if (_stopping)
            return;
        if (_running)
        {
            throw new InvalidOperationException(
                "The pool can't be disposed during a pass: dispose it after Run returns."
            );
        }
        _stopping = true;
        for (var t = 0; t < _threads.Length; t++)
        {
            if (_threads[t] is not { } thread)
                continue; // never needed: nothing waits on its wakes
            _start[t].Wake();
            thread.Join();
        }
        foreach (var start in _start)
            start.Dispose();
        _done.Dispose();
    }

    // Throws if the pool is disposed or a pass runs: a job can't dispatch another.
    private void Refuse()
    {
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (_running)
        {
            throw new InvalidOperationException(
                "A pass is running on this pool: a job can't dispatch another, its workers read the first's set."
            );
        }
    }

    // Worker `worker`'s thread, made and started the first time a pass needs it.
    private void StartThread(int worker)
    {
        if (_threads[worker - 1] is not null)
            return;
        var thread = new Thread(Loop) { IsBackground = true, Name = $"Loum worker {worker}" };
        thread.Start(worker);
        _threads[worker - 1] = thread;
    }

    // A worker's thread: waits for a range, runs it, counts what it allocated, signals.
    private void Loop(object? state)
    {
        var worker = (int)state!; // !: Start always passes the worker's index
        Tracy.NameThread($"Loum worker {worker}"); // decision 369: named in Tracy, in the Profile build
        Wakes.Prepare(); // its first wait's bytes now, not whenever it first sleeps
        var start = _start[worker - 1];
        while (true)
        {
            start.Wait();
            if (_stopping)
                return;
            var before = GC.GetAllocatedBytesForCurrentThread();
            try
            {
                Share(worker);
            }
            catch (Exception error)
            {
                _errors[worker] = error;
            }

            _allocated[worker] = GC.GetAllocatedBytesForCurrentThread() - before; // decision 188
            _done.Wake();
        }
    }

    // Worker `worker`'s range: rows rows × w / used to rows × (w + 1) / used, each chunk it
    // crosses handed to the job as one part.
    private void Share(int worker)
    {
        var set = _set!; // !: set before any worker is released
        var job = _job!; // !: the same
        Tracy.BeginOwner(job.GetType()); // decision 369: each worker's share its own zone, named by the pass
        try
        {
            ShareOf(set, job, worker);
        }
        finally
        {
            Tracy.EndOwner();
        }
    }

    private void ShareOf(ChunkSet set, IPartJob job, int worker)
    {
        var rows = set.Rows;
        var from = rows * worker / _used;
        var to = rows * (worker + 1) / _used;
        if (from == to)
            return;
        for (var index = set.ChunkAt(from); index < set.Count && set.FirstRow(index) < to; index++)
        {
            var first = set.FirstRow(index);
            var start = (int)(Math.Max(from, first) - first);
            var end = (int)(Math.Min(to, set.FirstRow(index + 1)) - first);
            if (end > start)
                job.Run(set.Part(index, start, end - start), set.Tag(index), worker);
        }
    }
}
