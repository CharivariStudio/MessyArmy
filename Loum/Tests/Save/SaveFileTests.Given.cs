using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;

namespace Loum.Tests.Save;

/// <summary>
/// What a template gave its units at the save (decision 423), against what it gives now: lost in play, new to the
/// template, or no longer given. And a key a value names gone (decision 424).
/// </summary>
public sealed partial class SaveFileTests
{
    private static readonly (string, string) CubsProud = ("include: [ calm, grit ]", "include: [ calm, grit, pride ]");

    private const string PrideValue = "Loum::Ecs::StatValue of key traits.pride.value";

    private static bool Proud(Sim sim, long cub, GameData data) =>
        sim.World.Has<StatValue>(Cub(sim, cub), sim.Content.KeyOf(data.Stat(new StatKey("pride", "value"))));

    // Every cub asleep, so its group differs from its template's spawn and spawns shaped (#94).
    private static void AllAsleep(Sim sim)
    {
        for (var id = 1; id <= 8; id++)
            sim.World.Add<Asleep>(Cub(sim, id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_stat_newly_given_by_a_template_is_kept_as_its_spawn_gave_it(bool shaped)
    {
        SavedAt(20, play: shaped ? AllAsleep : null);
        var edited = Edited(CubsProud); // pride, the wolves' already, now a cub's too
        var groups = SaveLoader.GroupsShaped;

        var load = Tolerant("a.sav", edited);

        Assert.True(load.Sim is not null, $"Refused: {load.Refusal} {load.Subject}");
        using var loaded = load.Sim;
        Assert.Equal(groups + (shaped ? 1 : 0), SaveLoader.GroupsShaped);
        Assert.True(Proud(loaded, 1, edited));
        Assert.Equal(
            500,
            loaded
                .World.Get<StatValue>(Cub(loaded, 1), loaded.Content.KeyOf(edited.Stat(new StatKey("pride", "value"))))
                .Value
        );
        Noted(load, new LoadNote(LoadChange.New, LoadItem.Given, PrideValue, "beasts.cub", 8));
        Steps(loaded, 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_stat_a_template_no_longer_gives_is_taken_off_though_still_in_the_data(bool shaped)
    {
        var before = Edited(CubsProud);
        SavedAt(20, before, play: shaped ? AllAsleep : null);

        var load = Tolerant("a.sav", Data); // pride still the wolves'

        Assert.True(load.Sim is not null, $"Refused: {load.Refusal} {load.Subject}");
        using var loaded = load.Sim;
        Assert.False(Proud(loaded, 1, Data));
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Given, PrideValue, "beasts.cub", 8));
        Steps(loaded, 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_a_unit_lost_in_play_stays_lost_whatever_its_template_gives_now(bool shaped)
    {
        SavedAt(
            20,
            play: sim =>
            {
                if (shaped)
                    AllAsleep(sim);
                sim.World.Remove<Nest>(Cub(sim, 2)); // a column its template gives, lost
            }
        );

        var load = Tolerant("a.sav", Edited(CubsProud));

        Assert.True(load.Sim is not null, $"Refused: {load.Refusal} {load.Subject}");
        using var loaded = load.Sim;
        Assert.False(loaded.World.Has<Nest>(Cub(loaded, 2)));
        Assert.True(loaded.World.Has<Nest>(Cub(loaded, 3)));
        Assert.DoesNotContain(load.Report, static n => n.Item == LoadItem.Given && n.Key == "Loum::TestGame::Nest");
    }

    [Fact]
    public void A_save_says_what_each_template_gave()
    {
        SavedAt(2);

        var header = HeaderOf("a.sav");

        var template = Assert.Single(header.Templates);

        Assert.Equal("prefab beasts.cub", CellName(header, template.Template));
        Assert.Contains(template.Columns, c => header.Components[c.Component].Name == "Loum::TestGame::Nest");
        Assert.Contains(template.Columns, c => header.Components[c.Component].Name == "Loum::Core::SimId");
        Assert.Contains(template.Relationships, r => header.Relationships[r.Relationship] == "Loum::Type");
    }

    // ---------- decision 424: a key gone

    // A save whose cub 1's nest and every Hatched name a key of PlaceEntry's this build hasn't; and how many Hatched.
    private (string Path, long Hatched) WithAPlaceGone()
    {
        SavedAt(TickWithEvents);
        var header = HeaderOf("a.sav");
        var all = AllBlocks(header);
        var nest = Column(header, "Loum::TestGame::Nest");
        var place = KindPlace(header, "Loum::TestGame::Hatched");
        var hatched = header.Events.AsValueEnumerable().First(e => e.Kind == place);
        Assert.True(hatched.Rows > 0);
        // A key of PlaceEntry's this build hasn't, named by cub 1's nest and by every Hatched.
        var nests = RawBlock(InFolder("a.sav"), nest.Blocks[0]);
        BitConverter.TryWriteBytes(nests.AsSpan(0, 4), 3);
        var hatches = RawBlock(InFolder("a.sav"), hatched.Blocks[0]);
        for (var at = 0; at < hatches.Length; at += 24)
            BitConverter.TryWriteBytes(hatches.AsSpan(at + 16, 4), 3);
        var path = Forged(
            InFolder("a.sav"),
            "gone.sav",
            static h =>
                h with
                {
                    ContentHash = h.ContentHash + 1, // other data
                    RefKeys =
                    [
                        .. h
                            .RefKeys.AsValueEnumerable()
                            .Select(static k =>
                                k.Target == "Loum.TestGame.PlaceEntry"
                                    ? k with
                                    {
                                        Keys = [.. k.Keys, SavedText.Of("places.gone")],
                                    }
                                    : k
                            ),
                    ],
                },
            blocks =>
            {
                blocks[Array.IndexOf(all, nest.Blocks[0])] = CompressedRows(nests);
                blocks[Array.IndexOf(all, hatched.Blocks[0])] = CompressedRows(hatches);
                return blocks;
            }
        );
        return (path, hatched.Rows);
    }

    [Fact]
    public void A_value_naming_a_key_gone_is_none()
    {
        var (path, _) = WithAPlaceGone();

        var load = Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data));

        Assert.True(load.Sim is not null, $"Refused: {load.Refusal} {load.Subject}");
        using var loaded = load.Sim;
        Assert.True(loaded.World.Get<Nest>(Cub(loaded, 1)).Home.IsNone);
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Key, "places.gone", "Loum.TestGame.PlaceEntry", 1));
    }

    [Fact]
    public void An_event_naming_a_key_gone_is_dropped()
    {
        var (path, hatched) = WithAPlaceGone();

        var load = Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data));

        Assert.True(load.Sim is not null, $"Refused: {load.Refusal} {load.Subject}");
        using var loaded = load.Sim;
        Noted(
            load,
            new LoadNote(LoadChange.Dropped, LoadItem.Event, "Loum::TestGame::Hatched", "places.gone", hatched)
        );
    }

    // ---------- what a forged header says of its templates

    private static SimLoad TolerantOf(string path) =>
        Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data));

    [Fact]
    public void A_unit_group_whose_template_the_save_says_nothing_of_is_a_forged_header()
    {
        SavedAt(2);
        var path = FromAnotherBuild(static h => h with { Templates = [] });

        RefusedAndFreed(SaveRefusal.HeaderCorrupt, () => TolerantOf(path));
    }

    [Fact]
    public void A_template_listed_twice_is_a_forged_header()
    {
        SavedAt(2);
        var path = FromAnotherBuild(static h => h with { Templates = [.. h.Templates, h.Templates[0]] });

        RefusedAndFreed(SaveRefusal.HeaderCorrupt, () => TolerantOf(path));
    }

    [Fact]
    public void A_templates_entry_naming_no_prefab_is_a_forged_header()
    {
        SavedAt(2);
        var path = FromAnotherBuild(static h =>
            h with
            {
                Templates = [h.Templates[0] with { Template = -(Place(h, "companion beasts.cub") + 1L) }],
            }
        );

        RefusedAndFreed(SaveRefusal.HeaderCorrupt, () => TolerantOf(path));
    }

    [Fact]
    public void A_name_reading_as_a_prefabs_but_not_written_as_one_is_a_forged_header()
    {
        SavedAt(2);
        var path = FromAnotherBuild(static h =>
            h with
            {
                Entities =
                [
                    .. h
                        .Entities.AsValueEnumerable()
                        .Select(e => e.Whole(h.Keys) == "prefab beasts.cub" ? SavedText.Of("prefab beasts.cub") : e),
                ],
            }
        );

        RefusedAndFreed(SaveRefusal.HeaderCorrupt, () => TolerantOf(path));
    }

    [Fact]
    public void A_file_of_an_older_format_is_refused_before_its_header_is_read()
    {
        SavedAt(2);
        var bytes = File.ReadAllBytes(InFolder("a.sav"));
        Assert.Null(SaveFormat.CheckPrefix(bytes, bytes.Length, out _));

        BitConverter.TryWriteBytes(bytes.AsSpan(8, 4), SaveFormat.Oldest - 1); // format 4 is still read (#142)

        Assert.Equal(SaveRefusal.OlderFormat, SaveFormat.CheckPrefix(bytes, bytes.Length, out _));
    }
}
