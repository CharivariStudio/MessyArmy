using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// A count of wakes that Loum's own threads wait on (#191): what a <c>SemaphoreSlim</c> was to the worker pool's
/// handovers and the path workers' requests, the same counting, without a monitor. A <c>SemaphoreSlim</c> enters its
/// monitor on every wait and release, and .NET 11's monitor is managed code that makes its parts the first time a
/// thread has to sleep to enter it: the object's <c>Lock</c> (40 bytes) and the lock's wait event (120: an
/// <c>AutoResetEvent</c>, its <c>WaitableObject</c> and its <c>SafeWaitHandle</c>), once a lock, or twice when two
/// threads race to make them, at a moment no warm-up bounds, so in some tick (decision 49). A waiter here spins first,
/// as long as <c>SemaphoreSlim</c> does, then sleeps on the OS's semaphore, which allocates nothing once its thread
/// has waited on one.
/// </summary>
/// <remarks>
/// <c>_count</c> is the wakes given and not yet taken, less the threads asleep or about to sleep on the OS's
/// semaphore: below 0, that many wait there, and wakes that find it so release as many of them as they are, the rest
/// staying in the count. The OS's count is only ever what the sleepers are owed, so a wake given before its sleeper
/// reaches the OS's wait is kept for it there, and none is lost. A timed wait that gives up leaves the sleepers, or,
/// when a wake was owed to it meanwhile, takes that wake. Makes no thread (rule D4 holds): <c>Workers.cs</c> and
/// <c>PathSearches.cs</c> wait on one, and so does a session's worker (<c>Loum.Presentation.SimWorker</c>, decision
/// 517, #402), for its orders or its next tick's time.
/// </remarks>
internal sealed class Wakes : IDisposable
{
    // What SemaphoreSlim spins before it sleeps: SpinWait's spins before a wait, 35 (1 on a single processor), four
    // times. A handover inside a tick, a pass's start or its barrier, mostly comes within it: a thread sleeps between
    // ticks or in a long pass.
    private static readonly int Spins = (Environment.ProcessorCount == 1 ? 1 : 35) * 4;

    // Never released: a wait on it takes no one's wake, so any thread may wait on it once to make its wait state.
    private static readonly Semaphore Unreleased = new(0, 1);

    private readonly Semaphore _sleepers = new(0, int.MaxValue);
    private int _count;

    /// <summary>
    /// No wake yet. Prepares the making thread (<see cref="Prepare"/>): the sim's thread makes the pool and the
    /// searches.
    /// </summary>
    public Wakes() => Prepare();

    /// <summary>
    /// Makes the calling thread's wait state now, which its first OS wait or sleep makes otherwise, once a thread, at a
    /// moment nothing bounds (#191): 192 bytes on .NET 11 at a fresh thread's first <c>WaitOne(0)</c>, <c>Sleep(0)</c>
    /// or blocking wait, measured in Loum.Tests with tiered compilation on and off (#189; none on .NET 10 there). On
    /// .NET 11 <c>Thread.Sleep</c> and waits are managed code, so a spin's <c>Sleep(0)</c> and a spin lock's back-off
    /// make it too. It waits, without sleeping, on a semaphore no one releases, so it takes no thread's wake.
    /// Each of Loum's threads calls it as it starts, and a <see cref="Wakes"/>' constructor on the thread that makes
    /// it: a worker would otherwise first sleep in its own wait, or in a spin lock's back-off inside a search a tick
    /// counts. It makes the thread's count of the workers' bytes too (<see cref="Allocations.PrepareThread"/>, #235),
    /// which a tick's split pass or delivery adds to: so <see cref="Sim.MoveToCurrentThread"/> calls it on the thread
    /// it moves the sim to (decision 482).
    /// </summary>
    public static void Prepare()
    {
        _ = Unreleased.WaitOne(0);
        Allocations.PrepareThread();
    }

    /// <summary>
    /// Gives <paramref name="count"/> wakes: as many waiting threads go on, or the next ones to wait don't sleep.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is less than 1.</exception>
    public void Wake(int count = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        var before = Interlocked.Add(ref _count, count) - count;
        if (before < 0)
            _sleepers.Release(Math.Min(count, -before)); // only what the sleepers are owed: the rest stays in the count
    }

    /// <summary>Takes a wake: at once when one is there, else once one is given.</summary>
    public void Wait()
    {
        var spinner = new SpinWait();
        while (spinner.Count < Spins)
        {
            var count = Volatile.Read(ref _count);
            if (count > 0 && Interlocked.CompareExchange(ref _count, count - 1, count) == count)
                return;
            spinner.SpinOnce(sleep1Threshold: -1); // as SemaphoreSlim: Yield and Sleep(0), never Sleep(1)
        }
        if (Interlocked.Decrement(ref _count) < 0)
            _sleepers.WaitOne(); // a wake given meanwhile is already in the OS's count
    }

    /// <summary>
    /// Takes a wake as <see cref="Wait()"/> does, or gives up once <paramref name="milliseconds"/> have passed with none
    /// given: <see cref="Timeout.Infinite"/> waits as long as it takes.
    /// </summary>
    /// <returns>True when it took a wake, false when it gave up.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="milliseconds"/> is below -1.</exception>
    public bool Wait(int milliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(milliseconds, Timeout.Infinite);
        if (milliseconds == Timeout.Infinite)
        {
            Wait();
            return true;
        }
        var spinner = new SpinWait();
        while (spinner.Count < Spins)
        {
            var count = Volatile.Read(ref _count);
            if (count > 0 && Interlocked.CompareExchange(ref _count, count - 1, count) == count)
                return true;
            spinner.SpinOnce(sleep1Threshold: -1);
        }
        if (Interlocked.Decrement(ref _count) >= 0 || _sleepers.WaitOne(milliseconds))
            return true;
        // Given up: this thread leaves the sleepers not yet owed a wake. When none is left, a wake given meanwhile was
        // owed to every sleeper, this one among them, its release in the OS's count or about to be: it's taken.
        while (true)
        {
            var count = Volatile.Read(ref _count);
            if (count >= 0)
            {
                _sleepers.WaitOne();
                return true;
            }
            if (Interlocked.CompareExchange(ref _count, count + 1, count) == count)
                return false;
        }
    }

    /// <summary>Frees the OS's semaphore: once no thread waits, its owner's threads joined.</summary>
    public void Dispose() => _sleepers.Dispose();
}
