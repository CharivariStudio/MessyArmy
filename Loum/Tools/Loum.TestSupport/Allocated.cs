using Loum.Ecs;

namespace Loum.TestSupport;

/// <summary>
/// What a piece of a game's per-tick work allocates, managed, in Flecs and in loum_native's own C++ (C# rule X5,
/// decisions 49 and 51), for a game's tests as Loum's own allocation guard checks Loum's. The native counts are
/// process-wide, so a test reading them runs alone.
/// </summary>
public static class Allocated
{
    /// <summary>
    /// Runs <paramref name="work"/> once to warm up (the JIT, Flecs' first table moves), then <paramref name="times"/>
    /// times between two readings of the three counters: what those runs allocated, all three 0 when nothing.
    /// </summary>
    public static (long ManagedBytes, long Flecs, long OwnNative) By(Action work, int times = 1_000)
    {
        ArgumentNullException.ThrowIfNull(work);
        GC.Collect();
        GC.WaitForPendingFinalizers(); // an undisposed world's finalizer frees it through Flecs: not in the window
        work();
        _ = (Allocations.Flecs, Allocations.OwnNative); // binding the counters' own native calls
        Quiesce();
        var flecs = Allocations.Flecs;
        var own = Allocations.OwnNative;
        var managed = Allocations.ManagedBytes;
        for (var i = 0; i < times; i++)
            work();
        var managedBytes = Allocations.ManagedBytes - managed;
        return (managedBytes, Allocations.Flecs - flecs, Allocations.OwnNative - own); // the native counts last
    }

    /// <summary>
    /// As <see cref="By"/>, for a piece of work cut into <paramref name="steps"/> run in turn: what each step allocated
    /// over the <paramref name="times"/> runs, in the order given, the three counters read around each step of each
    /// run. A rare allocation (#235), one made once at a moment no warm-up bounds, comes in one run only, so it is
    /// placed in the runs that count, not in runs again after a failure, which wouldn't meet it.
    /// </summary>
    public static (long ManagedBytes, long Flecs, long OwnNative)[] ByStep(int times, params ReadOnlySpan<Action> steps)
    {
        foreach (var step in steps)
            ArgumentNullException.ThrowIfNull(step, nameof(steps));
        var allocated = new (long ManagedBytes, long Flecs, long OwnNative)[steps.Length];
        GC.Collect();
        GC.WaitForPendingFinalizers(); // as By
        foreach (var step in steps)
            step();
        _ = (Allocations.Flecs, Allocations.OwnNative); // as By
        Quiesce(); // as By
        for (var i = 0; i < times; i++)
        {
            for (var s = 0; s < steps.Length; s++)
            {
                var flecs = Allocations.Flecs;
                var own = Allocations.OwnNative;
                var managed = Allocations.ManagedBytes; // the managed count nearest the step, as By
                steps[s]();
                allocated[s].ManagedBytes += Allocations.ManagedBytes - managed;
                allocated[s].Flecs += Allocations.Flecs - flecs;
                allocated[s].OwnNative += Allocations.OwnNative - own;
            }
        }
        return allocated;
    }

    /// <summary>
    /// The three counters now, after a blocking GC as <see cref="By"/> takes before its first reading: this thread's
    /// managed bytes, Flecs' and loum_native's allocations. Two readings tell what the work between them allocated,
    /// for a test whose work runs on several threads, each counted on its own (a session's worker's through
    /// <see cref="SimWorkerKit.WorkerAllocated"/>).
    /// </summary>
    public static (long ManagedBytes, long Flecs, long OwnNative) Now()
    {
        _ = (Allocations.Flecs, Allocations.OwnNative); // binding the counters' own native calls, as By
        Quiesce();
        var (flecs, own) = (Allocations.Flecs, Allocations.OwnNative);
        return (Allocations.ManagedBytes, flecs, own); // the managed count last: the native reads allocate nothing
    }

    // A blocking GC between the warm-up and the first reading (#202, decision 485). The end of a background GC's mark
    // phase voids every thread's allocation context without taking its unused part off the thread's count, as a
    // blocking GC does (.NET's own accounting, a runtime report drafted on #202): a thread that took a context while a
    // background GC was marking, as the warm-up may, reads up to about 8 KB more when that mark ends, with nothing
    // allocated. A blocking GC waits out a background one under way and leaves every thread, the workers' too, with no
    // context, credited: work that allocates nothing then takes none, so no background GC's end can count one in the
    // window.
    private static void Quiesce()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers(); // as before the warm-up: a finalizer's frees not in the window
    }
}
