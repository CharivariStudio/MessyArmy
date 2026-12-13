using System.Collections.Concurrent;

namespace Loum.Presentation;

/// <summary>
/// An editor tool's writes into the game's data, run off the editor's thread one at a time, in the order they came:
/// the last one added is the one the data keeps, and two never run at once. While any is waiting or running, it holds
/// the lock a build's bake waits for (<see cref="WriteLock"/>), so a build started meanwhile waits for them before it
/// reads the data, at most <see cref="WriteLock.MostWait"/>.
/// Use it from one thread, the editor's: add the writes, poll <see cref="Finished"/> for what they said and say it
/// there, and <see cref="Drain"/> it before what mustn't run beside them. Godot's kit writes a scene's footprint
/// through it when the scene is saved.
/// </summary>
/// <remarks>
/// Decisions 443 and 448. Each write runs on one thread-pool task at a time. The lock (<see cref="WriteLock.Hold"/>) is
/// taken on the adding thread as the first is added, so a build started straight after waits, and let go of on the
/// writes' thread once the last one is done, as the editor's thread may then be blocked in that build.
/// </remarks>
/// <param name="lockPath">
/// The lock file: the project's <see cref="WriteLock.LockFile"/>, made absolute; null for no lock.
/// </param>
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

    /// <summary>
    /// Whether a write is waiting, running, or finished and not taken yet: while it's true, keep polling
    /// <see cref="Finished"/>.
    /// </summary>
    public bool Busy
    {
        get
        {
            lock (_gate)
                return _worker is not null || !_finished.IsEmpty;
        }
    }

    /// <summary>
    /// Adds <paramref name="write"/> after the others, started at once when none runs, the lock taken first. It runs on
    /// the writes' thread, so it calls no engine API: read what it needs from the engine before adding it. When the
    /// lock can't be taken, the writes go on unheld, and a warning, counted done, comes among the finished before them.
    /// Taking the lock may block the calling thread for about a fifth of a second at most, while a bake looks at it.
    /// </summary>
    /// <param name="write">
    /// The write: it returns whether it was done and the lines to say of it. An exception it throws is said as its one
    /// line, the write counted failed, and the writes after it still run.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="write"/> is null.</exception>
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

    /// <summary>
    /// What the writes finished since last asked said, each whether it was done and its lines, in the order they came;
    /// empty when none has. Poll it from the editor's thread, on each frame or a timer, while <see cref="Busy"/>.
    /// </summary>
    public List<(bool Done, IReadOnlyList<string> Lines)> Finished()
    {
        var finished = new List<(bool Done, IReadOnlyList<string> Lines)>();
        while (_finished.TryDequeue(out var said))
            finished.Add(said);
        return finished;
    }

    /// <summary>
    /// Waits for every write, the calling thread blocked until the last one finishes, and gives what each said that
    /// wasn't taken yet, in the order they came. Call it before what mustn't run beside them: a tool writing the same
    /// data, the plugin disabled or its code unloaded.
    /// </summary>
    /// <remarks>A worker not started yet may run on the calling thread, as a task waited for does.</remarks>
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
