using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;
using Loum.Tests.Support;
#if LOUM_NAMES && LOUM_EXPLORER
using System.Net;
using System.Net.Sockets;
using Loum.Interop;
#endif

namespace Loum.Tests.Core;

/// <summary>
/// A sim serving the Flecs Explorer (decisions 357 to 361): dev builds only, read-only, every
/// component field by field, every bitset by its bits' names, companions, stats and stack
/// sources by name; a sim serving ticks as one that doesn't.
/// </summary>
public sealed class SimExplorerTests
{
    // Grunts are orcs at 30 calm (raging); entering tense, each takes a stack of `scarred`.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families: { types: { brute: { traits: {} } } }
        factions:
          types:
            orc: { is: brute, traits: {}, shared: { average: [ calm.value ] } }
        units:
          types:
            grunt: { is: orc, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 30, decay: { amount: 1, every: 2s } } } }, on_enter_tense: [ add: { traits: [ scarred ] }, add: { stat: grit.value, amount: { min: 1, max: 9 }, chance: 50 } ] } }
        traits:
          types:
            calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
            grit: { stats: { value: { start: 20, max: 1000 } } }
            scarred: { modifiers: [ { stat: grit.value, flat: 10 } ] }
        """;

    private static readonly Loum.Authoring.GameData Data = TestSims.Load(Text);

    private static Sim New(int grunts = 1, int threads = 1) =>
        new(7, Data, SimStart.Empty.Spawn(Data.Find<UnitEntry>("grunt"), grunts), threads, rowsPerWorker: 1);

    private static Entity Key(Sim sim, string trait) =>
        sim.Content.KeyOf(Data.Stat(new Loum.Authoring.StatKey(trait, "value")));

    private static List<Entity> Units(Sim sim)
    {
        var units = new List<Entity>();
        using var query = sim.World.Query().With<SimId>(Access.Read).Build();
        foreach (var chunk in query)
            units.AddRange(chunk.Entities.ToArray());
        units.Sort((a, b) => sim.World.Get<SimId>(a).CompareTo(sim.World.Get<SimId>(b)));
        return units;
    }

    private static void Calm(Sim sim, int value)
    {
        var calm = Key(sim, "calm");
        foreach (var unit in Units(sim))
            sim.World.Set(unit, calm, new StatValue { Value = value });
    }

    [Fact]
    public void Each_bit_of_a_bitset_has_a_name_of_its_own()
    {
        // Decision 360: Flecs shows no value holding a bit it has no name for, nor names one twice.
        string[] names = ["calm", "", "calm", "bit_1", .. ValueEnumerable.Repeat("tense", 30)];

        var first = SimContent.FlagNames(names, 0);
        var second = SimContent.FlagNames(names, 1);

        Assert.Equal(["calm", "bit_1_2", "calm_2", "bit_1", "tense", "tense_2", "tense_3"], first[..7]);
        Assert.Equal(["tense", "tense_2", "", ""], second[..4]); // a field of its own; past the bits, unnamed
        Assert.Equal(32, second.Length);
    }

#if LOUM_NAMES && LOUM_EXPLORER
    [Fact]
    public void A_serving_sim_shows_units_stats_and_bits_by_name()
    {
        using var sim = New();
        sim.Step();
        Calm(sim, 5_000); // tense: a stack of `scarred`
        sim.Step();
        var port = ExplorerHttp.Open(p => sim.ServeExplorer(p));
        var unit = Units(sim)[0];

        var body = ExplorerHttp.Get(port, ExplorerHttp.Entity(unit.Id), sim.AnswerExplorer);
        var companion = ExplorerHttp.Get(port, "/entity/factions::orc::companion?values=true", sim.AnswerExplorer);
        var prefab = ExplorerHttp.Get(port, "/entity/units::grunt", sim.AnswerExplorer);

        Assert.Contains("\"Loum::Core::SimId\":{\"Value\":1}", body, StringComparison.Ordinal);
        Assert.Matches("\"\\(Loum::Core::GaugeZone,[^)]*\\)\":\\{\"Zone\":2\\}", body); // tense, the second zone: what it holds, its place from 1
        Assert.Contains("\"(Loum::Ecs::StatValue,stats::calm::value)\":{\"Value\":", body, StringComparison.Ordinal);
        Assert.Contains("\"(Loum::Core::Stacks,scarred::source_0)\":{\"Count\":1}", body, StringComparison.Ordinal);
        Assert.Contains("\"Loum::EffectTraits\":{\"bits_0\":\"scarred\"", body, StringComparison.Ordinal);
        Assert.Contains("\"Loum::Traits\":{\"bits_0\":\"", body, StringComparison.Ordinal);
        foreach (var bit in new[] { "calm", "grit", "tense", "scarred", "evaluated" })
            Assert.Contains(bit, Between(body, "\"Loum::SeenTraits\":", "}"), StringComparison.Ordinal);
        Assert.Contains("\"Loum::PassedMods\":{\"calm_value\":{\"value_flat\":0", companion, StringComparison.Ordinal);
        Assert.Contains("\"Loum::TemplateView\":{\"view\":{\"bits_0\":", companion, StringComparison.Ordinal);
        Assert.Contains("flecs.loum_spawned", prefab, StringComparison.Ordinal); // decision 45's mark, named
    }

    private static string Between(string text, string from, string to)
    {
        var start = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{from} in {text}");
        return text[start..text.IndexOf(to, start, StringComparison.Ordinal)];
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_sim_serving_ticks_as_one_that_doesnt(int threads)
    {
        // Decision 359: what reading the world does inside Flecs (a query made and freed, its
        // components described) changes nothing a tick computes. A flat name's colons are
        // escaped in Flecs' query language, which reads `::` as nothing it knows.
        using var served = New(grunts: 40, threads);
        using var plain = New(grunts: 40, threads);
        var port = ExplorerHttp.Open(p => served.ServeExplorer(p));
        foreach (var sim in new[] { served, plain })
        {
            for (var tick = 0; tick < 60; tick++)
            {
                if (tick % 20 == 10)
                    Calm(sim, 5_000 + (tick * 10)); // into tense: hooks, stacks, draws
                sim.Step();
                if (sim == served && tick % 15 == 0)
                {
                    _ = ExplorerHttp.Get(
                        port,
                        $"/query?expr={Uri.EscapeDataString(@"Loum\:\:Core\:\:SimId")}",
                        sim.AnswerExplorer
                    );
                    _ = ExplorerHttp.Get(port, ExplorerHttp.Entity(Units(sim)[tick % 40].Id), sim.AnswerExplorer);
                }
            }
        }

        Assert.Equal(Values(plain), Values(served));
    }

    // Every unit's every stat as read, in SimId order.
    private static List<int> Values(Sim sim)
    {
        var values = new List<int>();
        foreach (var unit in Units(sim))
        {
            foreach (var stat in new[] { "calm", "grit" })
            {
                values.Add(sim.World.GetStat(unit, Key(sim, stat)).Value);
            }
        }
        return values;
    }

    [Fact]
    public void Two_stats_written_alike_once_flat_each_show_under_a_name_of_their_own()
    {
        // `a_b.c` and `a.b_c` are both `a_b_c` as a member of what a type passes down, its sums and,
        // owned by a type below, what it counts of them.
        var data = TestSims.Load(
            Text.Replace(
                    "    scarred:",
                    "    a_b: { stats: { c: { start: 0 } } }\n    a: { stats: { b_c: { start: 0 } } }\n    scarred:",
                    StringComparison.Ordinal
                )
                .Replace(
                    "shared: { average: [ calm.value ] }",
                    "shared: { average: [ calm.value ], include: [ a_b, a ] }",
                    StringComparison.Ordinal
                )
        );
        using var sim = new Sim(7, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 1), 1);

        var port = ExplorerHttp.Open(p => sim.ServeExplorer(p));
        var orc = ExplorerHttp.Get(port, "/entity/factions::orc::companion?values=true", sim.AnswerExplorer);

        foreach (var member in new[] { "a_b_c", "a_b_c_2", "counted_a_b_c", "counted_a_b_c_2", "stacks_only_a_b_c_2" })
            Assert.Contains($"\"{member}\":", orc, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bit_whose_name_another_has_is_numbered_after_it()
    {
        // A grunt's trait keyed as the orc faction's entry bit, in the same flags field: Flecs names
        // each bit once, and shows no value holding a bit without one.
        var data = TestSims.Load(
            Text.Replace("    scarred:", "    is_factions_orc: {}\n    scarred:", StringComparison.Ordinal)
                .Replace(
                    "include: [ calm, grit ]",
                    "include: [ calm, grit, is_factions_orc ]",
                    StringComparison.Ordinal
                )
        );
        using var sim = new Sim(7, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 1), 1);
        var port = ExplorerHttp.Open(p => sim.ServeExplorer(p));

        var orc = View(ExplorerHttp.Get(port, "/entity/factions::orc::companion?values=true", sim.AnswerExplorer));
        var grunt = View(ExplorerHttp.Get(port, "/entity/units::grunt::companion?values=true", sim.AnswerExplorer));

        Assert.Equal(["is_factions_orc_2", "is_families_brute"], orc); // the entry's bit; the trait is the grunt's
        Assert.Contains("is_factions_orc", grunt);
        Assert.Contains("is_factions_orc_2", grunt);
    }

    // A companion's template view's first flags, by name.
    private static string[] View(string body)
    {
        const string From = "\"Loum::TemplateView\":{\"view\":{\"bits_0\":\"";
        var names = Between(body, From, "\",")[From.Length..].Split('|');
        Array.Sort(names, StringComparer.Ordinal);
        return names;
    }

    [Fact]
    public void A_bitset_past_what_one_struct_holds_shows_as_its_words()
    {
        // Past 16 words, 32 flags fields, Flecs' most members in a struct: the bitset is its words.
        // Each trait the grunt holds has a bit.
        string[] keys = [.. ValueEnumerable.Range(0, 1_100).Select(static i => $"many_{i}")];
        var data = TestSims.Load(
            Text.Replace(
                    "    scarred:",
                    string.Concat(keys.AsValueEnumerable().Select(static k => $"    {k}: {{}}\n").ToArray())
                        + "    scarred:",
                    StringComparison.Ordinal
                )
                .Replace(
                    "include: [ calm, grit ]",
                    $"include: [ calm, grit, {string.Join(", ", keys)} ]",
                    StringComparison.Ordinal
                )
        );
        using var sim = new Sim(7, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 1), 1);
        var port = ExplorerHttp.Open(p => sim.ServeExplorer(p));

        var body = ExplorerHttp.Get(port, ExplorerHttp.Entity(Units(sim)[0].Id), sim.AnswerExplorer);

        Assert.Contains("\"Loum::Traits\":{\"words\":[", body, StringComparison.Ordinal);
    }

    [Fact]
    public void A_ticking_sim_answers_at_the_end_of_each_step()
    {
        // Decision 357: a runner that only ticks still answers, between this tick and the next.
        using var sim = New();
        var port = ExplorerHttp.Open(p => sim.ServeExplorer(p));

        var (code, body) = ExplorerHttp.Send(port, HttpMethod.Get, "/entity/units::grunt", sim.Step);

        Assert.Equal(HttpStatusCode.OK, code);
        Assert.Contains("\"name\":\"units::grunt\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public void A_sim_whose_port_is_taken_serves_on_another_its_components_described_once()
    {
        using var sim = New();
        var taken = new TcpListener(IPAddress.Loopback, 0);
        taken.Start();
        try
        {
            var port = ((IPEndPoint)taken.LocalEndpoint).Port;
            var refused = Assert.Throws<InvalidOperationException>(() => sim.ServeExplorer(port));
            Assert.Contains($"Port {port} can't", refused.Message, StringComparison.Ordinal);
            Assert.False(sim.Serving);
        }
        finally
        {
            taken.Stop();
        }

        var other = ExplorerHttp.Open(p => sim.ServeExplorer(p)); // described on the first try: not again

        Assert.Contains(
            "\"Loum::Core::SimId\":{\"Value\":1}",
            ExplorerHttp.Get(other, ExplorerHttp.Entity(Units(sim)[0].Id), sim.AnswerExplorer),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_serving_sims_ticks_are_flecs_frames()
    {
        // Decisions 358 and 364: each tick of a serving sim is one of Flecs' frames, on the wall
        // clock; a sim not serving runs none. Counted, never timed: a busy machine slows the ticks,
        // it doesn't change how many there were (#103).
        const int Ticks = 40;
        using var wall = New(grunts: 10);
        using var game = New(grunts: 10);
        wall.Step(); // not serving yet: no frame
        var wallPort = ExplorerHttp.Open(p => wall.ServeExplorer(p));
        var gamePort = ExplorerHttp.Open(p => game.ServeExplorer(p, ExplorerClock.Sim));
        for (var tick = 0; tick < Ticks; tick++)
        {
            wall.Step();
            game.Step();
            Thread.Sleep(3); // a few of Flecs' 1/60 s slots filled on the wall clock, however fast the ticks
        }

        var summary = ExplorerHttp.Summary(wallPort, wall.AnswerExplorer);
        var onSimTime = ExplorerHttp.Summary(gamePort, game.AnswerExplorer);
        var stats = ExplorerHttp.Get(wallPort, "/stats/world?period=1s", wall.AnswerExplorer);

        // Copied as the last tick's frame ends, before Flecs counts it: every tick but the last.
        Assert.Equal(Ticks - 1, summary.GetProperty("frame_count").GetInt64());
        // Sim time's 40 ticks are 2 s of the data's, whatever they took (summed from floats); the
        // wall clock's are what they took, more or less, never those 2 s to the last digit (decision 372).
        Assert.Equal(2.0, onSimTime.GetProperty("simulation_time").GetDouble(), 1e-5);
        Assert.NotEqual(
            onSimTime.GetProperty("simulation_time").GetDouble(),
            summary.GetProperty("simulation_time").GetDouble()
        );
        Assert.True(ExplorerHttp.LastAverage(stats, "entities.count") > 10, stats);
    }

    [Fact]
    public void A_sim_on_sim_time_turns_flecs_windows_by_its_ticks()
    {
        // Decision 372: each tick is 1/20 s of the data's, whatever it takes.
        using var sim = New(grunts: 10);
        Assert.Throws<ArgumentOutOfRangeException>(() => sim.ServeExplorer(ExplorerHttp.FreePort(), (ExplorerClock)7));
        var port = ExplorerHttp.Open(p => sim.ServeExplorer(p, ExplorerClock.Sim));
        for (var tick = 0; tick < 20; tick++)
        {
            sim.Step();
            Thread.Sleep(3);
        }

        var stats = ExplorerHttp.Get(port, "/stats/world?period=1s", sim.AnswerExplorer);

        Assert.InRange(ExplorerHttp.Sampled(stats, "entities.count"), 55, 60); // 20 ticks: the whole second
    }

    [Fact]
    public void A_tick_under_a_microsecond_cant_time_flecs_frames()
    {
        // Decision 372: 0 µs would read as the wall clock, so sim time is refused rather than lost.
        var data = TestSims.Load(
            Text.Replace("ticks_per_second: 20", "ticks_per_second: 2000000", StringComparison.Ordinal)
                .Replace("every: 2s", "every: 1s", StringComparison.Ordinal)
        );
        using var sim = new Sim(7, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 1), 1);

        var refused = Assert.Throws<ArgumentOutOfRangeException>(() =>
            sim.ServeExplorer(ExplorerHttp.FreePort(), ExplorerClock.Sim)
        );

        Assert.Contains("under a microsecond", refused.Message, StringComparison.Ordinal);
        Assert.False(sim.Serving);
    }

    [Fact]
    public void A_serving_sim_whose_tick_fails_is_disposed_all_the_same()
    {
        // The failed tick leaves Flecs' frame open: freeing the world with it is fine.
        using var sim = New();
        sim.Add(static _ => new Thrower());
        _ = ExplorerHttp.Open(p => sim.ServeExplorer(p));

        Assert.Throws<TimeoutException>(sim.Step);
    }

    [Fact]
    public void A_frame_that_cant_open_leaves_the_sim_whole()
    {
        // A frame's error isn't the tick's: the sim isn't faulted, and ticks once the frame can open.
        using var sim = New();
        _ = ExplorerHttp.Open(p => sim.ServeExplorer(p));
        sim.World.BeginFrame(); // a frame open already: the tick's can't be

        Assert.Throws<LoumNativeException>(sim.Step);
        Assert.Equal(0, sim.Tick);

        sim.World.EndFrame();
        sim.Step();
        Assert.Equal(1, sim.Tick);
    }

    private sealed class Thrower : ISystem
    {
        public void Run(in Tick tick) => throw new TimeoutException("a system failed");
    }

    [Fact]
    public void A_sim_serves_once_and_frees_its_port_when_disposed()
    {
        var port = ExplorerHttp.FreePort();
        using (var sim = New())
        {
            Assert.False(sim.Serving);
            sim.AnswerExplorer(); // not serving: nothing to do
            sim.ServeExplorer(port);
            Assert.True(sim.Serving);
            Assert.Throws<InvalidOperationException>(() => sim.ServeExplorer(ExplorerHttp.FreePort()));
            Assert.Throws<ArgumentOutOfRangeException>(() => sim.ServeExplorer(0));
        }
        var again = new TcpListener(IPAddress.Loopback, port);
        again.Start(); // freed with its world
        again.Stop();
    }
#else
    [Fact]
    public void A_release_build_has_no_explorer()
    {
        using var sim = New();

        Assert.Throws<NotSupportedException>(() => sim.ServeExplorer(ExplorerHttp.FreePort()));
        Assert.False(sim.Serving);
    }
#endif
}
