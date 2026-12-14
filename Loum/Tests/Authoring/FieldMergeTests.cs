using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Core;
using Loum.Values;

namespace Loum.Tests.Authoring;

/// <summary>
/// Traits merged field by field (decisions 278 and 292 to 295): a value written lower takes the
/// fields it doesn't write from its includes, its section's block and its <c>is</c> chain; a rate
/// is one value, a map keyed by ids or names merges key by key; two includes collide only on a
/// field; a required field may come from any level, an error only when none writes it; the game's
/// code and the prefab read what an entry holds, whole; the dump and the bake keep what each
/// level writes.
/// </summary>
public sealed class FieldMergeTests
{
    // The orcs' calm starts at 50 % and loses 1 % a second; the grunt starts it at 70 %. Every unit's
    // stamina comes from the units' block; the grunt raises its max. The brutes keep stocks.
    private const string Base = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: { mobile: { speed: 2 }, stocks: { size: 3, kept: { grunt: 1, shaman: 2 }, grades: { low: 1, high: 9 } } } }
        factions:
          types:
            orc: { is: brute, traits: { moods: { calm: { start: 50, decay: { amount: 1, every: 1s } } } } }
        units:
          traits:
            vitals: { stamina: { start: 100, max: 100, decay: { amount: 1, every: 1s } } }
          types:
            grunt: { is: orc, traits: { moods: { calm: { start: 70 } }, vitals: { stamina: { max: 200 } }, stocks: { kept: { shaman: 5 }, grades: { mid: 4, high: 7 } } } }
            shaman: { is: orc, traits: {} }
        traits:
          types:
            calming: { moods: { calm: { decay: { amount: 3, every: 1s } } } }
            soothing: { moods: { calm: { decay: { amount: 4, every: 1s } } } }
            serene: { moods: { calm: { start: 90 } } }
            stamina: { vitals: { stamina: {} } }
        """;

    private static readonly GameData Loaded = TestSims.Load(Base);

    private static DataLoad Load(string text) =>
        GameData.Load([("data.yaml", text)], LoumGame.Definition, Path.Combine(Path.GetTempPath(), "loum-no-assets"));

    private static string[] Errors(string text) =>
        Load(text)
            .Diagnostics.AsValueEnumerable()
            .Where(static d => d.Severity == Severity.Error)
            .Select(static d => d.Message)
            .ToArray();

    private static T Keyed<T>(GameData data, TraitBlock traits, string key)
        where T : struct, ITraitData<T>
    {
        foreach (var (each, value) in traits.Keyed<T>())
        {
            if (data.Key(each) == key)
                return value;
        }

        throw new InvalidOperationException($"No {key}.");
    }

    private static TraitBlock Unit(GameData data, string unit) => data.Entry(data.Find<UnitEntry>(unit)).Traits;

    [Fact]
    public void A_value_written_lower_takes_the_fields_it_doesnt_write_from_its_chain()
    {
        var calm = Keyed<MoodData>(Loaded, Unit(Loaded, "grunt"), "calm");
        var orcs = Keyed<MoodData>(Loaded, Loaded.Entry(Loaded.Find<FactionEntry>("orc")).Traits, "calm");

        Assert.Equal(7_000, calm.Start); // its own
        Assert.Equal(orcs.Decay, calm.Decay); // its faction's
        Assert.NotNull(calm.Decay);
    }

    [Fact]
    public void A_value_written_lower_takes_the_fields_it_doesnt_write_from_its_sections_block()
    {
        var stamina = Keyed<VitalData>(Loaded, Unit(Loaded, "grunt"), "stamina");

        Assert.Equal((100, 200, new Rate(1, 20)), (stamina.Start, stamina.Max, stamina.Decay!.Value)); // !: the block's
    }

    [Fact]
    public void An_entry_writing_nothing_holds_its_chains_traits_whole()
    {
        var shaman = Unit(Loaded, "shaman");

        Assert.True(shaman.TryGet<MobileData>(out var mobile));
        Assert.Equal(2, mobile.Speed); // its family's
        Assert.Equal(5_000, Keyed<MoodData>(Loaded, shaman, "calm").Start); // its faction's
        Assert.Equal(100, Keyed<VitalData>(Loaded, shaman, "stamina").Max); // its section's block
    }

    [Fact]
    public void A_map_keyed_by_ids_or_names_merges_key_by_key_the_nearer_winning()
    {
        Assert.True(Unit(Loaded, "grunt").TryGet<StockData>(out var stocks));

        // The grunt keeps 5 shamans, its family 1 grunt and 2 shamans: the ids' order, the grunt's 5.
        Assert.Equal(
            [("grunt", 1L), ("shaman", 5L)],
            stocks.Kept!.Items.ToArray().AsValueEnumerable().Select(i => (Loaded.Key(i.Id), i.Value)).ToArray()
        ); // !: written
        // Its family's names in their order, the grunt's high in place, its mid after.
        Assert.Equal([("low", 1L), ("high", 7L), ("mid", 4L)], stocks.Grades!.Items.ToArray()); // !: written
        Assert.Equal(3, stocks.Size); // required, its family's: a value of one trait merged whole too
    }

    [Fact]
    public void A_value_writing_no_field_brought_where_its_trait_isnt_is_an_error()
    {
        // `vitals` isn't on factions: brought by an include, even with no field, it's refused.
        Assert.Contains(
            "`stamina` gives `vitals`, which isn't on `factions`.",
            Errors(
                Base.Replace(
                    "orc: { is: brute, traits: { moods:",
                    "orc: { is: brute, traits: { include: [stamina], moods:",
                    StringComparison.Ordinal
                )
            )
        );
    }

    [Fact]
    public void A_rate_is_one_value_written_whole()
    {
        Assert.Contains(
            "`decay` needs `every`.",
            Errors(Base.Replace("calm: { start: 70 }", "calm: { decay: { amount: 2 } }", StringComparison.Ordinal))
        );
    }

    [Fact]
    public void Two_includes_writing_different_fields_of_one_value_merge()
    {
        var data = TestSims.Load(
            Base.Replace(
                "shaman: { is: orc, traits: {} }",
                "shaman: { is: orc, traits: { include: [serene, calming] } }",
                StringComparison.Ordinal
            )
        );
        var calm = Keyed<MoodData>(data, Unit(data, "shaman"), "calm");

        Assert.Equal((9_000, new Rate(300, 20)), (calm.Start, calm.Decay!.Value)); // !: calming's
    }

    [Fact]
    public void Two_includes_writing_one_field_collide_unless_the_level_writes_it()
    {
        string With(string own) =>
            Base.Replace(
                "shaman: { is: orc, traits: {} }",
                $"shaman: {{ is: orc, traits: {{ include: [calming, soothing]{own} }} }}",
                StringComparison.Ordinal
            );

        Assert.Contains(
            "`calming` and `soothing` both write `moods.calm.decay`: write it in the entry itself, which wins over its includes.",
            Errors(With(""))
        );
        Assert.Empty(Errors(With(", moods: { calm: { start: 10, decay: { amount: 5, every: 1s } } }")));
    }

    [Fact]
    public void A_required_field_no_level_writes_is_an_error_at_the_nearest_value()
    {
        var load = Load(
            Base.Replace(
                "shaman: { is: orc, traits: {} }",
                "shaman: { is: orc, traits: { moods: { grit: { decay: { amount: 1, every: 1s } } } } }",
                StringComparison.Ordinal
            )
        );

        var error = Assert.Single(
            load.Diagnostics.AsValueEnumerable().Where(static d => d.Severity == Severity.Error).ToArray()
        );
        Assert.Equal(
            "`units.shaman`'s `moods.grit` needs `start`: no level of its chain writes it (decision 292).",
            error.Message
        );
        Assert.Equal((13, 43), (error.Range.Line, error.Range.Column)); // `grit`, the shaman's
    }

    [Fact]
    public void Every_entrys_traits_are_whole_a_template_writing_half_a_value_too()
    {
        // The orcs' calm with no start, though the grunt below writes one: the faction's prefab
        // bakes its traits whole as well. Said once at the orcs' calm, not again for the shaman
        // holding it unchanged.
        var errors = Errors(Base.Replace("calm: { start: 50, decay:", "calm: { decay:", StringComparison.Ordinal));

        Assert.Equal(
            ["`factions.orc`'s `moods.calm` needs `start`: no level of its chain writes it (decision 292)."],
            errors
        );
    }

    [Fact]
    public void A_value_written_in_part_up_a_chain_is_said_once_by_the_entry_writing_it()
    {
        // The brutes' stocks with no size: said at their stocks, by the family itself, though the
        // factions' section comes first by its key and the shaman holds the same value below.
        var errors = Errors(
            Base.Replace("stocks: { size: 3, kept:", "stocks: { kept:", StringComparison.Ordinal)
                .Replace(
                    "stocks: { kept: { shaman: 5 }",
                    "stocks: { size: 1, kept: { shaman: 5 }",
                    StringComparison.Ordinal
                )
        );

        Assert.Equal(
            ["`families.brute`'s `stocks` needs `size`: no level of its chain writes it (decision 292)."],
            errors
        );
    }

    [Fact]
    public void A_required_field_both_levels_leave_out_stays_missing_on_each()
    {
        // The orcs' calm and the grunt's both write a decay, neither a start: said at each, the
        // grunt's own value taking nothing it doesn't write from above.
        var errors = Errors(
            Base.Replace("calm: { start: 50, decay:", "calm: { decay:", StringComparison.Ordinal)
                .Replace("calm: { start: 70 }", "calm: { decay: { amount: 2, every: 1s } }", StringComparison.Ordinal)
        );

        Assert.Equal(
            [
                "`factions.orc`'s `moods.calm` needs `start`: no level of its chain writes it (decision 292).",
                "`units.grunt`'s `moods.calm` needs `start`: no level of its chain writes it (decision 292).",
            ],
            errors
        );
    }

    [Fact]
    public void The_dump_shows_only_the_fields_each_level_writes()
    {
        var dump = Loaded.Dump();

        Assert.Contains("units.grunt.traits.moods.calm.start: 7000\n", dump, StringComparison.Ordinal);
        Assert.DoesNotContain("units.grunt.traits.moods.calm.decay", dump, StringComparison.Ordinal);
        Assert.Contains("units.grunt.traits.vitals.stamina.max: 200\n", dump, StringComparison.Ordinal);
        Assert.DoesNotContain("units.grunt.traits.vitals.stamina.start", dump, StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_writing_no_field_shows_its_name_in_the_trait_tree()
    {
        var data = TestSims.Load(
            Base.Replace(
                "shaman: { is: orc, traits: {} }",
                "shaman: { is: orc, traits: { vitals: { stamina: {} } } }",
                StringComparison.Ordinal
            )
        );

        Assert.Contains(
            new TraitLine("vitals.stamina", "own", [], false),
            data.TraitTree(data.Find<UnitEntry>("shaman"))
        );
    }

    [Fact]
    public void The_prefab_bakes_what_the_entry_holds()
    {
        // The shaman writes nothing: its calm starts at its faction's 50 %, its stamina at the
        // block's 100, each losing its rate; the grunt's stamina at the block's start, below its own max.
        using var sim = new Sim(
            1,
            Loaded,
            SimStart.Empty.Spawn(Loaded.Find<UnitEntry>("shaman"), 1).Spawn(Loaded.Find<UnitEntry>("grunt"), 1)
        );
        for (var tick = 0; tick < 20; tick++)
            sim.Step();

        var values = new List<(long Id, int Calm, int Stamina, long Max)>();
        var calmKey = sim.Content.KeyOf(MoodKey("calm"));
        var staminaKey = sim.Content.KeyOf(VitalKey("stamina"));
        using var query = sim.World.Query().With<SimId>(Access.Read).Build();
        foreach (var chunk in query)
        {
            foreach (var unit in chunk.Entities)
            {
                var stamina = sim.World.GetStat(unit, staminaKey);
                values.Add(
                    (
                        sim.World.Get<SimId>(unit).Value,
                        sim.World.GetStat(unit, calmKey).Value,
                        stamina.Value,
                        stamina.Max
                    )
                );
            }
        }

        Assert.Equal(
            [(1L, 4_900, 99, 100L), (2L, 6_900, 99, 200L)],
            values.AsValueEnumerable().OrderBy(static v => v.Id).ToArray()
        );
    }

    [Fact]
    public void A_trait_a_level_doesnt_give_stays_its_bases_so_a_shared_state_set_in_play_reaches_it()
    {
        // The brutes' banner, changed on their prefab in play, reaches the shaman, which gives none
        // itself (decisions 42 and 294); the grunt gives its own, and keeps it.
        var data = TestSims.Load(
            Base.Replace(
                    "mobile: { speed: 2 },",
                    "mobile: { speed: 2 }, banner: { color: 1 },",
                    StringComparison.Ordinal
                )
                .Replace(
                    "grunt: { is: orc, traits: { moods:",
                    "grunt: { is: orc, traits: { banner: { color: 2 }, moods:",
                    StringComparison.Ordinal
                )
        );
        using var sim = new Sim(
            1,
            data,
            SimStart.Empty.Spawn(data.Find<UnitEntry>("shaman"), 1).Spawn(data.Find<UnitEntry>("grunt"), 1)
        );

        sim.World.SetShared(sim.Content.PrefabOf(data.Find<FamilyEntry>("brute")), new Banner { Color = 7 });

        var colors = new List<(long Id, long Color)>();
        using var query = sim.World.Query().With<SimId>(Access.Read).Build();
        foreach (var chunk in query)
        {
            foreach (var unit in chunk.Entities)
                colors.Add((sim.World.Get<SimId>(unit).Value, sim.World.Get<Banner>(unit).Color));
        }
        Assert.Equal([(1L, 7L), (2L, 2L)], colors.AsValueEnumerable().OrderBy(static c => c.Id).ToArray());
    }

    [Fact]
    public void A_trait_of_one_field_takes_it_alone_its_short_form()
    {
        // Decision 513: `banner: 2` is `banner: { color: 2 }`, as a line's scalar is its first field (decision 318).
        var data = TestSims.Load(
            Base.Replace(
                "grunt: { is: orc, traits: { moods:",
                "grunt: { is: orc, traits: { banner: 2, moods:",
                StringComparison.Ordinal
            )
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 1));

        var unit = sim.SpawnSystem.Find(new SimId(1));

        Assert.Equal(2, sim.World.Get<Banner>(unit).Color);
    }

    [Fact]
    public void A_scalar_for_a_trait_of_several_fields_is_still_an_error()
    {
        var load = Load(
            Base.Replace(
                "grunt: { is: orc, traits: { moods:",
                "grunt: { is: orc, traits: { banner: 1, stocks: 2, moods:",
                StringComparison.Ordinal
            )
        );

        Assert.Null(load.Data);
        Assert.Contains(load.Diagnostics, static d => d.Severity == Severity.Error && d.Message.Contains("stocks"));
    }

    private static TraitKey<MoodData> MoodKey(string key) => Find<MoodData>(key);

    private static TraitKey<VitalData> VitalKey(string key) => Find<VitalData>(key);

    private static TraitKey<T> Find<T>(string key)
        where T : struct, ITraitData<T>
    {
        foreach (var entry in Loaded.Entries<UnitEntry>())
        {
            foreach (var (each, _) in entry.Traits.Keyed<T>())
            {
                if (Loaded.Key(each) == key)
                    return each;
            }
        }

        throw new InvalidOperationException($"No {key}.");
    }

    // A struct declared by hand with more fields than one 64-bit mark holds.
    private struct Wide : ITraitData<Wide>, ISectionData<Wide>
    {
        public long Value;

        static TraitShape<Wide> ITraitData<Wide>.Shape => throw new NotSupportedException();

        static SectionShape<Wide> ISectionData<Wide>.Shape => throw new NotSupportedException();
    }

    private static FieldShape<Wide>[] Fields(int count) =>
        [
            .. ValueEnumerable
                .Range(0, count)
                .Select(static f =>
                    Field.Number<Wide>(
                        $"f{f}",
                        "Value",
                        UnitKind.Integer,
                        false,
                        long.MinValue,
                        long.MaxValue,
                        false,
                        static (ref Wide w, long v) => w.Value = v,
                        static (in Wide w) => w.Value
                    )
                ),
        ];

    [Fact]
    public void A_trait_or_a_section_holds_at_most_64_fields_one_bit_each()
    {
        _ = new TraitShape<Wide>("wide", null, [typeof(UnitEntry)], Fields(64));
        _ = new SectionShape<Wide>("wide", single: false, Fields(64));

        Assert.Throws<ArgumentException>(() => new TraitShape<Wide>("wide", null, [typeof(UnitEntry)], Fields(65)));
        Assert.Throws<ArgumentException>(() => new SectionShape<Wide>("wide", single: false, Fields(65)));
    }

    [Fact]
    public void The_builder_gives_one_set_of_traits_to_one_entry_or_block()
    {
        // Decision 294: what an entry holds is its own, so its traits are never another's too.
        var builder = new GameDataBuilder(LoumGame.Definition);
        builder.Settings(new SimSettings { TicksPerSecond = 20 });
        var families = builder.Section<FamilyEntry>(["brute", "worker"]);
        var traits = builder.Traits([]);
        builder.Entry(families[0], new FamilyEntry { Traits = traits });

        Assert.Throws<ArgumentException>(() => builder.Entry(families[1], new FamilyEntry { Traits = traits }));
        Assert.Throws<ArgumentException>(() => builder.Block<FamilyEntry>(traits));
        var block = builder.Traits([]);
        builder.Block<UnitEntry>(block);
        Assert.Throws<ArgumentException>(() => builder.Entry(families[1], new FamilyEntry { Traits = block }));
    }

    [Fact]
    public void The_builder_refuses_a_written_field_a_trait_doesnt_have()
    {
        var builder = new GameDataBuilder(LoumGame.Definition);
        builder.Settings(new SimSettings { TicksPerSecond = 20 });
        var keys = builder.Keys<NeedData>(["hunger"]);

        Assert.Throws<ArgumentException>(() => builder.Trait(new MobileData { Speed = 1 }, 0x2UL)); // one field
        Assert.Throws<ArgumentException>(() => builder.Keyed<NeedData>([(keys[0], new NeedData(), 0x4UL)])); // two
    }
}
