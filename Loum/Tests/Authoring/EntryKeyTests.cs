using Loum.Authoring;
using Loum.Tests.Core;

namespace Loum.Tests.Authoring;

/// <summary>
/// Keys in snake_case (decision 131) and the handles that name them in code (decisions 117 and
/// 132): <c>EntryKey</c>, resolved by <c>data.Id</c>.
/// </summary>
public sealed class EntryKeyTests
{
    private const string Base = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: {} }
        factions:
          types:
            orc: { is: brute, traits: {} }
        """;

    private static readonly string Assets = Path.Combine(Path.GetTempPath(), "loum-no-assets"); // never written: no test here has assets

    private static IReadOnlyList<Diagnostic> Errors(string text) =>
        [
            .. GameData
                .Load([("data.yaml", Base + "\n" + text)], LoumGame.Definition, Assets)
                .Diagnostics.AsValueEnumerable()
                .Where(static d => d.Severity == Severity.Error),
        ];

    [Theory]
    [InlineData("goblin")]
    [InlineData("wheat_seed")]
    [InlineData("wave_2")]
    [InlineData("a2b")]
    public void A_snake_case_key_is_one(string key)
    {
        Assert.True(DataKeys.IsSnakeCase(key));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Goblin")]
    [InlineData("berry-bush")]
    [InlineData("_goblin")]
    [InlineData("goblin_")]
    [InlineData("wheat__seed")]
    [InlineData("2nd_wave")]
    [InlineData("épée")]
    [InlineData("goblin\n")]
    public void Anything_else_isnt(string key)
    {
        Assert.False(DataKeys.IsSnakeCase(key));
    }

    [Theory]
    [InlineData("goblin", "Goblin")]
    [InlineData("wheat_seed", "WheatSeed")]
    [InlineData("wave_2", "Wave_2")]
    [InlineData("a_2b", "A_2b")]
    [InlineData("a2b", "A2b")]
    public void A_key_names_its_handle_in_PascalCase_and_a_part_starting_with_a_digit_keeps_its_underscore(
        string key,
        string name
    )
    {
        Assert.Equal(name, DataKeys.Pascal(key));
    }

    [Fact]
    public void An_entry_key_that_isnt_snake_case_is_an_error_at_its_line_with_the_fix()
    {
        var error = Assert.Single(Errors("units:\n  types:\n    Berry-Bush: { is: orc, traits: {} }\n"));

        Assert.Equal(
            "`Berry-Bush` isn't snake_case: write `berry_bush` (lowercase letters, digits and single `_`, starting with a letter).",
            error.Message
        );
        Assert.Equal(new SourceRange("data.yaml", 10, 5, 10, 15), error.Range);
    }

    [Fact]
    public void A_key_with_no_plain_fix_says_so()
    {
        var error = Assert.Single(Errors("units:\n  types:\n    2nd_wave: { is: orc, traits: {} }\n"));

        Assert.StartsWith("`2nd_wave` isn't snake_case: write it (", error.Message);
    }

    [Fact]
    public void A_keyed_traits_key_that_isnt_snake_case_is_an_error()
    {
        var error = Assert.Single(
            Errors("units:\n  types:\n    grunt: { is: orc, traits: { needs: { HungerLevel: { start: 10 } } } }\n")
        );

        Assert.StartsWith("`HungerLevel` isn't snake_case: write `hunger_level` ", error.Message);
    }

    [Fact]
    public void A_section_key_that_isnt_snake_case_is_an_error_and_new()
    {
        var load = GameData.Load([("data.yaml", Base + "\nUnits:\n  grunt: {}\n")], LoumGame.Definition, Assets);

        Assert.Contains(
            load.Diagnostics,
            static d =>
                d is { Severity: Severity.Error, Message: var m }
                && m.StartsWith("`Units` isn't snake_case: write `units` ", StringComparison.Ordinal)
        );
        Assert.Contains(load.Diagnostics, static d => d is { Severity: Severity.New, Subject: "Units" });
    }

    [Fact]
    public void An_entry_named_by_a_key_that_isnt_snake_case_isnt_also_an_error()
    {
        var error = Assert.Single(
            Errors(
                "units:\n  types:\n    Berry-Bush: { is: orc, traits: {} }\nrules: { leader: Berry-Bush, garrison: {} }\n"
            )
        );

        Assert.StartsWith("`Berry-Bush` isn't snake_case", error.Message);
    }

    [Fact]
    public void Only_a_snake_case_key_has_a_handle_name()
    {
        Assert.Throws<ArgumentException>(() => DataKeys.Pascal("a__b"));
    }

    [Fact]
    public void An_entry_whose_handle_cant_be_named_is_an_error_at_its_key()
    {
        var errors = Errors(
            "units:\n  types:\n    units: { is: orc, traits: {} }\n    equals: { is: orc, traits: {} }\n    to_string: { is: orc, traits: {} }\n    finalize: { is: orc, traits: {} }\n"
        );

        Assert.Equal(
            [
                "`units.units` can't have a handle: it would be named `Units.Units`, its own class's name. Rename the entry.",
                "`units.equals` can't have a handle: it would be named `Units.Equals`, the name of `object.Equals`, which every class has. Rename the entry.",
                "`units.to_string` can't have a handle: it would be named `Units.ToString`, the name of `object.ToString`, which every class has. Rename the entry.",
            ],
            errors.AsValueEnumerable().Select(static d => d.Message).ToArray()
        );
        Assert.Equal([10, 11, 12], errors.AsValueEnumerable().Select(static d => d.Range.Line).ToArray());
    }

    [Fact]
    public void A_handle_names_its_entry_as_the_data_and_the_code_do()
    {
        var key = new EntryKey<UnitEntry>("wheat_seed");

        Assert.Equal("wheat_seed", key.Key);
        Assert.Equal("units.wheat_seed", key.ToString());
        Assert.Equal("Units.WheatSeed", key.Handle);
    }

    [Fact]
    public void A_handle_of_a_key_no_data_could_have_is_refused()
    {
        var error = Assert.Throws<ArgumentException>(() => new EntryKey<UnitEntry>("Grunt"));

        Assert.StartsWith("`Grunt` isn't snake_case: write `grunt` ", error.Message);
        Assert.Throws<ArgumentNullException>(() => new EntryKey<UnitEntry>(null!));
    }

    [Fact]
    public void A_handle_resolves_to_its_entrys_id_in_each_load()
    {
        var one = TestSims.Load(SimDataTests.Units);
        var other = TestSims.Load(SimDataTests.Units);
        var grunt = new EntryKey<UnitEntry>("grunt");

        Assert.Same(one.Find<UnitEntry>("grunt"), one.Id(grunt));
        Assert.Same(other.Find<UnitEntry>("grunt"), other.Id(grunt)); // one handle, any data: no id of another load
    }

    [Fact]
    public void A_handle_whose_entry_the_data_lacks_says_both_sides()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            TestSims.Load(SimDataTests.Units).Id(new EntryKey<UnitEntry>("wheat_seed"))
        );

        Assert.Equal("`Units.WheatSeed` expects `units.wheat_seed`, which the data no longer has.", error.Message);
        Assert.Throws<ArgumentNullException>(() => TestSims.Minimal.Id<UnitEntry>(null!));
    }

    [Theory]
    [InlineData("Hunger", "value")]
    [InlineData("hunger", "Value")]
    [InlineData("hunger", "value.min")]
    public void A_stat_handle_is_two_snake_case_keys(string trait, string stat) =>
        Assert.Throws<ArgumentException>(() => new StatKey(trait, stat));

    [Fact]
    public void A_stat_handle_names_its_stat_nested_by_its_trait()
    {
        var key = new StatKey("hunger", "value");

        Assert.Equal(("hunger.value", "hunger.value", "Stats.Hunger.Value"), (key.Key, key.ToString(), key.Handle));
    }

    [Fact]
    public void A_stat_handle_finds_its_stat_or_says_the_data_no_longer_has_it()
    {
        var data = TestSims.Load(Base + "\ntraits:\n  types:\n    hunger: { stats: { value: { start: 1 } } }\n");

        Assert.Equal("hunger.value", data.Key(data.Stat(new StatKey("hunger", "value"))));
        Assert.Equal(
            "`Stats.Hunger.Thirst` expects `hunger.thirst`, which the data no longer has.",
            Assert.Throws<InvalidOperationException>(() => data.Stat(new StatKey("hunger", "thirst"))).Message
        );
        Assert.Throws<ArgumentNullException>(() => data.Stat(null!));
    }
}
