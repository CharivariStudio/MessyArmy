using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// What a save of Messy holds (decisions 376 and 394): Messy calls Loum's test kit as any game does, on
/// its real data and its own schema snapshot.
/// </summary>
public sealed class SaveSchemaTests
{
    private static Sim New() => New(GameDataFileTests.Data);

    private static Sim New(GameData data)
    {
        var factions = new HashSet<Id<FactionEntry>> { data.Id(Factions.Goblin), data.Id(Factions.Orc) };
        var sim = new Sim(1, data, MessyStart.Of(data, factions));
        MessySystems.Add(sim, data);
        return sim;
    }

    [Fact]
    public Task The_schema_is_a_snapshot_of_every_field_stream_and_reader()
    {
        using var sim = New();

        return Verify(SaveKit.Schema(sim));
    }

    [Fact]
    public void The_baked_content_is_described_as_the_YAML_load_is()
    {
        using var loaded = New();
        using var baked = New(BakedContent.Data);

        Assert.Equal(SaveKit.Schema(loaded), SaveKit.Schema(baked));
        Assert.Equal(SaveKit.Names(loaded), SaveKit.Names(baked));
    }

    [Fact]
    public void Every_field_list_is_what_the_runtime_lays_out()
    {
        using var sim = New();

        Assert.Empty(SaveKit.Layouts(sim));
    }

    [Fact]
    public void A_template_doesnt_change_in_play()
    {
        Assert.Empty(SaveKit.TemplateChanges(New, ticks: 600));
    }

    // Messy's start on its real data at that many threads, split from 4 rows a worker past one, played `ticks` ticks,
    // every unit sent across the map at the start and again 20 ticks before the end, so units walk across the save.
    private static Sim Played(int threads, int ticks)
    {
        var sim = MovementTests.New(threads: threads);
        var ids = MovementTests.Ids(sim);
        MovementTests.Send(sim, ids, turn: 0);
        for (var tick = 0; tick < ticks; tick++)
        {
            if (tick == ticks - 20)
                MovementTests.Send(sim, ids, turn: 1);
            sim.Step();
        }
        return sim;
    }

    [Fact]
    public void The_units_played_across_a_save_have_a_search_in_flight_or_are_between_two_waypoints_then()
    {
        // What the continuations below save. After one tick, every unit ordered and standing, its first waypoint
        // asked and still to come (decision 415): a search in flight each.
        using (var sim = Played(threads: 1, ticks: 1))
        {
            var units = MovementTests.Look.On(sim).Units();
            Assert.All(
                units,
                static unit =>
                    Assert.Equal(
                        (1L + MovementTests.Delay, unit.At, 0),
                        (unit.Walk.Due, unit.Walk.Next, unit.Walk.Left)
                    )
            );
            Assert.All(units, static unit => Assert.NotEqual(unit.At, unit.Walk.Goal));
        }
        // After 600, units walking, each to a waypoint that isn't its goal yet.
        using (var sim = Played(threads: 1, ticks: 600))
        {
            var units = MovementTests.Look.On(sim).Units();
            var onTheirWay = units
                .AsValueEnumerable()
                .Count(static unit => unit.At != unit.Walk.Next && unit.Walk.Next != unit.Walk.Goal);
            Assert.True(onTheirWay >= 3, $"{onTheirWay} of {units.Length} units mid-route after 600 ticks");
        }
    }

    // Decision 388: Messy's systems, as a new game adds them, on the data the units played on, `MovementTests`': the real
    // data with its units as points (#213); RealDataBodyTests saves and loads the real data's bodies.
    private static readonly Action<Sim> AddSystems = static sim => MessySystems.Add(sim, GameDataFileTests.Points);

    [Theory]
    [InlineData(1)]
    [InlineData(600)]
    public void The_real_data_continues_across_a_load_as_saved_and_reversed(int ticks)
    {
        Assert.Empty(
            SaveKit.Continuation(GameDataFileTests.Points, threads => Played(threads, ticks), AddSystems, 100)
        );
    }

    [Fact]
    public void A_save_of_the_real_data_loaded_and_saved_again_is_the_same_file()
    {
        using var sim = Played(threads: 1, ticks: 600);

        Assert.Empty(SaveKit.RoundTrip(sim, GameDataFileTests.Points, AddSystems));
    }

    // A note of the report, whatever it counts.
    private static void Noted(SimLoad load, LoadNote note) =>
        Assert.Contains(load.Report, n => (n with { Count = 0 }) == note);

    // On the sim's thread: an await would come back on another, which the sim refuses.
    private static void Write(SaveData capture, string path) => capture.WriteAsync(path).GetAwaiter().GetResult();

    [Fact]
    public void A_save_of_the_real_data_loads_across_a_zone_inserted_and_ticks_on()
    {
        var folder = Directory.CreateTempSubdirectory("messy-save-");
        try
        {
            var saved = Path.Combine(folder.FullName, "a.sav");
            using (var sim = Played(threads: 1, ticks: 600))
            using (var capture = sim.Capture())
                Write(capture, saved);
            // A zone inside dissatisfied: every later zone and trait at another place, a bit and a key new.
            const string Neutral = "            neutral: { from: 40,";
            var text = GameDataFileTests.Text("traits.yaml");
            Assert.Contains(Neutral, text, StringComparison.Ordinal);
            var data = Directory.CreateDirectory(Path.Combine(folder.FullName, "data"));
            GameDataFileTests.WriteData(
                data.FullName,
                (
                    "traits.yaml",
                    text.Replace(
                        Neutral,
                        "            upset: { from: 25, look: { name: Upset, description: \"\" } }\n" + Neutral,
                        StringComparison.Ordinal
                    )
                )
            );
            var edited = GameData.LoadFolder(
                data.FullName,
                LoumGame.Definition,
                Path.Combine(GameDataFileTests.Root, "Messy", "Art")
            );
            Assert.True(edited.Data is not null, string.Join("\n", edited.Diagnostics));

            var load = Sim.Load(saved, edited.Data, SaveCheck.Tolerant, AddSystems);

            using var loaded =
                load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");
            Noted(load, new LoadNote(LoadChange.New, LoadItem.Zone, "traits.upset", "traits.happiness.value"));
            for (var tick = 0; tick < 100; tick++)
                loaded.Step();
            Assert.Equal(700, loaded.Tick);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void No_two_names_of_the_real_data_read_alike()
    {
        using var sim = New();

        Assert.Empty(SaveKit.Duplicates(sim));
    }
}
