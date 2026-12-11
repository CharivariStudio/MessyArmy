using Loum.Authoring;
using Loum.Tests.Core;

namespace Loum.Tests.Authoring;

/// <summary>
/// Loum's <c>jobs:</c> section (decision 512): each entry's <c>requires</c> and <c>grants</c> read as named traits, and the
/// jobs' handles the trait components' tool writes beside the trait components, for <c>[Job]</c> to name an entry by.
/// </summary>
public sealed class JobDataTests
{
    private const string Text = """
        sim: { ticks_per_second: 20 }
        traits:
          types:
            builder: {}
            strong: {}
            building: {}
        jobs:
          types:
            build: { requires: [ builder, strong ], grants: building }
            haul: {}
        """;

    [Fact]
    public void A_jobs_requires_and_grants_name_traits()
    {
        var data = TestSims.Load(Text);
        var build = data.Entry(data.Find<JobEntry>("build"));
        var haul = data.Entry(data.Find<JobEntry>("haul"));

        Assert.Equal(
            ["builder", "strong"],
            build.Requires!.Items.ToArray().AsValueEnumerable().Select(t => data.Key(t)).ToArray() // !: written
        );
        Assert.Equal("building", data.Key(build.Grants!)); // !: written
        Assert.Null(haul.Requires);
        Assert.Null(haul.Grants);
    }

    [Fact]
    public void A_trait_a_job_names_that_the_data_lacks_is_left_out_with_a_warning_at_its_line()
    {
        var load = GameData.Load(
            [("data.yaml", Text.Replace("grants: building", "grants: bulding", StringComparison.Ordinal))],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        var warning = Assert.Single(load.Diagnostics);
        Assert.Equal(Severity.Warning, warning.Severity); // decision 281: what doesn't bind is left out
        Assert.Equal(9, warning.Range.Line);
        Assert.Contains("`bulding` isn't in `traits`", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_job_granting_a_trait_that_includes_one_with_stats_is_an_error_at_its_line()
    {
        var load = GameData.Load(
            [
                (
                    "data.yaml",
                    Text.Replace("building: {}", "building: { include: [ tired ] }", StringComparison.Ordinal)
                        .Replace(
                            "strong: {}",
                            "strong: {}\n    tired: { stats: { value: { start: 0, max: 9 } } }",
                            StringComparison.Ordinal
                        )
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        var error = Assert.Single(load.Diagnostics, static d => d.Severity == Severity.Error);
        Assert.Contains("`jobs.build` grants `building`, which includes `tired`, a trait with stats", error.Message);
    }

    [Fact]
    public void A_job_is_no_template_a_scope_names()
    {
        // A job has no prefab nor companion (decision 512): a `while`'s scope can't name one.
        var load = GameData.Load(
            [
                (
                    "data.yaml",
                    Text
                        + """

                        families: { types: { brute: { traits: {} } } }
                        factions: { types: { orc: { is: brute, traits: {} } } }
                        units:
                          types:
                            grunt: { is: orc, traits: { while: [ { when: { has: strong, scope: jobs.build }, grants: { include: [ builder ] } } ] } }
                        """
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        var error = Assert.Single(load.Diagnostics, static d => d.Severity == Severity.Error);
        Assert.Contains("`jobs` isn't a section of templates a chain holds", error.Message, StringComparison.Ordinal);
    }

    // What the names-only load reads of `text` (decision 511, amended by #327): what the trait components' tool writes
    // the file from, before the game compiles.
    private static DataNames Names(string text)
    {
        var folder = Directory.CreateTempSubdirectory("loum-job-names-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "data.yaml"), text);
            var load = GameData.LoadNames(folder.FullName);
            return load.Names ?? throw new InvalidOperationException(string.Join("\n", load.Found.Items));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void The_tool_writes_each_jobs_key_as_a_constant_beside_the_trait_components_from_the_names_alone()
    {
        var code = TraitComponentsCode.Write(Names(Text), "Game.Traits");

        Assert.Contains(
            """
            public static class Jobs
            {
                /// <summary><c>jobs.build</c>.</summary>
                public const string Build = "build";

                /// <summary><c>jobs.haul</c>.</summary>
                public const string Haul = "haul";
            }
            """.ReplaceLineEndings("\n"),
            code,
            StringComparison.Ordinal
        );
        Assert.Contains("public readonly partial struct Builder;", code, StringComparison.Ordinal);
        Assert.Equal(code, TraitComponentsCode.Write(TestSims.Load(Text).Names!, "Game.Traits")); // !: a full load's; the bake checks with it
    }

    [Fact]
    public void Data_with_no_job_gets_no_jobs_class()
    {
        var code = TraitComponentsCode.Write(
            Names(Text[..Text.IndexOf("jobs:", StringComparison.Ordinal)]),
            "Game.Traits"
        );

        Assert.DoesNotContain("class Jobs", code, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("jobs", "its own class's name")]
    [InlineData("equals", "the name of `object.Equals`")]
    public void A_job_whose_handle_cant_be_named_is_refused_by_the_tool(string key, string why)
    {
        // Decision 131: the names-only load runs no handle check, so the tool says it before the game compiles.
        var names = Names(Text.Replace("haul: {}", $"{key}: {{}}", StringComparison.Ordinal));

        var refused = Assert.Throws<InvalidOperationException>(() => TraitComponentsCode.Write(names, "Game.Traits"));

        Assert.Contains($"`jobs.{key}` can't have a handle", refused.Message, StringComparison.Ordinal);
        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_trait_named_as_the_jobs_handles_is_refused_by_the_tool()
    {
        var data = Names(Text.Replace("building: {}", "building: {}\n    jobs: {}", StringComparison.Ordinal));

        var refused = Assert.Throws<InvalidOperationException>(() => TraitComponentsCode.Write(data, "Game.Traits"));

        Assert.Contains("The trait `jobs` is named as the jobs' handles", refused.Message, StringComparison.Ordinal);
    }
}
