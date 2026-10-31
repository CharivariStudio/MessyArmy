using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Ecs;

namespace Loum.Tests.Core;

/// <summary>The sim's tick (decisions 61, 62 and 59): systems in order, determinism, one operation and one thread at a time.</summary>
public class SimTests
{
    private sealed class First(List<string> log) : ISystem
    {
        public void Run(in Tick tick) => log.Add($"{tick.Number}:first");
    }

    private sealed class Second(List<string> log) : ISystem
    {
        public void Run(in Tick tick) => log.Add($"{tick.Number}:second");
    }

    // Grows every hunger by a roll of its stream: what a real system does with the sim's data.
    private sealed class RollingHunger : ISystem
    {
        private readonly NeedsQuery _needs;
        private readonly SimRandom _random;

        public RollingHunger(SystemSetup setup)
        {
            _needs = NeedsQuery.Build(setup.World);
            _random = setup.Random;
        }

        public void Run(in Tick tick)
        {
            foreach (var chunk in _needs)
            foreach (ref var hunger in chunk.Hunger)
                hunger.Value += _random.Next(10);
        }
    }

    // Draws from its stream only, so its rolls can be compared with and without other systems.
    private sealed class Roller(SystemSetup setup, List<int> rolls) : ISystem
    {
        public void Run(in Tick tick) => rolls.Add(setup.Random.Next(1_000_000));
    }

    private sealed class OtherRoller(SystemSetup setup, List<int> rolls) : ISystem
    {
        public void Run(in Tick tick) => rolls.Add(setup.Random.Next(1_000_000));
    }

    private sealed class Stepper(Sim sim) : ISystem
    {
        public void Run(in Tick tick) => sim.Step();
    }

    private sealed class Thrower : ISystem
    {
        public void Run(in Tick tick) => throw new TimeoutException("a system failed");
    }

    // A concrete type whose factory returns a subclass: refused, the stream would be keyed on the wrong name.
    private class BaseSystem : ISystem
    {
        public virtual void Run(in Tick tick) { }
    }

    private sealed class SecondProxy : BaseSystem;

    private sealed class Generic<T> : ISystem
    {
        public void Run(in Tick tick) { }
    }

    private static Sim NewSim(ulong seed = 42) => new(seed, LoumComponents.Register);

    // A goblin prefab with hunger and thirst, and its units.
    private static void Goblins(Sim sim, int count)
    {
        var world = sim.World;
        var goblin = world.CreatePrefab("units::goblin");
        foreach (var need in new[] { world.CreateEntity(), world.CreateEntity() })
        {
            world.Set(goblin, need, new HungerLimits { Max = 1_000_000 });
            world.Set(goblin, need, new Hunger());
        }
        world.Spawn(goblin, new Entity[count]);
    }

    // Every hunger value of the units, in table order: a checksum of the run.
    private static long Checksum(Sim sim)
    {
        var builder = sim.World.Query();
        using var query = builder.With<Hunger>(builder.Var(), Access.Read).Build();
        var sum = 0L;
        foreach (var chunk in query)
        foreach (var hunger in chunk.Field<Hunger>(0))
            sum = (sum * 31) + hunger.Value;
        return sum;
    }

    [Fact]
    public void Systems_run_in_the_order_they_were_added_every_tick()
    {
        using var sim = NewSim();
        var log = new List<string>();
        sim.Add(_ => new First(log));
        sim.Add(_ => new Second(log));

        sim.Step();
        sim.Step();

        Assert.Equal(["1:first", "1:second", "2:first", "2:second"], log);
        Assert.Equal(2, sim.Tick);
    }

    [Fact]
    public void Systems_are_added_before_the_first_step()
    {
        using var sim = NewSim();
        sim.Step();

        var error = Assert.Throws<InvalidOperationException>(() => sim.Add(_ => new First([])));
        Assert.Contains("before the first Step", error.Message);
    }

    [Fact]
    public void A_system_type_is_added_once()
    {
        using var sim = NewSim();
        sim.Add(_ => new First([]));

        var error = Assert.Throws<InvalidOperationException>(() => sim.Add(_ => new First([])));
        Assert.Contains("already added", error.Message);
    }

    [Fact]
    public void A_system_is_added_as_its_own_concrete_type()
    {
        using var sim = NewSim();

        Assert.Throws<ArgumentException>(() => sim.Add<ISystem>(_ => new First([])));
        Assert.Throws<ArgumentException>(() => sim.Add(_ => new Generic<int>()));
    }

    [Fact]
    public void A_factory_that_returns_null_or_another_type_is_refused()
    {
        using var sim = NewSim();

        Assert.Contains("returned null", Assert.Throws<InvalidOperationException>(() => sim.Add<First>(_ => null!)).Message);
        Assert.Contains("made a SecondProxy", Assert.Throws<InvalidOperationException>(() => sim.Add<BaseSystem>(_ => new SecondProxy())).Message);
    }

    [Fact]
    public void A_factory_that_throws_leaves_the_sim_usable()
    {
        using var sim = NewSim();
        var log = new List<string>();

        Assert.Throws<TimeoutException>(() => sim.Add<First>(_ => throw new TimeoutException()));
        sim.Add(_ => new First(log));                     // the same type: its key wasn't kept
        sim.Step();

        Assert.Equal(["1:first"], log);
    }

    [Fact]
    public void A_faulted_sim_can_move_to_another_thread_to_be_disposed()
    {
        var sim = NewSim();
        sim.Add(_ => new Thrower());
        Assert.Throws<TimeoutException>(sim.Step);

        Exception? failed = null;
        var other = new Thread(() =>
        {
            failed = Record.Exception(() =>
            {
                sim.MoveToCurrentThread();
                sim.Dispose();
            });
        });
        other.Start();
        other.Join();

        Assert.Null(failed);
        sim.Dispose();                                    // disposed already: nothing, from any thread
    }

    [Fact]
    public void The_same_seed_gives_the_same_ticks_and_another_seed_others()
    {
        long Run(ulong seed)
        {
            using var sim = NewSim(seed);
            Goblins(sim, 500);
            sim.Add(setup => new RollingHunger(setup));
            for (var i = 0; i < 20; i++) sim.Step();
            return Checksum(sim);
        }

        Assert.Equal(Run(7), Run(7));
        Assert.NotEqual(Run(7), Run(8));
    }

    [Fact]
    public void Adding_a_system_doesnt_shift_another_ones_rolls()
    {
        List<int> RollsOf(bool withAnother)
        {
            using var sim = NewSim();
            Goblins(sim, 10);                                                    // so RollingHunger draws
            var rolls = new List<int>();
            if (withAnother) sim.Add(setup => new RollingHunger(setup));
            sim.Add(setup => new Roller(setup, rolls));
            for (var i = 0; i < 5; i++) sim.Step();
            return rolls;
        }

        Assert.Equal(RollsOf(false), RollsOf(true));
    }

    [Fact]
    public void Two_systems_draw_different_numbers()
    {
        using var sim = NewSim();
        List<int> one = [], two = [];
        sim.Add(setup => new Roller(setup, one));
        sim.Add(setup => new OtherRoller(setup, two));

        for (var i = 0; i < 5; i++) sim.Step();

        Assert.NotEqual(one, two);
    }

    [Fact]
    public void A_system_that_throws_faults_the_sim()
    {
        using var sim = NewSim();
        sim.Add(_ => new Thrower());

        Assert.Throws<TimeoutException>(sim.Step);
        var error = Assert.Throws<InvalidOperationException>(sim.Step);
        Assert.Contains("during tick 1", error.Message);
        Assert.Contains("load a save", error.Message);
    }   // Dispose is still allowed

    [Fact]
    public void A_system_cant_step_its_own_sim()
    {
        using var sim = NewSim();
        sim.Add(_ => new Stepper(sim));

        var error = Assert.Throws<InvalidOperationException>(sim.Step);
        Assert.Contains("busy", error.Message);
    }

    [Fact]
    public void A_factory_cant_step_the_sim_it_adds_to()
    {
        using var sim = NewSim();

        var error = Assert.Throws<InvalidOperationException>(() => sim.Add(_ =>
        {
            sim.Step();
            return new First([]);
        }));
        Assert.Contains("busy", error.Message);
        Assert.Equal(0, sim.Tick);
    }

    [Fact]
    public void A_disposed_sim_refuses_everything_but_dispose()
    {
        var sim = NewSim();
        sim.Dispose();

        Assert.Throws<ObjectDisposedException>(sim.Step);
        Assert.Throws<ObjectDisposedException>(() => sim.Add(_ => new First([])));
        sim.Dispose();   // twice: fine
    }

    [Fact]
    public void A_system_cant_dispose_the_world_or_add_components()
    {
        using var sim = NewSim();
        World? kept = null;
        sim.Add(setup =>
        {
            kept = setup.World;
            return new First([]);
        });

        var error = Assert.Throws<InvalidOperationException>(kept!.Dispose);
        Assert.Contains("belongs to a Sim", error.Message);
        Assert.Throws<InvalidOperationException>(() => ComponentRegistration.Register<Speed>(kept, ComponentKind.Trait));
    }

    [Fact]
    public void Another_thread_is_refused_until_the_sim_is_handed_over()
    {
        var sim = NewSim();
        Exception? refused = null, failed = null;
        var other = new Thread(() =>
        {
            try
            {
                refused = Record.Exception(sim.Step);
                sim.MoveToCurrentThread();
                sim.Step();                                       // now the sim's thread
            }
            catch (Exception error)
            {
                failed = error;                                   // reported below, never killing the test host
            }
        });
        other.Start();
        other.Join();

        try
        {
            Assert.Null(failed);
            Assert.IsType<InvalidOperationException>(refused);
            Assert.Contains("one thread at a time", refused!.Message);
            Assert.Equal(1, sim.Tick);
            Assert.Throws<InvalidOperationException>(sim.Step);   // this thread gave it away
        }
        finally
        {
            sim.MoveToCurrentThread();                            // back, to dispose it here
            sim.Dispose();
        }
    }

    [Fact]
    public void A_failed_setup_frees_its_world()
    {
        // More failures than the native side has world slots (1024): a leaked world would run them out.
        for (var i = 0; i < 1_100; i++)
            Assert.Throws<InvalidOperationException>(() => new Sim(1, _ => throw new InvalidOperationException("bad registration")));

        using var sim = NewSim();   // a slot is still free
    }
}
