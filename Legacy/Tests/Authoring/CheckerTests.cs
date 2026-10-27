using Messy.Authoring;

namespace Messy.Tests.Authoring;

public class CheckerTests
{
    // A small valid file; each test adds or breaks one thing.
    private const string Base = """
        sim:
          ticks_per_second: 20
        states:
          mood:
            stat: needs.happiness
            margin: 2
            levels: { furious: 0, happy: 90 }
        families:
          brute: { name: Brute, description: "", icon: "", color: "#A05A3C", traits: {} }
        factions:
          orc: { name: Orc, description: "", icon: "", color: "#8C3C3C", is: brute, traits: {} }
        categories:
          food: { name: "", description: "", icon: "" }
        resources:
          bread: { name: "", description: "", icon: "", is: food, weight: 1, rarity: 0 }
        """;

    private static CheckResult Check(string yaml) => Checker.Check(yaml);

    private static void AssertClean(string yaml)
    {
        var result = Check(yaml);
        Assert.False(result.Diagnostics.HasErrors, string.Join("\n", result.Diagnostics.Errors));
    }

    private static void AssertError(string yaml, string expected)
    {
        var errors = Check(yaml).Diagnostics.Errors.Select(e => e.Message).ToList();
        Assert.True(errors.Any(e => e.Contains(expected)),
            $"expected an error containing `{expected}`, got:\n{string.Join("\n", errors)}");
    }

    [Fact]
    public void The_base_file_is_clean() => AssertClean(Base);

    [Fact]
    public void A_syntax_error_is_reported_with_its_line()
    {
        var result = Check("sim:\n  ticks_per_second: [20\n");
        var error = Assert.Single(result.Diagnostics.Errors);
        Assert.True(error.Line > 0);
    }

    [Fact]
    public void An_unknown_section_is_an_error() => AssertError(Base + "\nwizards: {}", "unknown section `wizards`");

    [Fact]
    public void A_missing_required_field_is_an_error() =>
        AssertError(Base.Replace("color: \"#8C3C3C\", ", ""), "factions.orc: missing `color`");

    [Fact]
    public void An_unknown_field_is_an_error() =>
        AssertError(Base.Replace("weight: 1,", "weight: 1, heavy: true,"), "unknown field `heavy`");

    [Fact]
    public void Is_must_name_an_entry_of_the_parent_section() =>
        AssertError(Base.Replace("is: brute", "is: orc"), "unknown families id `orc`");

    [Fact]
    public void Template_is_chains_must_not_loop() =>
        AssertError(Base + """

            templates:
              a: { is: b }
              b: { is: a }
            """, "chain loops");

    [Fact]
    public void An_unknown_trait_is_an_error() =>
        AssertError(Base.Replace("is: brute, traits: {}", "is: brute, traits: { flying: {} }"),
            "unknown trait `flying`");

    [Fact]
    public void A_stateful_trait_on_a_type_level_host_is_an_error() =>
        AssertError(Base.Replace("color: \"#A05A3C\", traits: {}", "color: \"#A05A3C\", traits: { needs: {} }"),
            "holds per-entity state");

    [Fact]
    public void Level_names_are_unique_across_states() =>
        AssertError(Base.Replace("states:", """
            states:
              anger:
                stat: needs.joy
                levels: { furious: 0 }
            """), "level `furious` is already a level");

    [Fact]
    public void Levels_start_at_zero_and_go_up()
    {
        AssertError(Base.Replace("furious: 0", "furious: 5"), "first level must start at 0");
        AssertError(Base.Replace("happy: 90", "happy: 0"), "must start above the level before it");
    }

    [Fact]
    public void A_duration_must_be_whole_ticks() =>
        AssertError(Base + """

            templates:
              quick: { deadline: 0.33s }
            """, "not a whole number of ticks");

    [Fact]
    public void A_need_value_must_convert_to_basis_points() =>
        AssertError(Base.Replace("margin: 2", "margin: 0.005"), "is not a % with at most two decimals");

    [Fact]
    public void A_weight_below_one_is_an_error() =>
        AssertError(Base.Replace("weight: 1", "weight: 0"), "must be at least 1");

    [Fact]
    public void A_bare_on_key_is_an_error() =>
        AssertError(Base + "\ndirector: { on: [] }", "key `on`");

    [Fact]
    public void Events_and_effects_are_checked()
    {
        AssertError(Base.Replace("is: brute, traits: {}", "is: brute, traits: { on_sneeze: [] }"),
            "unknown event `on_sneeze`");
        AssertError(Base.Replace("is: brute, traits: {}", "is: brute, traits: { on_die: [ explode: {} ] }"),
            "unknown effect `explode`");
        AssertError(Base.Replace("is: brute, traits: {}",
            "is: brute, traits: { on_die: [ add: { stat: needs.joy, resource: bread, amount: 1 } ] }"),
            "exactly one of `stat`, `resource` or `relation`");
    }

    [Fact]
    public void Level_events_exist_for_every_level() =>
        AssertClean(Base.Replace("is: brute, traits: {}",
            "is: brute, traits: { on_faction_enter_furious: [ leave: {} ], on_exit_happy: [] }"));

    [Fact]
    public void Conditions_resolve_levels_and_ids()
    {
        AssertError(Base + """

            requests:
              ask: { name: "", description: "", only_if: { level: calm } }
            """, "unknown level `calm`");
        AssertError(Base + """

            requests:
              ask: { name: "", description: "", only_if: { recruited: troll } }
            """, "unknown factions id `troll`");
        AssertClean(Base + """

            requests:
              ask: { name: "", description: "", from: { is: brute }, only_if: [ { is: [orc, brute] }, { not: { level: happy } } ] }
            """);
    }

    [Fact]
    public void Request_events_are_the_request_ones() =>
        AssertError(Base + """

            requests:
              ask: { name: "", description: "", on_die: [] }
            """, "unknown request event `on_die`");

    [Fact]
    public void Planned_words_used_by_the_file_are_listed()
    {
        var result = Check(Base.Replace("is: brute, traits: {}", "is: brute, traits: { on_die: [ leave: {} ] }"));
        var names = result.PlannedWords.Select(w => w.Name).ToList();
        Assert.Contains("leave", names);
        Assert.Contains("die", names);
    }
}
