using System.Runtime.CompilerServices;
using Loum.Ecs;
using Loum.Interop;
using Loum.Tests.Support;

namespace Loum.Tests.Ecs;

public class WorldTests
{
    [Fact]
    public void The_library_has_the_expected_abi_version()
    {
        Assert.Equal(LoumNative.AbiVersion, RawNative.loum_abi_version());
    }

    [Fact]
    public void A_world_is_created_then_freed()
    {
        var world = new World();
        Assert.False(world.IsDisposed);
        world.Dispose();
        Assert.True(world.IsDisposed);
    }

    [Fact]
    public void A_disposed_world_throws_instead_of_crashing()
    {
        var world = new World();
        world.Dispose();
        Assert.Throws<ObjectDisposedException>(() => world.Handle);
    }

    [Fact]
    public void Disposing_twice_is_harmless()
    {
        var world = new World();
        world.Dispose();
        world.Dispose();
        Assert.True(world.IsDisposed);
    }

    [Fact]
    public void The_override_variable_comes_before_the_host_directory()
    {
        Assert.Equal(["coverage", "godot"], LoumNative.Candidates("coverage", "godot"));
        Assert.Equal(["godot"], LoumNative.Candidates(null, "godot"));
        Assert.Empty(LoumNative.Candidates("", null));
    }
}

/// <summary>
/// The report of a world nobody disposed (debug builds), read from <see cref="Console.Error"/>
/// with the finalizers run: alone, so no other test's world is finalized in the window.
/// </summary>
[Collection(nameof(UndisposedWorlds))]
public sealed class UndisposedWorlds
{
    [Fact]
    public void Only_a_world_that_was_made_is_reported_undisposed()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers(); // the other tests' undisposed worlds: before the window
        var previous = Console.Error;
        using var error = new StringWriter();
        Console.SetError(error);
        try
        {
            Abandon(); // made, never disposed: reported
            Assert.Throws<LoumNativeException>(() => new World(maxLoops: Native.MaxLoops + 1)); // never made
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        finally
        {
            Console.SetError(previous);
        }

        var lines = error.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
#if DEBUG
        Assert.Single(lines, line => line.Contains("never disposed", StringComparison.Ordinal));
#else
        Assert.Empty(lines); // the report exists in debug builds only
#endif
    }

    [MethodImpl(MethodImplOptions.NoInlining)] // so the world is out of reach once it returns
    private static void Abandon() => _ = new World();
}

[CollectionDefinition(nameof(UndisposedWorlds), DisableParallelization = true)]
public sealed class UndisposedWorldsCollection;
