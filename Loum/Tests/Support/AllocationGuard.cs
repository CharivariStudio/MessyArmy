using Loum.Ecs;

namespace Loum.Tests.Support;

/// <summary>
/// Checks that a piece of per-tick work allocates nothing, managed or in Flecs (C# rule X5, C++
/// rule A1, decision 49): it runs once to warm up (the JIT, Flecs' first table moves), then many
/// times between two readings of both counters. loum_native's own C++ isn't counted: Flecs is. Flecs counts for the whole process, so a test using it
/// belongs to the <see cref="AllocationGuardCollection"/>, which runs alone.
/// </summary>
internal static class AllocationGuard
{
    /// <summary>
    /// Runs <paramref name="work"/> once, then <paramref name="times"/> times between the readings;
    /// fails (xunit's <c>TrueException</c>) if either counter moved, saying by how much.
    /// </summary>
    internal static void AssertNone(Action work, int times = 1_000)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();   // an undisposed world's finalizer frees it through Flecs: not in the window
        work();   // warm-up: first calls may allocate once (JIT, caches)
        _ = Allocations.NativeCount;   // so does binding the counter's own native call
        var native = Allocations.NativeCount;
        var managed = Allocations.ManagedBytes;

        for (var i = 0; i < times; i++) work();

        var managedBytes = Allocations.ManagedBytes - managed;
        var nativeCalls = Allocations.NativeCount - native;   // read last: reading it allocates nothing native
        Assert.True(managedBytes == 0 && nativeCalls == 0,
            $"{times} runs allocated {managedBytes} managed bytes and made {nativeCalls} native allocations; expected none.");
    }
}

/// <summary>Tests that read the process-wide native count: xunit runs them after the others, alone.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AllocationGuardCollection
{
    /// <summary>The name to give <c>[Collection]</c>.</summary>
    public const string Name = "Allocation guards";
}
