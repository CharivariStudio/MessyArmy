using Loum.Ecs;
using Loum.Interop;
using Loum.Tests.Support;

namespace Loum.Tests.Ecs;

/// <summary>
/// The native side refuses bad calls in every build: they come back as a status, never as memory
/// corruption. Some go through <see cref="Native"/> directly, to make calls the typed API can't.
/// </summary>
public unsafe class NativeChecksTests
{
    private struct Health
    {
        public long Value;
    }

    [Fact]
    public void Using_a_dead_entity_is_an_error_not_a_crash()
    {
        using var world = new World();
        world.Register<Health>(ComponentKind.State);
        var unit = world.CreateEntity();
        world.Delete(unit);

        var error = Assert.Throws<LoumNativeException>(() => world.Set(unit, new Health { Value = 1 }));
        Assert.Contains("deleted", error.Message);
        Assert.Throws<LoumNativeException>(() => world.Get<Health>(unit));
        Assert.Throws<LoumNativeException>(() => world.Delete(unit));
    }

    [Fact]
    public void A_freed_world_handle_never_matches_again()
    {
        ulong first,
            second,
            entity;
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_world_new(0, 0, &first));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_world_free(first));

        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_entity_new(first, &entity));
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_world_free(first));

        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_world_new(0, 0, &second)); // may reuse the slot...
        Assert.NotEqual(first, second); // ...never the handle
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_entity_new(first, &entity));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_world_free(second));
    }

    [Fact]
    public void A_made_up_world_handle_is_refused()
    {
        ulong entity;
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_entity_new(0, &entity));
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_entity_new(0xDEAD_BEEF_0000_0003, &entity));
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_entity_new(ulong.MaxValue, &entity));
    }

    [Fact]
    public void A_value_of_the_wrong_size_is_refused()
    {
        using var world = new World();
        world.Register<Health>(ComponentKind.State);
        var unit = world.CreateEntity();
        var value = 1; // 4 bytes, Health is 8

        Assert.Equal(
            LoumStatus.WrongSize,
            RawNative.loum_ecs_set(world.Handle, unit.Id, world.Id<Health>(), sizeof(int), &value)
        );
        Assert.Equal(
            LoumStatus.WrongSize,
            RawNative.loum_ecs_get(world.Handle, unit.Id, world.Id<Health>(), sizeof(int), &value)
        );
    }

    [Fact]
    public void An_id_that_isnt_a_component_is_refused()
    {
        using var world = new World();
        var unit = world.CreateEntity();
        var other = world.CreateEntity(); // an entity, not a component: holds no data
        long value = 1;
        byte has;

        Assert.Equal(
            LoumStatus.UnknownComponent,
            RawNative.loum_ecs_set(world.Handle, unit.Id, other.Id, sizeof(long), &value)
        );
        Assert.Equal(
            LoumStatus.UnknownComponent,
            RawNative.loum_ecs_set(world.Handle, unit.Id, 0, sizeof(long), &value)
        );
        Assert.Equal(LoumStatus.UnknownComponent, RawNative.loum_ecs_has(world.Handle, unit.Id, 0, &has));
    }

    [Fact]
    public void A_missing_component_is_not_found()
    {
        using var world = new World();
        world.Register<Health>(ComponentKind.State);
        var unit = world.CreateEntity();
        Health value;

        Assert.Equal(
            LoumStatus.NotFound,
            RawNative.loum_ecs_get(world.Handle, unit.Id, world.Id<Health>(), sizeof(Health), &value)
        );
    }

    [Fact]
    public void Null_and_bad_arguments_are_refused()
    {
        using var world = new World();
        ulong id;
        byte name = (byte)'x';

        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_world_new(0, 0, null));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_entity_new(world.Handle, null));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_allocations(null));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_native_allocations(null));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_component_new(world.Handle, null, 3, 8, 8, 0, &id));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_component_new(world.Handle, &name, -1, 8, 8, 0, &id));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_component_new(world.Handle, null, 0, 0, 8, 0, &id));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_component_new(world.Handle, null, 0, 8, 3, 0, &id));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_component_new(world.Handle, null, 0, 8, 8, 2, &id));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_relationship_new(world.Handle, &name, 1, 0, null));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_relationship_new(world.Handle, null, 3, 0, &id));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_relationship_new(world.Handle, &name, -1, 0, &id));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_relationship_new(world.Handle, null, 0, 2, &id)); // a trait we don't know
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_relationship_new(world.Handle, null, 0, -1, &id));
    }

    [Fact]
    public void A_name_already_registered_is_refused()
    {
        using var world = new World();
        ulong id;
        var name = "Loum::Tests::Twice"u8.ToArray();
        fixed (byte* text = name)
        {
            Assert.Equal(
                LoumStatus.Ok,
                RawNative.loum_ecs_component_new(world.Handle, text, name.Length, 8, 8, 0, &id)
            );
            Assert.Equal(
                LoumStatus.AlreadyExists,
                RawNative.loum_ecs_component_new(world.Handle, text, name.Length, 8, 8, 0, &id)
            );
        }
    }
}
