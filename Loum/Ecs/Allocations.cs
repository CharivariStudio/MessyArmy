using Loum.Interop;

namespace Loum.Ecs;

/// <summary>
/// Allocation counters, for tests and benchmarks that check a tick allocates nothing (decisions 49
/// and 51): read them before and after the work, and compare. The sim itself never reads them.
/// </summary>
internal static unsafe class Allocations
{
    /// <summary>Bytes the GC has handed this thread so far.</summary>
    public static long ManagedBytes => GC.GetAllocatedBytesForCurrentThread();

    /// <summary>Allocations Flecs has made in this process so far, every world together.</summary>
    public static long Flecs
    {
        get
        {
            LoumNative.EnsureCompatible();
            long count;
            Status.Check(Native.loum_ecs_allocations(&count), "Reading Flecs' allocation count");
            return count;
        }
    }

    /// <summary>Allocations loum_native's own C++ has made so far: every operator new, its standard library's too.</summary>
    public static long OwnNative
    {
        get
        {
            LoumNative.EnsureCompatible();
            long count;
            Status.Check(Native.loum_native_allocations(&count), "Reading loum_native's allocation count");
            return count;
        }
    }
}
