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

    /// <summary>
    /// As <see cref="AssertNone(Action, int)"/>, for a piece of work cut into named <paramref name="steps"/> run in
    /// turn: a failure says which steps allocated and how much, each read in the runs that count (#235).
    /// </summary>
    internal static void AssertNone(int times, params ReadOnlySpan<(string Name, Action Work)> steps)
    {
        var works = new Action[steps.Length];
        for (var s = 0; s < steps.Length; s++)
            works[s] = steps[s].Work;
        var allocated = Loum.TestSupport.Allocated.ByStep(times, works);
        var failures = new List<string>();
        for (var s = 0; s < steps.Length; s++)
        {
            var (managedBytes, flecsCalls, ownCalls) = allocated[s];
            if (managedBytes != 0 || flecsCalls != 0 || ownCalls != 0)
            {
                failures.Add(
                    $"{steps[s].Name} (step {s + 1}) allocated {managedBytes} managed bytes, made {flecsCalls} Flecs "
                        + $"allocations and {ownCalls} loum_native allocations"
                );
            }
        }
        Assert.True(failures.Count == 0, $"Over {times} runs, {string.Join("; ", failures)}; expected none.");
    }
}

/// <summary>Tests that read the process-wide native counts: xunit runs them after the others, alone.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AllocationGuardCollection
{
    /// <summary>The name to give <c>[Collection]</c>.</summary>
    public const string Name = "Allocation guards";
}
