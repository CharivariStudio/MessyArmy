using Loum.Interop;

namespace Loum.Ecs;

/// <summary>
/// Allocation counters, for tests and benchmarks that check a tick allocates nothing (decisions 49
/// and 51): read them before and after the work, and compare. The sim never uses them: it only makes a thread's
/// count before that thread ticks (decision 482).
/// </summary>
internal static class Allocations
{
    // S1: diagnostics, not sim state: tests and benchmarks compare two readings, the sim never uses it.
    [ThreadStatic]
    private static long _workerBytes; // what Loum's workers allocated for this thread's passes (decision 188)

    /// <summary>
    /// Bytes the GC has handed this thread so far, plus what Loum's workers allocated while running
    /// the passes this thread split (decision 188): a split pass's allocations are seen whichever
    /// thread made them, and no other thread's are.
    /// </summary>
    /// <remarks>
    /// The thread's own count is read last (#235): a thread's first access to <c>_workerBytes</c> can make the
    /// thread's storage for it, a managed <c>sbyte[8]</c> of 32 bytes (when .NET doesn't inline the type's thread
    /// statics, which hangs on how many types took a thread-static slot before it, so on the order a process ran its
    /// code in), and a first reading taken before it would count those bytes as the work's.
    /// </remarks>
    public static long ManagedBytes
    {
        get
        {
            var workerBytes = _workerBytes; // first: its storage made, if this thread has none yet
            return GC.GetAllocatedBytesForCurrentThread() + workerBytes;
        }
    }

    /// <summary>
    /// Makes this thread's storage for its count of the workers' bytes now, which its first access makes otherwise
    /// (#235): called on a thread before it ticks (decision 482).
    /// </summary>
    public static void PrepareThread() => _ = Volatile.Read(ref _workerBytes); // a volatile read: never left out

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
