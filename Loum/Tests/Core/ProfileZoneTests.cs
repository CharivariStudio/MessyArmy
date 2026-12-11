#if LOUM_PROFILE
using Loum.Core;

namespace Loum.Tests.Core;

/// <summary>
/// A game zone's location (decision 371): its system's, then its method and line, so two systems'
/// `Run:42` stay apart while one system's is always the same.
/// </summary>
public sealed class ProfileZoneTests
{
    private sealed class First;

    private sealed class Second;

    private static ulong Site(Type owner)
    {
        Tracy.BeginOwner(owner);
        try
        {
            return Tracy.CallSite("Run", 42);
        }
        finally
        {
            Tracy.EndOwner();
        }
    }

    // A short name no other system of the tests' process takes: a zone's short name is the first type's to ask for it,
    // the table one for the process (StateInPlayTests' own `Quiet` took that one in a run ordered otherwise).
    private sealed class ZoneProbe : ISystem
    {
        public void Run(in Tick tick) { }
    }

    private static class Elsewhere
    {
        internal sealed class ZoneProbe : ISystem
        {
            public void Run(in Tick tick) { }
        }
    }

    [Fact]
    public void Each_system_is_a_zone_of_its_own_by_its_place_and_its_name()
    {
        // A type's second instance (Loum's two ThresholdsSystems, its two StatsSystems) apart from its
        // first; a short name another type took first by its full name.
        var zones = Tracy.Zones([new ZoneProbe(), new ZoneProbe(), new Elsewhere.ZoneProbe()]);

        Assert.Equal("ZoneProbe", zones[0].Name);
        Assert.Equal("ZoneProbe #2", zones[1].Name);
        Assert.Equal(typeof(Elsewhere.ZoneProbe).FullName, zones[2].Name);
        Assert.Equal(3, zones.AsValueEnumerable().Select(static z => z.Location).Distinct().Count());
        Assert.Equal(zones[0], Tracy.Zones([new ZoneProbe()])[0]); // the same, made once
    }

    [Fact]
    public unsafe void A_tick_whose_zone_cant_open_leaves_the_sim_whole()
    {
        // Decision 369: a thread's zones at their bound (a game zone begun and never ended, many
        // times over): the tick says so and the sim stays usable, claimed by nothing.
        var data = TestSims.Load("sim: { ticks_per_second: 20 }\nfamilies: { types: { brute: { traits: {} } } }");
        using var sim = new Sim(7, data, SimStart.Empty);
        ulong location = 0;
        fixed (byte* name = "Probe depth"u8)
        {
            Assert.Equal(Loum.Interop.LoumStatus.Ok, Support.RawNative.loum_profile_location(name, 11, &location));
        }
        for (var depth = 0; depth < Loum.Interop.Native.ProfileMaxDepth; depth++)
            Assert.Equal(Loum.Interop.LoumStatus.Ok, Support.RawNative.loum_profile_zone_begin(location));

        Assert.Throws<Loum.Interop.LoumNativeException>(sim.Step);
        Assert.Equal(0, sim.Tick);

        for (var depth = 0; depth < Loum.Interop.Native.ProfileMaxDepth; depth++)
            Assert.Equal(Loum.Interop.LoumStatus.Ok, Support.RawNative.loum_profile_zone_end());
        sim.Step();
        Assert.Equal(1, sim.Tick);
    }

    // A system that records the location its game zone would take.
    private abstract class Recording : ISystem
    {
        public ulong Site { get; private set; }

        public void Run(in Tick tick) => Site = Tracy.CallSite("Run", 42);
    }

    private sealed class Hunger : Recording;

    private sealed class Thirst : Recording;

    [Fact]
    public void A_game_zone_is_keyed_by_the_system_the_sim_runs_it_in()
    {
        var data = TestSims.Load("sim: { ticks_per_second: 20 }\nfamilies: { types: { brute: { traits: {} } } }");
        using var sim = new Sim(7, data, SimStart.Empty);
        var hunger = new Hunger();
        var thirst = new Thirst();
        sim.Add(_ => hunger);
        sim.Add(_ => thirst);

        sim.Step();

        Assert.NotEqual(hunger.Site, thirst.Site);
        Assert.NotEqual(Tracy.CallSite("Run", 42), hunger.Site); // outside any system: another
    }

    private struct Count
    {
        public int Value;
    }

    // A pass's job that records the location its game zone would take, on the share's thread.
    private abstract class Job : IPartJob
    {
        public ulong Site { get; private set; }

        public void Run(Loum.Ecs.Query.Chunk part, int tag, int worker) => Site = Tracy.CallSite("Run", 42);
    }

    private sealed class Decay : Job;

    private sealed class Spread : Job;

    [Fact]
    public void A_shares_zones_are_keyed_by_its_pass()
    {
        using var world = new Loum.Ecs.World();
        world.Register<Count>(Loum.Ecs.ComponentKind.State);
        world.SealComponents();
        world.Set(world.CreateEntity(), new Count { Value = 1 });
        using var query = world.Query().With<Count>(Loum.Ecs.Access.ReadWrite).Build();
        using var workers = new Workers(1, rowsPerWorker: 1);
        var decay = new Decay();
        var spread = new Spread();

        workers.Run(query, 0, new Loum.Ecs.ChunkSet(), decay);
        workers.Run(query, 0, new Loum.Ecs.ChunkSet(), spread);

        Assert.NotEqual(0UL, decay.Site);
        Assert.NotEqual(decay.Site, spread.Site);
    }

    [Fact]
    public void A_call_site_is_one_location_in_a_system_and_another_in_the_next()
    {
        var first = Site(typeof(First));

        Assert.Equal(first, Site(typeof(First)));
        Assert.NotEqual(first, Site(typeof(Second)));
        Assert.NotEqual(first, Tracy.CallSite("Run", 42)); // outside any system: Loum's own
        Assert.NotEqual(first, Tracy.CallSite("Run", 43));
    }
}
#endif
