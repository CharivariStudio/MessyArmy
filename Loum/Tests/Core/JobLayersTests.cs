using Loum.Authoring;
using Loum.Core;
using Loum.TestGame;
using Loum.TestSupport;

namespace Loum.Tests.Core;

/// <summary>
/// Decision 513's job layers, through the test game's <c>[ urge, task ]</c>, its <c>rest</c> above its <c>dig</c>, and its
/// mover: a unit holds a job on each layer, the highest active, its bit the one set; a job above pauses the one under
/// it, which keeps its grant and resumes when the job above ends, its own pass walking the unit back; an assignment
/// replaces on its own layer only; <c>On</c> says which holders are active, and a target finished completes a paused
/// job; events, saves and loads carry the layers.
/// </summary>
public sealed class JobLayersTests
{
    private static readonly GameData Data = Load(AssigningTests.Text);

    private const int Urge = 0;
    private const int Task = 1;

    private static GameData Load(string text)
    {
        var load = GameData.Load(
            [("beasts.yaml", text)],
            Loum.TestGame.LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        return load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
    }

    // Diggers 1 to 3, idler 4, vole 5; the mover, then digging and resting.
    private static Sim New(int threads = 1)
    {
        var sim = SimColumns.NewSplit(
            1,
            Data,
            SimStart
                .Empty.Spawn(Data.Find<BeastEntry>("digger"), 3)
                .Spawn(Data.Find<BeastEntry>("idler"), 1)
                .Spawn(Data.Find<BeastEntry>("vole"), 1),
            threads,
            rowsPerWorker: 1
        );
        AddSystems(sim);
        return sim;
    }

    private static void AddSystems(Sim sim)
    {
        sim.Add(static setup => new Trotting(setup));
        sim.Add(static setup => new Digging(setup));
        sim.Add(static setup => new Resting(setup));
    }

    private static Ref<JobEntry> Dig => Data.Find<JobEntry>("dig").AsRef;

    private static Ref<JobEntry> Rest => Data.Find<JobEntry>("rest").AsRef;

    private static SimId Id(long value) => new(value);

    private static int Grit(Sim sim, long unit) =>
        sim
            .World.GetStat(sim.SpawnSystem.Find(Id(unit)), sim.Content.KeyOf(Data.Stat(new StatKey("grit", "value"))))
            .Value;

    private static DigJob DigOf(Sim sim, long unit) => sim.World.Get<DigJob>(sim.SpawnSystem.Find(Id(unit)));

    private static int At(Sim sim, long unit)
    {
        var entity = sim.SpawnSystem.Find(Id(unit));
        return sim.World.Has<Trot>(entity) ? sim.World.Get<Trot>(entity).At : 0;
    }

    // The layers whose bit the unit holds, top first: exactly its active one's when it holds a job.
    private static int[] Bits(Sim sim, long unit)
    {
        var tags = sim.World.TagWords!.Value; // !: the test game's layers are tags held as bits
        var words = new ulong[tags.Words];
        var entity = sim.SpawnSystem.Find(Id(unit));
        if (sim.World.HasWords(entity, tags))
            sim.World.GetWords(entity, tags, words);
        var urge = sim.World.HeldOf<Active.Urge>()!.Bit; // !: registered
        var task = sim.World.HeldOf<Active.Task>()!.Bit; // !: registered
        var held = new List<int>();
        if ((words[urge / 64] & (1UL << (urge % 64))) != 0)
            held.Add(Urge);
        if ((words[task / 64] & (1UL << (task % 64))) != 0)
            held.Add(Task);
        return [.. held];
    }

    private static Moments Watch(Sim sim)
    {
        Moments? made = null;
        sim.Watch(setup => made = new Moments(setup));
        return made!; // !: Watch ran the factory
    }

    [Fact]
    public void A_job_above_pauses_the_one_under_it_which_keeps_its_grant()
    {
        using var sim = New();
        var moments = Watch(sim);
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Step();
        var (grit, bits, depth) = (Grit(sim, 1), Bits(sim, 1), DigOf(sim, 1).Depth);

        sim.Send(0, new GoRest(Id(1), Id(7), 0));
        sim.Step();

        Assert.Equal((2_500, 1), (grit, depth));
        Assert.Equal([Task], bits);
        Assert.Equal(new JobRef(Rest, Id(7), Urge), sim.Assigning.Of(Id(1))); // the active one
        Assert.Equal(new JobRef(Dig, Id(9), Task), sim.Assigning.Of(Id(1), Task)); // held, paused
        Assert.Equal(Urge, sim.Assigning.ActiveLayer(Id(1)));
        Assert.Equal([Urge], Bits(sim, 1));
        Assert.Equal(1, DigOf(sim, 1).Depth); // its system skipped it: no deeper
        Assert.Equal(2_600, Grit(sim, 1)); // digging's 5 kept, resting's 1 with it
        Assert.Equal(
            [new JobStarted(Id(1), Dig, Id(9), Task), new JobStarted(Id(1), Rest, Id(7), Urge)],
            moments.Started
        );
        Assert.Empty(moments.Ended);
    }

    [Fact]
    public void When_the_job_above_ends_the_one_under_it_resumes()
    {
        using var sim = New();
        var moments = Watch(sim);
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Step();
        sim.Send(0, new GoRest(Id(1), Id(7), 0));
        sim.Step();
        var paused = sim.Assigning.On(Id(9)).ToArray();
        for (var tick = 1; tick < Resting.Restful; tick++)
            sim.Step(); // rested at its spot: completed in the last tick's pass, at the second slot
        var (rested, bits, depth, grit) = (sim.Assigning.Of(Id(1)), Bits(sim, 1), DigOf(sim, 1).Depth, Grit(sim, 1));
        var resumed = sim.Assigning.On(Id(9)).ToArray();

        sim.Step();

        Assert.Equal((new JobRef(Dig, Id(9), Task), 1, 2_500), (rested, depth, grit)); // resting's grant gone
        Assert.Equal([new JobHolder(Id(1), Task, false)], paused);
        Assert.Equal([new JobHolder(Id(1), Task, true)], resumed); // its crew told its dig is active again
        Assert.Equal([Task], bits);
        Assert.Equal(2, DigOf(sim, 1).Depth); // digging again
        Assert.Equal([new JobEnded(Id(1), Rest, Id(7), JobEnd.Completed, Urge)], moments.Ended);
    }

    [Fact]
    public void A_resumed_job_walks_its_unit_back_from_its_own_pass()
    {
        // Decision 513: Loum walks no one back; the dig's pass sends its beast to its spot when its dig is active and it
        // stands elsewhere, not trotting: the first walk and the way back alike.
        using var sim = New();
        sim.Send(0, new AssignDigger(Id(1), Id(9), Spot: 4));
        var steps = 0;
        do sim.Step();
        while (DigOf(sim, 1).Depth == 0 && steps++ < 20);
        var first = (At(sim, 1), DigOf(sim, 1).Depth);

        sim.Send(0, new GoRest(Id(1), Id(7), 0));
        var path = new List<int>();
        var depths = new List<int>();
        do
        {
            sim.Step();
            path.Add(At(sim, 1));
            depths.Add(DigOf(sim, 1).Depth);
        } while (!sim.Assigning.Of(Id(1), Urge).IsNone && steps++ < 60);
        var back = new List<int>();
        while (DigOf(sim, 1).Depth == first.Item2 && steps++ < 80)
        {
            sim.Step();
            back.Add(At(sim, 1));
        }

        Assert.Equal((4, 1), first); // trotted there, then dug
        Assert.Equal(0, path[^1]); // rested at its den's spot
        Assert.Equal([4, 3, 2, 1, 0], path.AsValueEnumerable().Distinct().ToArray()); // a place a tick, never back early
        Assert.All(depths, depth => Assert.Equal(1, depth)); // no digging while it rests
        Assert.Equal([0, 1, 2, 3, 4], back.AsValueEnumerable().Distinct().ToArray()); // sent on its dig's first tick, walked back
        Assert.Equal(4, At(sim, 1));
        Assert.Equal(2, DigOf(sim, 1).Depth);
    }

    [Fact]
    public void An_assignment_replaces_the_job_on_its_own_layer_only()
    {
        using var sim = New();
        var moments = Watch(sim);
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Send(0, new GoRest(Id(1), Id(7), 0));
        sim.Step();

        sim.Send(0, new AssignDigger(Id(1), Id(8))); // a new task under the rest
        sim.Send(0, new GoRest(Id(2), Id(7), 0)); // a rest above no task
        sim.Step();
        sim.Send(0, new GoRest(Id(1), Id(6), 0)); // a new rest above the new task
        sim.Step();

        Assert.Equal(new JobRef(Rest, Id(6), Urge), sim.Assigning.Of(Id(1)));
        Assert.Equal(new JobRef(Dig, Id(8), Task), sim.Assigning.Of(Id(1), Task));
        Assert.Equal(0, DigOf(sim, 1).Depth); // given paused, never dug
        Assert.Equal([Urge], Bits(sim, 1));
        Assert.Equal(
            [
                new JobEnded(Id(1), Dig, Id(9), JobEnd.Replaced, Task),
                new JobEnded(Id(1), Rest, Id(7), JobEnd.Replaced, Urge),
            ],
            moments.Ended
        );
        Assert.True(sim.Assigning.Of(Id(2), Task).IsNone);
        Assert.Equal([Urge], Bits(sim, 2));
    }

    [Fact]
    public void On_says_which_holders_are_active_and_a_target_finished_completes_a_paused_job()
    {
        using var sim = New();
        var moments = Watch(sim);
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Send(0, new AssignDigger(Id(2), Id(9)));
        sim.Send(0, new GoRest(Id(1), Id(7), 0));
        sim.Step();
        var crew = sim.Assigning.On(Id(9)).ToArray();
        var den = sim.Assigning.On(Id(7)).ToArray();

        sim.Send(0, new PlaceDug(Id(9)));
        sim.Step();

        Assert.Equal([new JobHolder(Id(1), Task, false), new JobHolder(Id(2), Task, true)], crew);
        Assert.Equal([new JobHolder(Id(1), Urge, true)], den);
        Assert.True(sim.Assigning.On(Id(9)).IsEmpty);
        Assert.Equal(
            [
                new JobEnded(Id(1), Dig, Id(9), JobEnd.Completed, Task),
                new JobEnded(Id(2), Dig, Id(9), JobEnd.Completed, Task),
            ],
            moments.Ended
        );
        Assert.Equal(new JobRef(Rest, Id(7), Urge), sim.Assigning.Of(Id(1))); // still resting
        Assert.Equal([Urge], Bits(sim, 1));
        Assert.Equal([], Bits(sim, 2)); // no job, no bit
        Assert.Equal(2_100, Grit(sim, 1)); // digging's grant gone with its job, resting's kept
    }

    [Fact]
    public void Asks_of_one_tick_leave_the_bit_of_the_layer_their_last_leaves_active()
    {
        // The bits flipped as each ask is applied at the slot, in the order asked: the last one's active layer's alone.
        using var sim = New();
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Send(0, new AssignDigger(Id(3), Id(9)));
        sim.Step();

        sim.Send(0, new GoRest(Id(1), Id(7), 0)); // a rest over its dig, the dig then unassigned
        sim.Send(0, new Unassign(Id(1)));
        sim.Send(0, new AssignDigger(Id(2), Id(9))); // a dig given and unassigned
        sim.Send(0, new Unassign(Id(2)));
        sim.Send(0, new GoRest(Id(3), Id(7), 0)); // a rest over its dig, then another dig under the rest
        sim.Send(0, new AssignDigger(Id(3), Id(8)));
        sim.Send(0, new GoRest(Id(4), Id(7), 0)); // a rest, then a dig under it
        sim.Send(0, new AssignDigger(Id(4), Id(8)));
        sim.Step();

        Assert.Equal(
            [
                [Urge],
                [],
                [Urge],
                [Urge],
            ],
            new[] { Bits(sim, 1), Bits(sim, 2), Bits(sim, 3), Bits(sim, 4) }
        );
        Assert.Equal(
            [Urge, -1, Urge, Urge],
            ValueEnumerable.Range(1, 4).Select(u => sim.Assigning.ActiveLayer(Id(u))).ToArray()
        );
    }

    [Fact]
    public void A_rest_ending_over_no_task_leaves_the_unit_with_no_job_and_no_bit()
    {
        using var sim = New();
        sim.Send(0, new GoRest(Id(1), Id(7), 0));
        for (var tick = 0; tick < Resting.Restful; tick++)
            sim.Step();

        Assert.True(sim.Assigning.Of(Id(1)).IsNone);
        Assert.Equal(-1, sim.Assigning.ActiveLayer(Id(1)));
        Assert.Equal([], Bits(sim, 1));
    }

    [Fact]
    public void Unassign_cancels_the_bottom_layers_job_the_job_above_staying()
    {
        // Decision 513, settled here: the player's order is the bottom layer's; a job above is the unit's own.
        using var sim = New();
        var moments = Watch(sim);
        var rejected = new List<CommandRejected>();
        sim.Watch(setup => new Rejections(setup, rejected));
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Send(0, new GoRest(Id(1), Id(7), 0));
        sim.Step();

        sim.Send(0, new Unassign(Id(1)));
        sim.Step();
        var resting = sim.Assigning.Of(Id(1));
        var ended = moments.Ended.ToArray();
        sim.Send(0, new Unassign(Id(1)));
        sim.Step();

        Assert.Equal([new JobEnded(Id(1), Dig, Id(9), JobEnd.Cancelled, Task)], ended);
        Assert.Equal(new JobRef(Rest, Id(7), Urge), resting);
        Assert.Equal([new CommandRejected(0, 4, (int)UnassignRefusal.NoJob)], rejected);
    }

    [Fact]
    public void A_crew_joined_and_left_in_any_order_reads_by_unit_its_flags_following_each_unit()
    {
        // Holders join at a crew's end and leave by their place, the last moved into it; the crew sorted as it's read.
        using var sim = New();
        sim.Step(); // the vole strong through its clan from the first tick's passes
        sim.Send(0, new AssignDigger(Id(3), Id(9)));
        sim.Send(0, new AssignDigger(Id(5), Id(9)));
        sim.Step();
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Send(0, new AssignDigger(Id(2), Id(9)));
        sim.Send(0, new GoRest(Id(3), Id(9), 0)); // on the crew twice, its dig paused under its rest
        sim.Step();
        var all = sim.Assigning.On(Id(9)).ToArray();

        sim.Send(0, new Unassign(Id(5))); // the crew's second, the last moved into its place
        sim.Send(0, new AssignDigger(Id(1), Id(8))); // a dig elsewhere replacing its dig: it leaves, its holder moved
        sim.Step();

        Assert.Equal(
            [
                new JobHolder(Id(1), Task, true),
                new JobHolder(Id(2), Task, true),
                new JobHolder(Id(3), Urge, true),
                new JobHolder(Id(3), Task, false),
                new JobHolder(Id(5), Task, true),
            ],
            all
        );
        Assert.Equal(
            [new JobHolder(Id(2), Task, true), new JobHolder(Id(3), Urge, true), new JobHolder(Id(3), Task, false)],
            sim.Assigning.On(Id(9)).ToArray()
        );
        Assert.Equal([new JobHolder(Id(1), Task, true)], sim.Assigning.On(Id(8)).ToArray());
    }

    [Fact]
    public void A_crew_of_many_takes_its_jobs_in_time_that_grows_as_its_size_does()
    {
        // A den every beast rests at, each rest given again on every tick: joining and leaving a crew cost the same
        // whatever its size, where a crew kept sorted as it changed was quadratic (100,000 rests at one den, hours).
        // Sixty-four times the beasts take about seventy times as long here, the code before about 2,850 times: a gap
        // wide enough that a loaded machine, a CI runner beside other jobs, can't close it. The best of three each.
        static long Ticks(int beasts)
        {
            var best = long.MaxValue;
            for (var run = 0; run < 3; run++)
            {
                using var sim = new Sim(
                    1,
                    Data,
                    SimStart.Empty.Spawn(Data.Find<BeastEntry>("digger"), beasts),
                    threads: 1
                );
                sim.Add(static setup => new Resting(setup));
                sim.Step();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                for (var tick = 0; tick < 2; tick++)
                {
                    for (var beast = 1; beast <= beasts; beast++)
                        sim.Send(0, new GoRest(Id(beast), Id(beasts + 1), 0));
                    sim.Step();
                }
                best = Math.Min(best, clock.ElapsedTicks);
            }
            return best;
        }

        var (few, many) = (Ticks(1_000), Ticks(64_000));

        Assert.True(
            many < few * 500,
            $"1,000 beasts: {few} ticks; 64,000: {many}, {(double)many / few:F1} times as long."
        );
    }

    [Fact]
    public void SpawnSystem_says_whether_a_unit_lives_and_holds_a_named_trait_as_conditions_read_it()
    {
        // What a game's system asks of one unit (decision 513): a quirk moving its thresholds, a grant among them.
        using var sim = New();
        var (strong, digging) = (Data.Find<TraitEntry>("strong").AsRef, Data.Find<TraitEntry>("digging").AsRef);
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Step();

        Assert.Equal((true, false), (sim.SpawnSystem.IsAlive(Id(1)), sim.SpawnSystem.IsAlive(Id(99))));
        Assert.True(sim.SpawnSystem.Holds(Id(1), strong)); // its own
        Assert.True(sim.SpawnSystem.Holds(Id(5), strong)); // the vole's, from its clan's `shared`
        Assert.False(sim.SpawnSystem.Holds(Id(4), strong));
        Assert.True(sim.SpawnSystem.Holds(Id(1), digging)); // granted by its job
        Assert.False(sim.SpawnSystem.Holds(Id(2), digging));
        Assert.False(sim.SpawnSystem.Holds(Id(99), strong));
        Assert.False(sim.SpawnSystem.Holds(Id(1), default));
    }

    [Fact]
    public void SpawnSystem_refuses_a_layers_bit_asked_of_it_directly()
    {
        using var sim = New();
        var refused = new List<string>();
        sim.Add(setup => new BitAsker(setup, refused));
        sim.Step();

        sim.Send(0, new AskBit(Id(1)));
        sim.Step();

        Assert.Equal(2, refused.Count);
        Assert.All(refused, r => Assert.Contains("Task is a job layer's bit", r, StringComparison.Ordinal));
    }

    [Fact]
    public void A_layer_without_its_bit_or_a_bit_without_its_layer_is_refused_when_the_sim_is_built()
    {
        var extra = Load(
            AssigningTests.Text.Replace(
                "layers: [ urge, task ]",
                "layers: [ urge, task, flee ]",
                StringComparison.Ordinal
            )
        );
        var missing = Load(
            AssigningTests
                .Text.Replace("layers: [ urge, task ]", "layers: [ task ]", StringComparison.Ordinal)
                .Replace("layer: urge", "layer: task", StringComparison.Ordinal)
        );

        var noBit = Assert.Throws<InvalidOperationException>(() => new Sim(1, extra, SimStart.Empty));
        var noLayer = Assert.Throws<InvalidOperationException>(() => new Sim(1, missing, SimStart.Empty));

        Assert.Contains("The job layer `flee` has no bit in the game's code", noBit.Message, StringComparison.Ordinal);
        Assert.Contains(
            "Urge is the bit of the job layer `urge`, which this data's",
            noLayer.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_load_fills_the_index_with_both_layers_and_keeps_the_bits()
    {
        using var sim = Played(threads: 1);
        var folder = Directory.CreateTempSubdirectory("loum-layers-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");
            Save(sim, path);

            using var loaded = Sim.Load(path, Data, SaveCheck.Strict, AddSystems, threads: 1).Sim!; // !: this build's own save

            for (var unit = 1; unit <= 5; unit++)
            {
                Assert.Equal(sim.Assigning.Of(Id(unit)), loaded.Assigning.Of(Id(unit)));
                Assert.Equal(sim.Assigning.Of(Id(unit), Task), loaded.Assigning.Of(Id(unit), Task));
                Assert.Equal(Bits(sim, unit), Bits(loaded, unit));
            }
            Assert.Equal(sim.Assigning.On(Id(9)).ToArray(), loaded.Assigning.On(Id(9)).ToArray());
            Assert.Equal(sim.Assigning.On(Id(7)).ToArray(), loaded.Assigning.On(Id(7)).ToArray());
            Assert.Equal(sim.Checksum(), loaded.Checksum());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

#if LOUM_NAMES
    [Fact]
    public void A_hot_reload_moving_a_kind_to_another_layer_sets_the_bits_from_the_jobs()
    {
        // Decision 513: the bits are saved by name, the layers the data's; a reload across a data edit sets them again.
        using var sim = New();
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Step();
        var moved = Load(
            AssigningTests
                .Text.Replace("layer: task, requires", "layer: urge, requires", StringComparison.Ordinal)
                .Replace(
                    "rest: { look: { name: \"Rest\" }, layer: urge",
                    "rest: { look: { name: \"Rest\" }, layer: task",
                    StringComparison.Ordinal
                )
        );

        using var reloaded = sim.Reload(moved, AddSystems).Sim!; // !: a dev load of data close enough

        Assert.Equal([Task], Bits(sim, 1));
        Assert.Equal([Urge], Bits(reloaded, 1));
        Assert.Equal(Urge, reloaded.Assigning.ActiveLayer(Id(1)));
    }
#endif

    [Fact]
    public void Jobs_on_both_layers_carry_on_across_a_load_as_in_the_run_that_saved_them_at_1_and_4_threads()
    {
        // Rests end, digs resume and walk back, after the load, as they would have without it.
        Assert.Empty(SaveKit.Continuation(Data, Played, AddSystems, ticks: 30));
        using var played = Played(threads: 1);
        for (var tick = 0; tick < 30; tick++)
            played.Step();
        Assert.True(played.Assigning.Of(Id(1), Urge).IsNone); // rested
        Assert.Equal(4, At(played, 1)); // back at its spot
    }

    // A run of jobs on both layers, at `threads`: digs at spots away from the dens, rests above some.
    private static Sim Played(int threads)
    {
        var sim = New(threads);
        sim.Send(0, new AssignDigger(Id(1), Id(9), Spot: 4));
        sim.Send(0, new AssignDigger(Id(2), Id(9), Spot: 2));
        sim.Send(0, new AssignDigger(Id(3), Id(8), Spot: 3));
        for (var tick = 0; tick < 6; tick++)
            sim.Step();
        sim.Send(0, new GoRest(Id(1), Id(7), 0));
        sim.Send(0, new GoRest(Id(4), Id(7), 1));
        sim.Step();
        sim.Send(0, new GoRest(Id(3), Id(6), 5));
        sim.Step();
        return sim;
    }

    // On the sim's thread, which an await would leave.
    private static void Save(Sim sim, string path)
    {
        using var capture = sim.Capture();
        capture.WriteAsync(path).GetAwaiter().GetResult();
    }

    // The job events of every tick, in order.
    private sealed class Moments(WatchSetup setup) : IWatcher
    {
        private readonly WatchReader<JobStarted> _started = setup.Events<JobStarted>();
        private readonly WatchReader<JobEnded> _ended = setup.Events<JobEnded>();

        public List<JobStarted> Started { get; } = [];

        public List<JobEnded> Ended { get; } = [];

        public void Watch(in Tick tick)
        {
            Started.AddRange(_started.Read().ToArray());
            Ended.AddRange(_ended.Read().ToArray());
        }
    }

    // The rejections of every tick, in order.
    private sealed class Rejections(WatchSetup setup, List<CommandRejected> into) : IWatcher
    {
        private readonly WatchReader<CommandRejected> _rejected = setup.Events<CommandRejected>();

        public void Watch(in Tick tick) => into.AddRange(_rejected.Read().ToArray());
    }

    [ConsoleHidden]
    internal readonly record struct AskBit(SimId Unit);

    // Asks SpawnSystem to set and to clear a layer's bit itself, which Assigning alone does; keeps the refusals.
    private sealed class BitAsker : ISystem, ICommandHandler<AskBit>
    {
        private readonly SpawnSystem _spawning;
        private readonly List<string> _refused;

        public BitAsker(SystemSetup setup, List<string> refused)
        {
            _spawning = setup.SpawnSystem();
            _refused = refused;
            setup.Handle(this);
        }

        public void Handle(in Tick tick, in Command<AskBit> command)
        {
            try
            {
                _spawning.Add<Active.Task>(command.Value.Unit);
            }
            catch (InvalidOperationException refused)
            {
                _refused.Add(refused.Message);
            }
            try
            {
                _spawning.Remove<Active.Task>(command.Value.Unit);
            }
            catch (InvalidOperationException refused)
            {
                _refused.Add(refused.Message);
            }
        }

        public void Run(in Tick tick) { }
    }
}
