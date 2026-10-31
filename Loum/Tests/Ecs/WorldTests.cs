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
