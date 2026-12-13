using Loum.Authoring;
using Messy.Game;
using Messy.Game.Traits;
using Messy.Tests.Game;

namespace Messy.Tests.Data;

/// <summary>
/// A need's thresholds in the data (decision 513): each zone's <c>interrupts</c>, its short form <c>interrupts: work</c>,
/// on a zone's trait though a zone's traits otherwise hold lines alone, since the game's code reads it from the data and
/// nothing is baked; and a quirk's <c>interrupts_at</c>, each need's zones by level, checked against the need when the
/// sim is built.
/// </summary>
public sealed class InterruptDataTests
{
    private static GameData Data => GameDataFileTests.Data;

    [Fact]
    public void Each_zone_says_what_it_interrupts_its_short_form_read_as_its_field()
    {
        Interruption? Of(string zone) => Data.NamedTrait<InterruptData>(Data.Find<TraitEntry>(zone))?.Level;

        Assert.Equal(
            (Interruption.Order, Interruption.Work, (Interruption?)null),
            (Of("starving"), Of("hungry"), Of("fed"))
        );
        Assert.Equal((Interruption.Order, Interruption.Work), (Of("exhausted"), Of("tired")));
    }

    [Fact]
    public void A_quirk_moves_a_needs_levels_by_zone()
    {
        var data = NeedLayerTests.Data;
        var lazy = data.NamedTraitItems<InterruptsAtData>(data.Find<TraitEntry>("lazy")).ToArray();
        var diligent = data.NamedTraitItems<InterruptsAtData>(data.Find<TraitEntry>("diligent")).ToArray();

        Assert.Equal("sleep", data.Key(Assert.Single(lazy).Key));
        Assert.Equal(("tired", (string?)null), (data.Key(lazy[0].Data.Order!), Key(data, lazy[0].Data.Work))); // !: written
        Assert.Equal(
            ((string?)null, "exhausted"),
            (Key(data, diligent[0].Data.Order), data.Key(diligent[0].Data.Work!))
        ); // !: written
        Assert.Empty(data.NamedTraitItems<InterruptsAtData>(data.Find<TraitEntry>("sleep")).ToArray());
    }

    private static string? Key(GameData data, Id<TraitEntry>? id) => id is null ? null : data.Key(id);

    [Fact]
    public void A_keyed_trait_read_as_one_value_or_the_other_way_round_is_refused()
    {
        var sleep = Data.Find<TraitEntry>("sleep");

        Assert.Throws<InvalidOperationException>(() => Data.NamedTrait<InterruptsAtData>(sleep));
        Assert.Throws<InvalidOperationException>(() => Data.NamedTraitItems<InterruptData>(sleep).Length);
    }

    [Fact]
    public void A_level_the_data_doesnt_have_is_an_error_at_its_line()
    {
        var load = MovementTests.LoadText(
            NeedLayerTests.Text.Replace(
                "exhausted: { from: 0, interrupts: order }",
                "exhausted: { from: 0, interrupts: often }",
                StringComparison.Ordinal
            )
        );

        var error = Assert.Single(load.Diagnostics, static d => d.Severity == Severity.Error);
        Assert.Equal(37, error.Range.Line); // `exhausted:`'s
        Assert.Contains("`level` is `work` or `order`", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "lazy: { interrupts_at: { sleep: { order: tired } } }",
        "lazy: { interrupts_at: { lazy: { order: tired } } }",
        "moves `lazy`, which is no need"
    )]
    [InlineData(
        "lazy: { interrupts_at: { sleep: { order: tired } } }",
        "lazy: { interrupts_at: { sleep: { order: lazy } } }",
        "names `lazy`, which is no zone of `sleep`"
    )]
    public void A_quirk_naming_no_need_or_another_needs_zone_is_refused_when_the_sim_is_built(
        string written,
        string wrong,
        string said
    )
    {
        var data =
            MovementTests.LoadText(NeedLayerTests.Text.Replace(written, wrong, StringComparison.Ordinal)).Data
            ?? throw new InvalidOperationException("The edit keeps the data whole.");

        var refused = Assert.Throws<InvalidOperationException>(() => NeedLayerTests.New(data));

        Assert.Contains(said, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_lists_neither_as_a_trait_with_no_bake()
    {
        var (code, output) = Loum.TestSupport.DataKit.Check(
            GameDataFileTests.Folder,
            LoumGame.Definition,
            Path.Combine(GameDataFileTests.Root, "Messy", "Art")
        );

        Assert.True(code == 0, output);
        Assert.DoesNotContain("interrupts", output, StringComparison.Ordinal);
    }
}
