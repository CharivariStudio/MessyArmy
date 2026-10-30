using Loum.Interop;

namespace Loum.Ecs;

/// <summary>
/// Allocation counters, for tests and benchmarks that check a tick allocates nothing (decision 49):
/// read them before and after the work, and compare. The sim itself never reads them.
/// </summary>
internal static unsafe class Allocations
{
    /// <summary>Bytes the GC has handed this thread so far.</summary>
    public static long ManagedBytes => GC.GetAllocatedBytesForCurrentThread();

    /// <summary>Allocations Flecs has made in this process so far, every world together.</summary>
    public static long NativeCount
    {
        get
        {
            LoumNative.EnsureCompatible();
            long count;
            Status.Check(Native.loum_ecs_allocations(&count), "Reading the native allocation count");
            return count;
        }
    }
}
