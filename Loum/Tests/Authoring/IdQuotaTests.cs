using Loum.Authoring;
using Loum.Tests.Core;
using Loum.Tests.Support;

namespace Loum.Tests.Authoring;

/// <summary>
/// Quotas (decision 502): a count of units per entry of one section, and <c>any</c>, units of any entry on top; read
/// with a number alone as <c>{ any: n }</c>, each count bounded, a key naming no entry left out with a warning; merged key
/// by key down a chain (decision 293), <c>any</c> one more key; <c>any</c> reserved in the section a quota names; filled
/// by units, the named entries first; the dump, the bake and the builder keeping whether <c>any</c> is written.
/// </summary>
public sealed class IdQuotaTests
{
    // The brutes' crew is 2 brutes and 3 of anyone, their start 1 mage and 4 points; every unit's start, 2 of anyone;
    // the grunt's own, a mage in its crew and a brute in its start; the shaman's, 5 of anyone in its crew.
    private const string Base = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: { sites: { crew: { brute: 2, any: 3 }, start: { families: { mage: 1 }, points: 4 } } } }
            mage: { traits: {} }
        factions:
          types:
            orc: { is: brute, traits: {} }
        units:
          traits:
            sites: { start: { families: { any: 2 } } }
          types:
            grunt: { is: orc, traits: { sites: { crew: { mage: 1 }, start: { families: { brute: 1 } } } } }
            shaman: { is: orc, traits: { sites: { crew: { any: 5 } } } }
        """;

    private const int GruntLine = 13;

    private static readonly GameData Loaded = TestSims.Load(Base);

    private static DataLoad Load(string text) =>
        GameData.Load([("data.yaml", text)], LoumGame.Definition, Path.Combine(Path.GetTempPath(), "loum-no-assets"));

    private static Diagnostic[] Of(string text, Severity severity) =>
        Load(text).Diagnostics.AsValueEnumerable().Where(d => d.Severity == severity).ToArray();

    private static string[] Messages(string text, Severity severity) =>
        Of(text, severity).AsValueEnumerable().Select(static d => d.Message).ToArray();

    private static SiteData Sites(GameData data, string unit)
    {
        Assert.True(data.Entry(data.Find<UnitEntry>(unit)).Traits.TryGet<SiteData>(out var sites));
        return sites;
    }

    private static SiteData FamilySites(GameData data, string family)
    {
        Assert.True(data.Entry(data.Find<FamilyEntry>(family)).Traits.TryGet<SiteData>(out var sites));
        return sites;
    }

    // A quota as the data writes it, its entries by key then its `any` where written: `brute: 2, any: 3`.
    private static string Counts(GameData data, IdQuota<FamilyEntry>? quota)
    {
        Assert.NotNull(quota);
        var counts = new List<string>();
        foreach (var (id, count) in quota)
            counts.Add($"{data.Key(id)}: {count}");
        if (quota.AnyWritten is { } any)
            counts.Add($"any: {any}");
        return counts.AsValueEnumerable().JoinToString(", ");
    }

    // The grunt's crew written as `crew`.
    private static string WithCrew(string crew) =>
        Base.Replace("sites: { crew: { mage: 1 },", $"sites: {{ crew: {crew},", StringComparison.Ordinal);

    // The shaman including the named traits `traits`, written after the base.
    private static string WithIncludes(string include, string traits) =>
        Base.Replace(
            "shaman: { is: orc, traits: { sites: { crew: { any: 5 } } } }",
            $"shaman: {{ is: orc, traits: {{ include: [ {include} ] }} }}",
            StringComparison.Ordinal
        ) + $"\ntraits:\n  types:\n{traits}";

    // One unit per family key, `-` for a unit whose chain reaches no family: `brute brute -`.
    private static Ref<FamilyEntry>[] Units(GameData data, string families) => Units<FamilyEntry>(data, families);

    // One unit per key of `TEntry`'s section, the first entry its chain reaches there; `-` for one reaching none.
    private static Ref<TEntry>[] Units<TEntry>(GameData data, string keys)
        where TEntry : struct, ISectionData<TEntry> =>
        keys.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .AsValueEnumerable()
            .Select(k => k == "-" ? default : data.Find<TEntry>(k).AsRef)
            .ToArray();

    // Critters inheriting from each other within their section (decision 502's amendment): recruit ← grunt ← veteran ←
    // elite, recruit ← scout, and a beast apart; `rules.herd` a quota of them, written as `HERD`.
    private const string Chains = """
        sim: { ticks_per_second: 20 }
        critters:
          types:
            recruit: {}
            grunt: { is: recruit }
            veteran: { is: grunt }
            elite: { is: veteran }
            scout: { is: recruit }
            beast: {}
        rules: { herd: HERD }
        """;

    private static GameData Herd(string quota) =>
        TestSims.Load(Chains.Replace("HERD", quota, StringComparison.Ordinal));

    private static bool HerdFilled(GameData data, string units) =>
        data.Settings<RuleSettings>().Herd!.FilledBy(Units<CritterEntry>(data, units)); // !: every test writes it

    private static GameDataBuilder Started()
    {
        var builder = new GameDataBuilder(LoumGame.Definition);
        builder.Settings(new SimSettings { TicksPerSecond = 20 });
        return builder;
    }

    [Fact]
    public void A_quota_is_read_with_its_entries_and_any()
    {
        var crew = FamilySites(Loaded, "brute").Crew;

        Assert.Equal("brute: 2, any: 3", Counts(Loaded, crew));
        Assert.Equal((1, 3L), (crew!.Count, crew.Any)); // !: written
    }

    [Fact]
    public void A_number_alone_is_a_quota_of_any()
    {
        var data = TestSims.Load(WithCrew("4"));

        Assert.Equal("brute: 2, any: 4", Counts(data, Sites(data, "grunt").Crew)); // its family's brutes merged in
    }

    [Fact]
    public void A_quota_not_writing_any_asks_for_none_on_top()
    {
        var data = TestSims.Load(
            Base.Replace("crew: { brute: 2, any: 3 }", "crew: { brute: 2 }", StringComparison.Ordinal)
        );

        Assert.Equal("brute: 2, mage: 1", Counts(data, Sites(data, "grunt").Crew));
        Assert.Equal(0, Sites(data, "grunt").Crew!.Any); // !: written
    }

    [Theory]
    [InlineData("{ mage: 0 }", "`mage` is 0: it's at least 1.")]
    [InlineData("{ any: 0 }", "`any` is 0: it's at least 1.")]
    [InlineData("0", "`crew` is 0: it's at least 1.")]
    [InlineData("{ any: 1.5 }", "`any` is 1.5: write a whole number.")]
    [InlineData(
        "[ mage ]",
        "`crew` is a map of ids in `families` to counts, `any` among them, or a number alone for `{ any: n }`."
    )]
    [InlineData(
        "mage", // one mage meant
        "`crew` is a map of ids in `families` to counts, `any` among them, or a number alone for `{ any: n }`."
    )]
    [InlineData(
        "\"mage\"", // quoted: still a word, never a number
        "`crew` is a map of ids in `families` to counts, `any` among them, or a number alone for `{ any: n }`."
    )]
    [InlineData("\"3\"", "`crew` is a number, not text: remove the quotes.")]
    public void A_count_out_of_its_bounds_or_a_quota_of_another_shape_is_an_error_at_its_line(
        string crew,
        string expected
    )
    {
        var error = Assert.Single(Of(WithCrew(crew), Severity.Error));

        Assert.Equal(expected, error.Message);
        Assert.Equal(GruntLine, error.Range.Line);
    }

    [Fact]
    public void A_key_naming_no_entry_is_a_warning_and_left_out()
    {
        var text = WithCrew("{ magee: 1, any: 1 }");

        var warning = Assert.Single(Of(text, Severity.Warning));
        Assert.Equal(
            "`magee` isn't in `families`: did you mean `mage`? This key is left out (decision 281).",
            warning.Message
        );
        Assert.Equal(GruntLine, warning.Range.Line);
        var data = Load(text).Data;
        Assert.NotNull(data);
        Assert.Equal("brute: 2, any: 1", Counts(data, Sites(data, "grunt").Crew));
    }

    [Fact]
    public void A_quota_merges_key_by_key_down_a_chain_any_one_more_key()
    {
        // The grunt's mage beside its family's brutes and `any`; the shaman's `any` over its family's.
        Assert.Equal("brute: 2, mage: 1, any: 3", Counts(Loaded, Sites(Loaded, "grunt").Crew));
        Assert.Equal("brute: 2, any: 5", Counts(Loaded, Sites(Loaded, "shaman").Crew));
    }

    [Fact]
    public void A_count_a_nearer_level_writes_again_wins()
    {
        var data = TestSims.Load(WithCrew("{ brute: 4, any: 1 }"));

        Assert.Equal("brute: 4, any: 1", Counts(data, Sites(data, "grunt").Crew));
    }

    [Fact]
    public void A_quota_in_a_block_merges_key_by_key_through_the_sections_block()
    {
        // The grunt's brute, its section's `any` and its family's mage; the points its family's.
        var start = Sites(Loaded, "grunt").Start!.Value; // !: written

        Assert.Equal("brute: 1, mage: 1, any: 2", Counts(Loaded, start.Families));
        Assert.Equal(4, start.Points);
    }

    [Fact]
    public void An_included_quota_merges_key_by_key_with_the_chains()
    {
        var data = TestSims.Load(WithIncludes("steady", "    steady: { sites: { crew: { mage: 2 } } }\n"));

        Assert.Equal("brute: 2, mage: 2, any: 3", Counts(data, Sites(data, "shaman").Crew));
    }

    // As an id map's (decision 298): the quota is one field, whichever keys each include writes.
    [Theory]
    [InlineData("{ brute: 1 }", "{ mage: 1 }")]
    [InlineData("{ any: 1 }", "{ any: 2 }")]
    public void Two_includes_writing_a_quota_collide_on_it(string first, string second)
    {
        var text = WithIncludes(
            "steady, eager",
            $"    steady: {{ sites: {{ crew: {first} }} }}\n    eager: {{ sites: {{ crew: {second} }} }}\n"
        );

        Assert.Equal(
            [
                "`steady` and `eager` both write `sites.crew`: write it in the entry itself, which wins over its includes.",
            ],
            Messages(text, Severity.Error)
        );
    }

    // Each section a quota names, wherever the quota is declared: a trait's field (families, templates), a field of a
    // block in a trait (factions), a one-block section's field (critters) or an effect's (gaits).
    [Theory]
    [InlineData("families", 6)]
    [InlineData("factions", 9)]
    [InlineData("critters", 17)]
    [InlineData("templates", 17)]
    [InlineData("gaits", 17)]
    public void An_entry_keyed_any_in_a_section_a_quota_names_is_an_error_at_its_key(string section, int line)
    {
        var text = section switch
        {
            "families" => Base.Replace(
                "    mage: { traits: {} }",
                "    mage: { traits: {} }\n    any: { traits: {} }",
                StringComparison.Ordinal
            ),
            "factions" => Base.Replace(
                "    orc: { is: brute, traits: {} }",
                "    orc: { is: brute, traits: {} }\n    any: { is: brute, traits: {} }",
                StringComparison.Ordinal
            ),
            "gaits" => $"{Base}\ngaits:\n  types:\n    any: {{ moves: walk }}\n",
            _ => $"{Base}\n{section}:\n  types:\n    any: {{}}\n",
        };

        var error = Assert.Single(Of(text, Severity.Error));

        Assert.Equal(
            $"`any` is a key of its own in a quota of `{section}`, units of any entry on top of the named ones (decision 502): name the entry otherwise.",
            error.Message
        );
        Assert.Equal(line, error.Range.Line);
    }

    [Fact]
    public void An_entry_keyed_any_in_a_section_no_quota_names_is_read()
    {
        var data = TestSims.Load(Base + "\n    any: { is: orc, traits: {} }\n");

        Assert.Equal("any", data.Key(data.Find<UnitEntry>("any")));
    }

    [Theory]
    [InlineData("brute mage brute mage mage mage")]
    [InlineData("brute brute brute brute brute mage")] // the brutes past their count count toward `any`
    [InlineData("brute brute mage - - -")] // as do units reaching no family
    [InlineData("mage brute mage brute mage mage mage")] // in any order, with more than enough
    public void A_quota_is_filled_by_its_named_entries_first_then_any_from_the_rest(string units)
    {
        Assert.True(Sites(Loaded, "grunt").Crew!.FilledBy(Units(Loaded, units))); // !: 2 brutes, a mage, 3 of anyone
    }

    [Theory]
    [InlineData("brute mage mage mage mage mage")] // one brute short
    [InlineData("brute brute brute brute brute")] // no mage
    [InlineData("brute brute mage mage mage")] // one short of `any`
    [InlineData("brute - mage - - -")] // enough units, but those reaching no family count toward `any` alone
    [InlineData("")]
    public void A_quota_isnt_filled_while_a_count_is_short(string units)
    {
        Assert.False(Sites(Loaded, "grunt").Crew!.FilledBy(Units(Loaded, units))); // !: 2 brutes, a mage, 3 of anyone
    }

    [Fact]
    public void An_empty_quota_is_filled_by_no_one()
    {
        var data = TestSims.Load(Base.Replace("crew: { brute: 2, any: 3 }", "crew: {}", StringComparison.Ordinal));

        Assert.True(FamilySites(data, "brute").Crew!.FilledBy([])); // !: written
    }

    [Fact]
    public void An_empty_quota_dumps_as_an_empty_map()
    {
        var data = TestSims.Load(Base.Replace("crew: { brute: 2, any: 3 }", "crew: {}", StringComparison.Ordinal));

        Assert.Contains("families.brute.traits.sites.crew: {}\n", data.Dump(), StringComparison.Ordinal);
    }

    // Decision 502 as amended on PR #289: a veteran that `is: grunt` fills a grunt's place as well as a veteran's.
    [Theory]
    [InlineData("{ grunt: 2, veteran: 1 }", "veteran veteran grunt", true)] // a veteran in each, the other a grunt
    [InlineData("{ grunt: 2, veteran: 1 }", "veteran grunt grunt", true)]
    [InlineData("{ grunt: 2, veteran: 1 }", "veteran grunt", false)]
    [InlineData("{ grunt: 2, veteran: 1 }", "veteran veteran veteran", true)]
    [InlineData("{ grunt: 2, veteran: 1, any: 1 }", "veteran veteran veteran", false)]
    [InlineData("{ grunt: 2, veteran: 1, any: 1 }", "veteran veteran veteran veteran", true)]
    public void A_veteran_fills_a_grunts_place(string quota, string units, bool filled)
    {
        Assert.Equal(filled, HerdFilled(Herd(quota), units));
    }

    // recruit ← grunt ← veteran ← elite: each fills its own place or any above it, the deeper places first.
    [Theory]
    [InlineData("{ recruit: 1, grunt: 1, veteran: 1 }", "veteran veteran veteran", true)]
    [InlineData("{ recruit: 1, grunt: 1, veteran: 1 }", "recruit grunt veteran", true)]
    [InlineData("{ recruit: 1, grunt: 1, veteran: 1 }", "grunt grunt veteran", true)] // a grunt in the recruit's place
    [InlineData("{ recruit: 1, grunt: 1, veteran: 1 }", "elite grunt recruit", true)] // an elite in the veteran's
    [InlineData("{ recruit: 1, grunt: 1, veteran: 1 }", "recruit recruit veteran", false)] // no one left for grunt
    [InlineData("{ recruit: 1, grunt: 1, veteran: 1 }", "veteran grunt", false)]
    [InlineData("{ recruit: 2, veteran: 1 }", "veteran veteran recruit", true)] // a key two levels up
    [InlineData("{ recruit: 2, veteran: 1 }", "grunt grunt veteran", true)]
    [InlineData("{ recruit: 2, veteran: 1 }", "grunt veteran", false)]
    public void Keys_at_several_levels_of_a_chain_are_shared_out_exactly(string quota, string units, bool filled)
    {
        Assert.Equal(filled, HerdFilled(Herd(quota), units));
    }

    // grunt and scout both inherit from recruit: each takes its own, and the recruit's place takes from either.
    [Theory]
    [InlineData("scout grunt", false)] // no one left for recruit
    [InlineData("scout grunt scout", true)]
    [InlineData("scout grunt veteran", true)] // the veteran a grunt, so a recruit
    [InlineData("scout scout recruit", false)] // no grunt
    [InlineData("recruit recruit recruit", false)]
    public void Sibling_keys_under_one_parent_each_take_their_own(string units, bool filled)
    {
        Assert.Equal(filled, HerdFilled(Herd("{ recruit: 1, scout: 1, grunt: 1 }"), units));
    }

    // A unit's chain goes up only: a recruit isn't a grunt, a beast nothing of the herd's, a unit with no critter none.
    [Theory]
    [InlineData("{ grunt: 1, any: 1 }", "recruit grunt", true)]
    [InlineData("{ grunt: 1, any: 1 }", "beast grunt", true)]
    [InlineData("{ grunt: 1, any: 1 }", "- grunt", true)]
    [InlineData("{ grunt: 1, any: 1 }", "recruit beast", false)]
    [InlineData("{ grunt: 2 }", "recruit grunt", false)]
    public void A_unit_reaching_no_key_counts_toward_any_alone(string quota, string units, bool filled)
    {
        Assert.Equal(filled, HerdFilled(Herd(quota), units));
    }

    [Theory]
    [InlineData("grunt grunt", true)] // the grunt past the grunts' count
    [InlineData("veteran elite", true)] // a veteran or an elite past it: each fills a grunt's place
    [InlineData("grunt", false)]
    public void Any_takes_the_units_past_a_keys_count(string units, bool filled)
    {
        Assert.Equal(filled, HerdFilled(Herd("{ grunt: 1, any: 1 }"), units));
    }

    [Fact]
    public void A_baked_quota_walks_the_chains_as_the_loaded_one()
    {
        var loaded = Herd("{ grunt: 2, veteran: 1, any: 1 }");
        var baked = BakeTests.Baked(loaded);

        string[] shares = ["veteran veteran veteran veteran", "veteran veteran veteran", "elite grunt grunt scout"];

        Assert.Equal(
            shares.AsValueEnumerable().Select(units => HerdFilled(loaded, units)).ToArray(),
            shares.AsValueEnumerable().Select(units => HerdFilled(baked, units)).ToArray()
        );
        Assert.Equal(
            [true, false, true],
            shares.AsValueEnumerable().Select(units => HerdFilled(baked, units)).ToArray()
        );
    }

    // Templates inheriting from each other, each level writing part of the pack's herd: the elite's, merged, is
    // `{ grunt: 2, veteran: 1 }` and still walks a unit's chain up the section.
    [Fact]
    public void A_quota_merged_down_a_chain_walks_the_chains_loaded_or_baked()
    {
        var loaded = TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            templates:
              types:
                recruit: { traits: { packs: { herd: { grunt: 2 } } } }
                grunt: { is: recruit }
                veteran: { is: grunt }
                elite: { is: veteran, traits: { packs: { herd: { veteran: 1 } } } }
            """
        );

        foreach (var data in new[] { loaded, BakeTests.Baked(loaded) })
        {
            var traits = data.Entry(data.Find<TemplateEntry>("elite")).Traits;
            Assert.NotNull(traits);
            Assert.True(traits.Value.TryGet<PackData>(out var pack));
            Assert.True(pack.Herd!.FilledBy(Units<TemplateEntry>(data, "veteran veteran grunt"))); // !: merged
            Assert.False(pack.Herd.FilledBy(Units<TemplateEntry>(data, "veteran grunt")));
        }
    }

    [Fact]
    public void A_quota_is_asked_once_its_data_is_whole()
    {
        var builder = Started();
        var families = builder.Section<FamilyEntry>(["brute"]);
        var quota = builder.IdQuota<FamilyEntry>([(families[0], 1)], null);

        var error = Assert.Throws<InvalidOperationException>(() => quota.FilledBy([families[0].AsRef]));

        Assert.Equal(
            "A quota of `families` is asked once its data is whole: build the data first (GameDataBuilder.Build).",
            error.Message
        );
        builder.Entry(families[0], new FamilyEntry());
        builder.Build();
        Assert.True(quota.FilledBy([families[0].AsRef]));
    }

    // Two sections whose `is` lead into each other, declared by hand past the generator: a ward's chain can leave its
    // section and come back to it.
    private struct WardEntry : ISectionData<WardEntry>
    {
        public Id<KeepEntry>? Is;

        public static SectionShape<WardEntry> Shape { get; } =
            new(
                "wards",
                single: false,
                [Field.Is<WardEntry, KeepEntry>(false, static (ref d, v) => d.Is = v, static (in d) => d.Is)]
            );
    }

    private struct KeepEntry : ISectionData<KeepEntry>
    {
        public Id<WardEntry>? Is;

        public static SectionShape<KeepEntry> Shape { get; } =
            new(
                "keeps",
                single: false,
                [Field.Is<KeepEntry, WardEntry>(false, static (ref d, v) => d.Is = v, static (in d) => d.Is)]
            );
    }

    [Fact]
    public void A_chain_leaving_the_section_and_coming_back_reaches_the_entries_it_comes_back_to()
    {
        var game = new GameDefinition(
            DataShapes.Combine(LoumGame.Definition.Shapes, new DataShapes([WardEntry.Shape, KeepEntry.Shape], [])),
            static _ => { },
            typeof(LoumGame)
        );
        var builder = new GameDataBuilder(game);
        builder.Settings(new SimSettings { TicksPerSecond = 20 });
        var wards = builder.Section<WardEntry>(["inner", "outer"]);
        var keeps = builder.Section<KeepEntry>(["gate"]);
        builder.Entry(wards[0], new WardEntry { Is = keeps[0] }); // inner → gate → outer
        builder.Entry(keeps[0], new KeepEntry { Is = wards[1] });
        builder.Entry(wards[1], new WardEntry());
        var quota = builder.IdQuota<WardEntry>([(wards[1], 1)], null);
        builder.Build();

        Assert.True(quota.FilledBy([wards[0].AsRef])); // the inner ward is an outer one, through the gate
    }

    // The bake's builder takes a chain that loops, which `check` refuses: asked, the quota still answers.
    [Fact]
    public void A_quota_over_a_chain_that_loops_still_answers()
    {
        var builder = Started();
        var critters = builder.Section<CritterEntry>(["a", "b"]);
        builder.Entry(critters[0], new CritterEntry { Is = critters[1] });
        builder.Entry(critters[1], new CritterEntry { Is = critters[0] });
        var quota = builder.IdQuota<CritterEntry>([(critters[0], 1), (critters[1], 1)], null);
        builder.Build();

        Assert.True(quota.FilledBy([critters[0].AsRef, critters[0].AsRef])); // each reaches the other
        Assert.False(quota.FilledBy([critters[0].AsRef]));
    }

    [Fact]
    public void A_count_below_zero_asks_for_none()
    {
        var builder = Started();
        var families = builder.Section<FamilyEntry>(["brute"]);
        var none = builder.IdQuota<FamilyEntry>([(families[0], -2)], -1);
        var one = builder.IdQuota<FamilyEntry>([(families[0], 1)], -1);
        builder.Entry(families[0], new FamilyEntry());
        builder.Build();

        Assert.True(none.FilledBy([]));
        Assert.False(one.FilledBy([])); // a count above 0 still asks
    }

    [Fact]
    public void The_dump_writes_any_after_the_entries_and_only_where_written()
    {
        var dump = Loaded.Dump();

        Assert.Contains(
            "families.brute.traits.sites.crew.brute: 2\nfamilies.brute.traits.sites.crew.any: 3\n",
            dump,
            StringComparison.Ordinal
        );
        Assert.Contains("units.grunt.traits.sites.crew.mage: 1\n", dump, StringComparison.Ordinal);
        Assert.DoesNotContain("units.grunt.traits.sites.crew.any", dump, StringComparison.Ordinal);
        Assert.Contains("units.shaman.traits.sites.crew.any: 5\n", dump, StringComparison.Ordinal);
    }

    [Fact]
    public void The_bake_keeps_each_levels_quota_and_whether_it_writes_any()
    {
        var baked = BakeTests.Baked(Loaded);

        Assert.Equal(Loaded.Dump(), baked.Dump());
        // Merged after the bake as after the load: the grunt's `any` its family's, the shaman's its own.
        Assert.Equal("brute: 2, mage: 1, any: 3", Counts(baked, Sites(baked, "grunt").Crew));
        Assert.Equal("brute: 2, any: 5", Counts(baked, Sites(baked, "shaman").Crew));
        Assert.Equal("brute: 1, mage: 1, any: 2", Counts(baked, Sites(baked, "grunt").Start!.Value.Families)); // !: written
    }

    [Fact]
    public void A_builders_quota_names_each_entry_once()
    {
        var builder = Started();
        var families = builder.Section<FamilyEntry>(["brute"]);

        var error = Assert.Throws<ArgumentException>(() =>
            builder.IdQuota<FamilyEntry>([(families[0], 1), (families[0], 2)], null)
        );

        Assert.Equal("A quota of `families` names an entry twice. (Parameter 'items')", error.Message);
    }

    [Fact]
    public void A_builder_refuses_a_quota_another_builder_made()
    {
        var builder = Started();
        builder.Section<FamilyEntry>(["brute"]);
        var other = Started();
        var foreign = other.IdQuota<FamilyEntry>([(other.Section<FamilyEntry>(["brute"])[0], 1)], null);

        var crew = Assert.Throws<ArgumentException>(() => builder.Trait(new SiteData { Crew = foreign }));
        var start = Assert.Throws<ArgumentException>(() =>
            builder.Trait(new SiteData { Start = new CrewBlock { Families = foreign } })
        );

        Assert.Equal("`sites.crew` names an id or a stat that isn't this builder's. (Parameter 'value')", crew.Message);
        Assert.Equal(
            "`sites.start` names an id or a stat that isn't this builder's. (Parameter 'value')",
            start.Message
        );
    }
}

/// <summary>Asking a quota allocates nothing (C# rule X5), so a system may ask it every tick (decision 502).</summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class IdQuotaAllocationTests
{
    [Fact]
    public void Asking_a_quota_allocates_nothing()
    {
        // Critters inheriting from each other, so each unit's chain is walked up its section.
        var data = TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            critters:
              types:
                recruit: {}
                grunt: { is: recruit }
                veteran: { is: grunt }
                elite: { is: veteran }
            rules: { herd: { grunt: 2, veteran: 1, any: 1 } }
            """
        );
        var quota = data.Settings<RuleSettings>().Herd!; // !: written just above
        Ref<CritterEntry>[] units =
        [
            data.Find<CritterEntry>("elite").AsRef,
            data.Find<CritterEntry>("veteran").AsRef,
            data.Find<CritterEntry>("veteran").AsRef,
            data.Find<CritterEntry>("recruit").AsRef,
            default,
        ];
        var filled = false;

        AllocationGuard.AssertNone(() => filled = quota.FilledBy(units));

        Assert.True(filled);
    }
}
