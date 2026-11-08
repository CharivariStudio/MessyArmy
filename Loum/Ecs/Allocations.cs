using Loum.Interop;

namespace Loum.Ecs;

/// <summary>
/// Allocation counters, for tests and benchmarks that check a tick allocates nothing (decisions 49
/// and 51): read them before and after the work, and compare. The sim itself never reads them.
/// </summary>
internal static class Allocations
{
    // S1: diagnostics, not sim state: tests and benchmarks compare two readings, the sim never reads it.
    [ThreadStatic]
    private static long _workerBytes; // what Loum's workers allocated for this thread's passes (decision 188)

    /// <summary>
    /// Bytes the GC has handed this thread so far, plus what Loum's workers allocated while running
    /// the passes this thread split (decision 188): a split pass's allocations are seen whichever
    /// thread made them, and no other thread's are.
    /// </summary>
    public static long ManagedBytes => GC.GetAllocatedBytesForCurrentThread() + _workerBytes;

    /// <summary>The workers' allocations during a pass this thread split, added by the pool after its barrier.</summary>
    public static void AddWorkerBytes(long bytes) => _workerBytes += bytes;

    /// <summary>Allocations Flecs has made in this process so far, every world together.</summary>
    public static long Flecs
    {
        get
        {
            LoumNative.EnsureCompatible();
            Status.Check(Native.loum_ecs_allocations(out var count), "Reading Flecs' allocation count");
            return count;
        }
    }

    /// <summary>
    /// Allocations loum_native's own C++ has made so far: every operator new, its standard library's
    /// too, and what Blosc2, zstd and lz4 ask of the C library (decision 385).
    /// </summary>
    public static long OwnNative
    {
        get
        {
            LoumNative.EnsureCompatible();
            Status.Check(Native.loum_native_allocations(out var count), "Reading loum_native's allocation count");
            return count;
        }
    }
}
