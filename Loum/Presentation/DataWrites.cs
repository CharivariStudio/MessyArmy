using System.Collections.Concurrent;

namespace Loum.Presentation;

/// <summary>
/// An editor's writes into the data, in turn, off its thread (decisions 443 and 448): each write, read on the editor's
/// thread when it's added, runs on one thread-pool task at a time in the order they came, so the last one added is the
/// one the data keeps and two never run at once. While any is queued, the lock the bake waits for is held
/// (<see cref="WriteLock.Hold"/>): taken on the adding thread as the first is added, so a build started straight after
/// waits, and let go of on the writes' thread once the last one is done, as the editor's thread may then be blocked in
/// that build. Godot's kit runs a scene's footprint through it on save. Added to, polled and drained from one thread,
/// the editor's: what's finished is taken there (<see cref="Finished"/>), and said there.
/// </summary>
/// <param name="lockPath">The lock file's whole path; null for none.</param>
public sealed class DataWrites(string? lockPath)
{
    // Guards the queue, the worker and the lock between the adding thread and the writes'.
    private readonly Lock _gate = new();

    // The writes not started yet, in the order they came.
    private readonly Queue<Func<(bool Done, IReadOnlyList<string> Lines)>> _waiting = new();

    // What the writes said, not taken yet, in the order they finished, which is the order they came.
    private readonly ConcurrentQueue<(bool Done, IReadOnlyList<string> Lines)> _finished = new();

    // The task running the queue, while there is one; null once it's empty.
    private Task? _worker;

    // The lock held while the queue has writes; null otherwise, or when it couldn't be taken.
    private FileStream? _held;

    /// <summary>
    /// A test's hand on the moment the worker has found the queue empty and let go of everything, on its thread, before
    /// it ends: where an add from another thread lands as the last write finishes.
    /// </summary>
    internal Action? Idled { get; set; }

    /// <summary>Whether a write is waiting, running, or finished and not taken yet.</summary>
    public bool Busy
    {
        get
        {
            lock (_gate)
                return _worker is not null || !_finished.IsEmpty;
        }
    }

    /// <summary>
    /// Adds <paramref name="write"/> after the others: what it does, its lines and false when it failed, run on the
    /// writes' thread, so it calls no engine API. Started at once when none runs, the lock taken first.
    /// </summary>
    public void Add(Func<(bool Done, IReadOnlyList<string> Lines)> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        lock (_gate)
        {
            _waiting.Enqueue(write);
            if (_worker is not null)
                return;
            if (lockPath is not null && (_held = WriteLock.Hold(lockPath)) is null)
            {
                _finished.Enqueue(
                    (
                        true,
                        [
                            $"warning: `{lockPath}` couldn't be locked, so a build meanwhile may bake the data before this is written",
                        ]
                    )
                );
            }
            _worker = Task.Run(Work);
        }
    }

    /// <summary>The writes finished since last asked, in the order they came; empty when none has.</summary>
    public List<(bool Done, IReadOnlyList<string> Lines)> Finished()
    {
        var finished = new List<(bool Done, IReadOnlyList<string> Lines)>();
        while (_finished.TryDequeue(out var said))
            finished.Add(said);
        return finished;
    }

    /// <summary>
    /// Every write waited for, the calling thread blocked until the last one finishes (a worker not started yet may
    /// run on it, as a task waited for does): what each said, in the order they came. Before what mustn't run beside
    /// them.
    /// </summary>
    public List<(bool Done, IReadOnlyList<string> Lines)> Drain()
    {
        while (true)
        {
            Task? worker;
            lock (_gate)
                worker = _worker;
            if (worker is null)
                return Finished();
            worker.Wait(); // Work never throws: a write's exception is said as its line
        }
    }

    // The queue run until it's empty. Found empty, the lock and the worker are let go of in the same hold of the gate,
    // so an add after it starts a worker of its own and an add before it is run by this one: none falls between.
    private void Work()
    {
        while (true)
        {
            Func<(bool Done, IReadOnlyList<string> Lines)>? next;
            lock (_gate)
            {
                if (!_waiting.TryDequeue(out next))
                {
                    var held = _held;
                    (_held, _worker) = (null, null);
                    Release(held);
                    break;
                }
            }
            try
            {
                _finished.Enqueue(next());
            }
            catch (Exception error) // a write that throws is said, and the ones after it still run
            {
                _finished.Enqueue((false, [error.Message]));
            }
        }
        Idled?.Invoke();
    }

    // The lock let go of: its file deleted as it closes, which a failure to delete leaves behind holding nothing.
    private static void Release(FileStream? held)
    {
        try
        {
            held?.Dispose();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
