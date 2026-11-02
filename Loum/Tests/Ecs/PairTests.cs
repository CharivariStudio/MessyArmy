using Loum.Ecs;
using Loum.Interop;
using Loum.Tests.Support;

namespace Loum.Tests.Ecs;

/// <summary>
/// Stats from data are pairs: (NeedValue, hunger) is per-entity state copied at spawn, and
/// (NeedLimits, hunger) is shared data read from the prefab, exactly like plain components.
/// </summary>
public class PairTests
{
    // per entity: copied at spawn
    private struct NeedValue
    {
        public long Value;
    }

    // shared: stays on the prefab
    private struct NeedLimits
    {
        public long Min;
        public long Max;
    }

    private static World NewWorld(out Entity hunger, out Entity thirst)
    {
        var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        world.Register<NeedLimits>(ComponentKind.SharedTrait);
        hunger = world.CreateEntity();
        thirst = world.CreateEntity();
        return world;
    }

    [Fact]
    public void Each_target_holds_its_own_value()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        var unit = world.CreateEntity();

        world.Set(unit, hunger, new NeedValue { Value = 7_000 });
        world.Set(unit, thirst, new NeedValue { Value = 2_000 });

        Assert.Equal(7_000, world.Get<NeedValue>(unit, hunger).Value);
        Assert.Equal(2_000, world.Get<NeedValue>(unit, thirst).Value);
        Assert.False(world.Has<NeedValue>(unit)); // a pair isn't the plain component
    }

    [Fact]
    public void A_pair_can_be_checked_and_removed()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        var unit = world.CreateEntity();
        world.Set(unit, hunger, new NeedValue { Value = 1 });
        world.Set(unit, thirst, new NeedValue { Value = 2 });

        world.Remove<NeedValue>(unit, hunger);

        Assert.False(world.Has<NeedValue>(unit, hunger));
        Assert.True(world.Has<NeedValue>(unit, thirst));
        Assert.Throws<LoumNativeException>(() => world.Get<NeedValue>(unit, hunger));
    }

    [Fact]
    public void A_pair_id_is_the_same_each_time()
    {
        using var world = NewWorld(out var hunger, out var thirst);

        Assert.Equal(world.Pair<NeedValue>(hunger), world.Pair<NeedValue>(hunger));
        Assert.NotEqual(world.Pair<NeedValue>(hunger), world.Pair<NeedValue>(thirst));
        Assert.NotEqual(world.Pair<NeedValue>(hunger), world.Pair<NeedLimits>(hunger));
    }

    [Fact]
    public void A_spawn_copies_value_pairs_and_shares_limit_pairs()
    {
        using var world = NewWorld(out var hunger, out _);
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, hunger, new NeedValue { Value = 10_000 });
        world.Set(goblin, hunger, new NeedLimits { Min = 0, Max = 10_000 });
        var a = world.Spawn(goblin);
        var b = world.Spawn(goblin);

        world.Set(a, hunger, new NeedValue { Value = 4_000 });
        world.Set(goblin, hunger, new NeedLimits { Min = 0, Max = 8_000 });

        Assert.Equal(4_000, world.Get<NeedValue>(a, hunger).Value); // each instance owns its value
        Assert.Equal(10_000, world.Get<NeedValue>(b, hunger).Value);
        Assert.Equal(8_000, world.Get<NeedLimits>(a, hunger).Max); // limits are read from the prefab
        Assert.Equal(8_000, world.Get<NeedLimits>(b, hunger).Max);
    }

    [Fact]
    public void A_pair_needs_two_live_halves()
    {
        using var world = NewWorld(out var hunger, out _);
        var gone = world.CreateEntity();
        world.Delete(gone);

        var error = Assert.Throws<LoumNativeException>(() => world.Pair<NeedValue>(gone));
        Assert.Contains("deleted", error.Message);
        Assert.Throws<LoumNativeException>(() => world.Set(world.CreateEntity(), Entity.None, new NeedValue()));
    }

    [Fact]
    public unsafe void A_pair_is_never_half_of_a_pair()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        var pair = world.Pair<NeedValue>(hunger);
        ulong nested;

        Assert.Equal(LoumStatus.DeadEntity, RawNative.loum_ecs_pair(world.Handle, pair, thirst.Id, &nested));
        Assert.Equal(
            LoumStatus.DeadEntity,
            RawNative.loum_ecs_pair(world.Handle, world.Id<NeedValue>(), pair, &nested)
        );
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_pair(world.Handle, hunger.Id, thirst.Id, null));
    }
}
