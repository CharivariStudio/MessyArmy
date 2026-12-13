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
          layers: [ task ]
          types:
            build: { layer: task, requires: [ builder, strong ], grants: building }
            haul: { layer: task }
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
        Assert.Equal(10, warning.Range.Line);
        Assert.Contains("`bulding` isn't in `traits`", warning.Message, StringComparison.Ordinal);
    }

    private static DataLoad LoadText(string text) =>
        GameData.Load([("data.yaml", text)], LoumGame.Definition, Path.Combine(Path.GetTempPath(), "loum-no-assets"));

    [Fact]
    public void The_layers_are_read_top_first_and_each_job_names_its_own()
    {
        // Decision 513: `jobs.layers`, top first, beside `types:`; each kind's `layer` one of them.
        var data = TestSims.Load(
            Text.Replace("layers: [ task ]", "layers: [ need, task ]", StringComparison.Ordinal)
                .Replace("haul: { layer: task }", "haul: { layer: need }", StringComparison.Ordinal)
        );

        Assert.Equal(["need", "task"], data.JobLayers);
        Assert.Equal("task", data.Entry(data.Find<JobEntry>("build")).Layer);
        Assert.Equal("need", data.Entry(data.Find<JobEntry>("haul")).Layer);
    }

    [Fact]
    public void A_job_naming_no_layer_or_one_the_data_doesnt_declare_is_an_error_at_its_line()
    {
        var none = LoadText(Text.Replace("haul: { layer: task }", "haul: {}", StringComparison.Ordinal));
        var unknown = LoadText(
            Text.Replace("haul: { layer: task }", "haul: { layer: tsak }", StringComparison.Ordinal)
        );
        var undeclared = LoadText(Text.Replace("  layers: [ task ]\n", "", StringComparison.Ordinal));

        var missing = Assert.Single(none.Diagnostics);
        Assert.Equal((Severity.Error, 11), (missing.Severity, missing.Range.Line));
        Assert.Contains("`jobs.haul` needs `layer`", missing.Message, StringComparison.Ordinal);
        var wrong = Assert.Single(unknown.Diagnostics);
        Assert.Equal((Severity.Error, 11), (wrong.Severity, wrong.Range.Line));
        Assert.Contains(
            "the layer `tsak`, which `jobs.layers` doesn't declare: one of `task`",
            wrong.Message,
            StringComparison.Ordinal
        );
        Assert.Equal(2, undeclared.Diagnostics.Count); // each job's, at its line
        Assert.All(
            undeclared.Diagnostics,
            error => Assert.Contains("but `jobs:` declares no layers", error.Message, StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData("layers: task", "is a list of the layers, top first")]
    [InlineData("layers: [ task, task ]", "The job layer `task` is declared twice")]
    [InlineData("layers: [ Task ]", "`Task` isn't snake_case")]
    [InlineData("layers: [ task, active ]", "`active.active` can't have a handle")]
    [InlineData("layers: [ task, equals ]", "`active.equals` can't have a handle")]
    [InlineData("layers: [ task, { a: 1 } ]", "A job layer is a key")]
    public void Layers_that_arent_a_list_of_keys_each_once_and_nameable_are_errors_at_their_place(
        string layers,
        string said
    )
    {
        var load = LoadText(Text.Replace("layers: [ task ]", layers, StringComparison.Ordinal));

        var error = load.Diagnostics.AsValueEnumerable().First(d => d.Message.Contains(said, StringComparison.Ordinal));
        Assert.Equal((Severity.Error, 8), (error.Severity, error.Range.Line));
    }

    [Fact]
    public void More_layers_than_a_units_mask_holds_are_an_error_at_the_list()
    {
        static string Layers(int count) =>
            $"layers: [ task, {string.Join(", ", ValueEnumerable.Range(1, count - 1).Select(static l => $"l{l}").ToArray())} ]";

        var most = LoadText(Text.Replace("layers: [ task ]", Layers(64), StringComparison.Ordinal));
        var over = LoadText(Text.Replace("layers: [ task ]", Layers(65), StringComparison.Ordinal));

        Assert.Empty(most.Diagnostics);
        var error = Assert.Single(over.Diagnostics);
        Assert.Equal((Severity.Error, 8), (error.Severity, error.Range.Line));
        Assert.Contains("declares 65 layers: 64 at most", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layers_beside_another_sections_entries_are_an_error()
    {
        var load = LoadText(
            Text.Replace("traits:\n  types:", "traits:\n  layers: [ task ]\n  types:", StringComparison.Ordinal)
        );

        Assert.Contains(
            load.Diagnostics,
            d => d.Message.Contains("`traits.layers`: a section's entries go under `types:`", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void The_tool_writes_each_layers_bit_in_Active_top_first_and_each_jobs_layer_beside_its_handle()
    {
        var code = TraitComponentsCode.Write(
            Names(
                Text.Replace("layers: [ task ]", "layers: [ need, task ]", StringComparison.Ordinal)
                    .Replace("haul: { layer: task }", "haul: { layer: need }", StringComparison.Ordinal)
            ),
            "Game.Traits"
        );

        Assert.Contains(
            """
            public static class Active
            {
                /// <summary><c>jobs.layers</c>' <c>need</c>, the top one: set on a unit whose active job is on it.</summary>
                [global::Loum.Ecs.Tag(Storage = global::Loum.Ecs.Storage.Bits), global::Loum.Core.JobLayer("need")]
                public struct Need;

                /// <summary><c>jobs.layers</c>' <c>task</c>, under <c>need</c>: set on a unit whose active job is on it.</summary>
                [global::Loum.Ecs.Tag(Storage = global::Loum.Ecs.Storage.Bits), global::Loum.Core.JobLayer("task")]
                public struct Task;
            }
            """.ReplaceLineEndings("\n"),
            code,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "[global::Loum.Core.HeldOn(typeof(global::Game.Traits.Active.Need))]\n    public const string Haul",
            code,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_trait_named_as_the_layers_handles_is_refused_by_the_tool()
    {
        var data = Names(Text.Replace("building: {}", "building: {}\n    active: {}", StringComparison.Ordinal));

        var refused = Assert.Throws<InvalidOperationException>(() => TraitComponentsCode.Write(data, "Game.Traits"));

        Assert.Contains(
            "The trait `active` is named as the job layers' handles",
            refused.Message,
            StringComparison.Ordinal
        );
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
                [global::Loum.Core.HeldOn(typeof(global::Game.Traits.Active.Task))]
                public const string Build = "build";

                /// <summary><c>jobs.haul</c>.</summary>
                [global::Loum.Core.HeldOn(typeof(global::Game.Traits.Active.Task))]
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
        var names = Names(Text.Replace("haul: { layer: task }", $"{key}: {{ layer: task }}", StringComparison.Ordinal));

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
