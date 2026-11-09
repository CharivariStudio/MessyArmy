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
        return new Sim(1, data, MessyStart.Of(data, factions));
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

    [Fact]
    public void No_two_names_of_the_real_data_read_alike()
    {
        using var sim = New();

        Assert.Empty(SaveKit.Duplicates(sim));
    }
}
