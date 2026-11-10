namespace Loum.Tests.Support;

/// <summary>
/// Checks that a piece of per-tick work allocates nothing: managed, in Flecs, or in loum_native's
/// own C++ (C# rule X5, C++ rule A1, decisions 49 and 51). It runs once to warm up (the JIT,
/// Flecs' first table moves), then many times between two readings of the three counters. The
/// native counts are process-wide, so a test using it belongs to the
/// <see cref="AllocationGuardCollection"/>, which runs alone.
/// </summary>
internal static class AllocationGuard
{
    /// <summary>
    /// Runs <paramref name="work"/> once, then <paramref name="times"/> times between the readings;
    /// fails (xunit's <c>TrueException</c>) if any counter moved, saying which and by how much.
    /// </summary>
    internal static void AssertNone(Action work, int times = 1_000)
    {
        var (managedBytes, flecsCalls, ownCalls) = Loum.TestSupport.Allocated.By(work, times); // a game's tests' too
        Assert.True(
            managedBytes == 0 && flecsCalls == 0 && ownCalls == 0,
            $"{times} runs allocated {managedBytes} managed bytes, made {flecsCalls} Flecs allocations "
                + $"and {ownCalls} loum_native allocations; expected none."
        );
    }
}

/// <summary>Tests that read the process-wide native counts: xunit runs them after the others, alone.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AllocationGuardCollection
{
    /// <summary>The name to give <c>[Collection]</c>.</summary>
    public const string Name = "Allocation guards";
}
