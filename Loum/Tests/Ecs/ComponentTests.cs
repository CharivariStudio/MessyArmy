using Loum.Ecs;
using Loum.Interop;

namespace Loum.Tests.Ecs;

public class ComponentTests
{
    private struct Health
    {
        public long Value;
    }

    private struct Speed
    {
        public int Value;
    }

    private struct Unregistered
    {
        public long Value;
    }

    private struct Wide
    {
        public byte Flag;
        public long Value;
    }

    // A name C# takes and Flecs' paths don't (a letter outside ASCII).
    private struct Santé
    {
        public long Value;
    }

    [Fact]
    public void A_component_whose_name_flecs_refuses_works_in_every_build()
    {
        // Names exist in dev builds only and can't change behaviour: release would take it anyway.
        using var world = new World();
        world.Register<Santé>(ComponentKind.State);
        var unit = world.CreateEntity();

        world.Set(unit, new Santé { Value = 3 });

        Assert.Equal(3, world.Get<Santé>(unit).Value);
    }

    [Fact]
    public void A_set_value_is_read_back()
    {
        using var world = new World();
        world.Register<Health>(ComponentKind.State);
        var unit = world.CreateEntity();

        world.Set(unit, new Health { Value = 7_500 });

        Assert.True(world.Has<Health>(unit));
        Assert.Equal(7_500, world.Get<Health>(unit).Value);
    }

    [Fact]
    public void A_removed_component_is_gone()
    {
        using var world = new World();
        world.Register<Health>(ComponentKind.State);
        var unit = world.CreateEntity();
        world.Set(unit, new Health { Value = 1 });

        world.Remove<Health>(unit);

        Assert.False(world.Has<Health>(unit));
        Assert.Throws<LoumNativeException>(() => world.Get<Health>(unit));
    }

    [Fact]
    public void A_struct_with_padding_keeps_its_layout()
    {
        using var world = new World();
        world.Register<Wide>(ComponentKind.State);
        var entity = world.CreateEntity();

        world.Set(entity, new Wide { Flag = 3, Value = long.MaxValue });

        var read = world.Get<Wide>(entity);
        Assert.Equal((3, long.MaxValue), (read.Flag, read.Value));
    }

    [Fact]
    public void Worlds_with_different_components_dont_mix_their_ids()
    {
        using var first = new World();
        first.Register<Speed>(ComponentKind.State);
        first.Register<Health>(ComponentKind.State);
        using var second = new World();
        second.Register<Health>(ComponentKind.State); // another order, and no Speed

        var a = first.CreateEntity();
        first.Set(a, new Health { Value = 1 });
        first.Set(a, new Speed { Value = 2 });
        var b = second.CreateEntity();
        second.Set(b, new Health { Value = 3 });

        Assert.Equal(1, first.Get<Health>(a).Value);
        Assert.Equal(2, first.Get<Speed>(a).Value);
        Assert.Equal(3, second.Get<Health>(b).Value);
        Assert.Throws<InvalidOperationException>(() => second.Id<Speed>());
    }

    [Fact]
    public void An_unregistered_component_is_a_clear_error()
    {
        using var world = new World();
        var entity = world.CreateEntity();

        var error = Assert.Throws<InvalidOperationException>(() => world.Set(entity, new Unregistered { Value = 1 }));
        Assert.Contains("Unregistered isn't registered", error.Message);
    }

    [Fact]
    public void Registering_twice_is_an_error()
    {
        using var world = new World();
        world.Register<Health>(ComponentKind.State);
        Assert.Throws<InvalidOperationException>(() => world.Register<Health>(ComponentKind.State));
    }

    [Fact]
    public void A_deleted_entity_is_no_longer_alive()
    {
        using var world = new World();
        var entity = world.CreateEntity();
        Assert.True(world.IsAlive(entity));

        world.Delete(entity);

        Assert.False(world.IsAlive(entity));
        Assert.False(world.IsAlive(Entity.None));
    }
}
