using Loum.Ecs;
using Loum.Interop;
using Loum.Tests.Support;

namespace Loum.Tests.Ecs;

/// <summary>
/// The needs query: every entity with (NeedValue, $need) and (NeedLimits, $need) for the same
/// need, the limits read from the prefab. Queries are built from ids and variables only.
/// </summary>
public class QueryTests
{
    private struct NeedValue
    {
        public long Value;
    }

    private struct NeedLimits
    {
        public long Min;
        public long Max;
    }

    private struct Asleep
    {
        public int Since;
    }

    private static World NewWorld(out Entity hunger, out Entity thirst)
    {
        var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        world.Register<NeedLimits>(ComponentKind.SharedFixed);
        world.Register<Asleep>(ComponentKind.State);
        hunger = world.CreateEntity();
        thirst = world.CreateEntity();
        return world;
    }

    private static Query NeedsQuery(World world, Source limits = Source.Default)
    {
        var builder = world.Query();
        var need = builder.Var();
        return builder.With<NeedValue>(need, Access.ReadWrite).With<NeedLimits>(need, Access.Read, limits).Build();
    }

    [Fact]
    public void A_variable_matches_the_same_need_in_every_term()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        var twoNeeds = world.CreatePrefab("units::two_needs"); // limits live on prefabs (decision 42)
        world.Set(twoNeeds, hunger, new NeedLimits());
        world.Set(twoNeeds, thirst, new NeedLimits());
        var both = world.Spawn(twoNeeds); // two needs, each with its limits
        world.Set(both, hunger, new NeedValue());
        world.Set(both, thirst, new NeedValue());
        var thirstOnly = world.CreatePrefab("units::thirst_only");
        world.Set(thirstOnly, thirst, new NeedLimits());
        var mixed = world.Spawn(thirstOnly); // a value and limits of different needs
        world.Set(mixed, hunger, new NeedValue());

        using var query = NeedsQuery(world);

        Assert.Equal(2, query.Count()); // `both` once per need, `mixed` never
    }

    [Fact]
    public void Limits_on_the_prefab_match_and_the_prefab_itself_does_not()
    {
        using var world = NewWorld(out var hunger, out _);
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, hunger, new NeedValue { Value = 10_000 });
        world.Set(goblin, hunger, new NeedLimits { Min = 0, Max = 10_000 });
        Span<Entity> wave = stackalloc Entity[3];
        world.Spawn(goblin, wave);

        using var query = NeedsQuery(world);
        using var selfOnly = NeedsQuery(world, Source.Self);

        Assert.Equal(3, query.Count());
        Assert.Equal(0, selfOnly.Count()); // the limits aren't on the units themselves
    }

    [Fact]
    public void A_query_sees_later_changes()
    {
        using var world = NewWorld(out var hunger, out _);
        using var query = world.Query().With<NeedValue>(hunger).Build();
        Assert.Equal(0, query.Count());

        var unit = world.CreateEntity();
        world.Set(unit, hunger, new NeedValue());
        Assert.Equal(1, query.Count());

        world.Remove<NeedValue>(unit, hunger);
        Assert.Equal(0, query.Count());
    }

    [Fact]
    public void Without_and_optional_terms()
    {
        using var world = NewWorld(out var hunger, out _);
        var awake = world.CreateEntity();
        world.Set(awake, hunger, new NeedValue());
        var asleep = world.CreateEntity();
        world.Set(asleep, hunger, new NeedValue());
        world.Set(asleep, new Asleep { Since = 1 });

        using var awakeOnly = world.Query().With<NeedValue>(hunger).Without<Asleep>().Build();
        using var everyone = world.Query().With<NeedValue>(hunger).Optional<Asleep>().Build();

        Assert.Equal(1, awakeOnly.Count());
        Assert.Equal(2, everyone.Count());
    }

    [Fact]
    public void A_query_prints_in_flecs_query_language()
    {
        using var world = NewWorld(out _, out _);
        using var query = NeedsQuery(world);

        var text = query.ToString();

        Assert.Contains("$v0", text);
        Assert.Contains("[in]", text);
    }

    [Fact]
    public void A_freed_query_is_refused()
    {
        using var world = NewWorld(out var hunger, out _);
        var query = world.Query().With<NeedValue>(hunger).Build();
        var id = query.Id;
        query.Dispose();
        query.Dispose(); // twice is fine

        Assert.Equal(LoumStatus.NotAQuery, RawNative.loum_ecs_query_free(world.Handle, id));
        Assert.Equal(LoumStatus.NotAQuery, RawNative.loum_ecs_query_free(world.Handle, hunger.Id)); // not a query
        Assert.Equal("(freed query)", query.ToString());
    }

    [Fact]
    public void A_query_dies_with_its_world()
    {
        var world = NewWorld(out var hunger, out _);
        var query = world.Query().With<NeedValue>(hunger).Build();
        world.Dispose();

        query.Dispose(); // after its world: nothing to free
        Assert.Throws<ObjectDisposedException>(() => query.Count());
    }

    [Fact]
    public unsafe void Every_term_is_checked()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        var gone = world.CreateEntity();
        world.Delete(gone);
        var value = world.Id<NeedValue>();
        ulong query;

        LoumStatus New(LoumTerm term) => NewQuery(world, term);
        LoumTerm Term() => new() { First = value, SecondVar = Native.NoVar };

        Assert.Equal(LoumStatus.Ok, New(Term()));
        Assert.Equal(LoumStatus.BadArgument, New(Term() with { SecondVar = Native.MaxVars }));
        Assert.Equal(LoumStatus.BadArgument, New(Term() with { SecondVar = 0, Second = hunger.Id })); // both
        Assert.Equal(LoumStatus.BadArgument, New(Term() with { InOut = 4 }));
        Assert.Equal(LoumStatus.BadArgument, New(Term() with { Oper = 3 }));
        Assert.Equal(LoumStatus.BadArgument, New(Term() with { Source = 2 }));
        Assert.Equal(LoumStatus.DeadEntity, New(Term() with { First = gone.Id }));
        Assert.Equal(LoumStatus.DeadEntity, New(Term() with { Second = gone.Id }));
        Assert.Equal(LoumStatus.DeadEntity, New(Term() with { First = world.Pair<NeedValue>(thirst) }));

        var terms = stackalloc LoumTerm[Native.MaxTerms + 1];
        for (var i = 0; i <= Native.MaxTerms; i++)
            terms[i] = Term();
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_query_new(world.Handle, terms, 0, 0, &query));
        Assert.Equal(
            LoumStatus.BadArgument,
            RawNative.loum_ecs_query_new(world.Handle, terms, Native.MaxTerms + 1, 0, &query)
        );
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_query_new(world.Handle, terms, Native.MaxTerms, 0, &query));
    }

    private static unsafe LoumStatus NewQuery(World world, LoumTerm term)
    {
        ulong query;
        return RawNative.loum_ecs_query_new(world.Handle, &term, 1, 0, &query);
    }

    [Fact]
    public void A_pair_term_refuses_none_for_its_target()
    {
        // Its id 0 would cross as "not a pair": the term would quietly be the component alone,
        // `Without` letting every unit holding the pair through, `With` matching none of them.
        using var world = NewWorld(out _, out _);

        Assert.Throws<ArgumentException>(() => world.Query().With<NeedValue>(Entity.None));
        Assert.Throws<ArgumentException>(() => world.Query().Optional<NeedValue>(Entity.None));
        Assert.Throws<ArgumentException>(() => world.Query().Without<NeedValue>(Entity.None));
    }

    [Fact]
    public void The_builder_keeps_to_the_limits()
    {
        using var world = NewWorld(out _, out _);
        var builder = world.Query();
        for (var i = 0; i < Native.MaxVars; i++)
            builder.Var();
        Assert.Throws<InvalidOperationException>(() => builder.Var());

        var full = world.Query();
        for (var i = 0; i < Native.MaxTerms; i++)
            full.With<NeedValue>();
        Assert.Throws<InvalidOperationException>(() => full.With<NeedValue>());
    }
}
