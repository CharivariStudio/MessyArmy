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

    // Decision 388: Messy's systems, as a new game adds them.
    private static readonly Action<Sim> AddSystems = static sim => MessySystems.Add(sim, GameDataFileTests.Data);

    [Theory]
    [InlineData(1)]
    [InlineData(600)]
    public void The_real_data_continues_across_a_load_as_saved_and_reversed(int ticks)
    {
        Assert.Empty(SaveKit.Continuation(GameDataFileTests.Data, threads => Played(threads, ticks), AddSystems, 100));
    }

    [Fact]
    public void A_save_of_the_real_data_loaded_and_saved_again_is_the_same_file()
    {
        using var sim = Played(threads: 1, ticks: 600);

        Assert.Empty(SaveKit.RoundTrip(sim, GameDataFileTests.Data, AddSystems));
    }

    [Fact]
    public void No_two_names_of_the_real_data_read_alike()
    {
        using var sim = New();

        Assert.Empty(SaveKit.Duplicates(sim));
    }
}
