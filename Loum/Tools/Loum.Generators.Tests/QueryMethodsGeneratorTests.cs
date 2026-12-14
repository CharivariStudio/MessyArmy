using Loum.Presentation.Generators.Queries;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Loum.Generators.Tests;

/// <summary>
/// The presenter's query methods (#382, decision 517): what Loum.Presentation.Generators writes in a presenter's
/// assembly for the queries of a sim assembly it references, as a build hands it over (metadata, no doc comments), and
/// for its own; Loum's left to Loum; and that it compiles in a release build and a dev one. Their use is tested in
/// Loum.Tests (QueriesTests) and Messy.Tests (AtTests). The snapshots are in
/// Snapshots/QueryMethodsGeneratorTests.*.verified.*.
/// </summary>
public class QueryMethodsGeneratorTests
{
    // A game's sim assembly: queries of each kind of field, dev-only, hidden, nested, without state, one no other
    // assembly can name, and one that isn't positional.
    private const string Sim = """
        using Loum.Core;
        namespace Game.Rules.Asks;

        public enum Way { Left, Right }

        /// <summary>What stands at a tile.</summary>
        /// <param name="X">Across.</param>
        public readonly record struct At(int X, int Y) : IQuery<SimId>;

        [DevOnly]
        public readonly record struct Peek(SimId Unit) : IQuery<int>;

        public readonly record struct CountOf(Way Event, int Session) : IQuery<long>;

        [ConsoleHidden]
        public readonly record struct Hidden(int X) : IQuery<int>;

        public readonly record struct Everything : IQuery<int>;

        internal readonly record struct Internal(int X) : IQuery<int>;

        public readonly struct Plain : IQuery<int> { public int X { get; init; } }

        public static class Views
        {
            public readonly record struct Nested(long Far) : IQuery<int>;
        }

        public readonly record struct NotAQuery(int X);

        internal sealed class Answers : IQueryHandler<At, SimId>
        {
            public void Answer(in At query, Answer<SimId> answer) { }
        }
        """;

    // A presenter's own query, as a test assembly declares one.
    private const string Presenter = """
        using Loum.Core;
        namespace Game.Presenter;

        /// <summary>Asks again. Twice.</summary>
        /// <param name="Value">What it says.</param>
        public readonly record struct Echo(int Value) : IQuery<int>;
        """;

    [Fact]
    public Task A_presenter_gets_a_method_per_query_of_each_assembly_it_sees_but_loums()
    {
        var (driver, _) = Generate.RunWith(
            "Game.Presenter",
            Generate.Built("Game.Rules", Sim),
            CSharpParseOptions.Default,
            new QueryMethodsGenerator(),
            Presenter
        );
        return Verify(driver);
    }

    [Theory]
    [InlineData("a release build's")]
    [InlineData("LOUM_NAMES")]
    public void What_it_writes_compiles_in_a_release_build_and_a_dev_one(string symbol)
    {
        var options =
            symbol == "LOUM_NAMES"
                ? CSharpParseOptions.Default.WithPreprocessorSymbols("LOUM_NAMES")
                : CSharpParseOptions.Default;
        var asks = """
            using Game.Presenter;
            using Game.Rules;
            using Loum;
            using Loum.Presentation;
            namespace Game.Presenter.Views;

            internal static class Asking
            {
                public static void All(SimSession session)
                {
                    _ = session.At(1, 2);
                    _ = session.CountOf(Game.Rules.Asks.Way.Left, 3);
                    _ = session.Everything();
                    _ = session.Nested(4);
                    _ = session.Echo(5);
                    _ = session.CrewOf(default); // Loum's own, from Loum
            #if LOUM_NAMES
                    _ = session.Peek(default);
            #endif
                }
            }
            """;

        var (driver, problems) = Generate.RunWith(
            "Game.Presenter",
            Generate.Built("Game.Rules", Sim),
            options,
            new QueryMethodsGenerator(),
            Presenter,
            asks
        );

        Assert.Equal(2, driver.GetRunResult().GeneratedTrees.Length); // Game.Presenter's and Game.Rules'
        Assert.Empty(problems);
    }

    // LOUM1513: two queries of one assembly named alike, and one named as a member of the session, which a call would
    // reach instead; each left out, the first of the two kept.
    [Fact]
    public Task A_query_whose_method_name_is_taken_is_an_error_and_gets_none() =>
        Verify(
            Generate
                .RunWith(
                    "Game.Presenter",
                    Generate.Built(
                        "Game.Rules",
                        """
                        using Loum.Core;
                        namespace Game.Rules.Asks;

                        public readonly record struct Near(int X) : IQuery<int>;

                        public readonly record struct Step(int Ticks) : IQuery<int>;

                        public static class Other
                        {
                            public readonly record struct Near(long Far) : IQuery<int>;
                        }
                        """
                    ),
                    CSharpParseOptions.Default,
                    new QueryMethodsGenerator()
                )
                .Driver
        );

    // An edit of a file with no query leaves the queries found as they were: nothing written again.
    [Fact]
    public void An_edit_elsewhere_leaves_the_queries_cached()
    {
        var reference = Generate.Built("Game.Rules", Sim);
        var compilation = Generate
            .CompilationAs("Game.Presenter", Presenter, "namespace Game.Presenter; internal static class Other;")
            .AddReferences(reference);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new QueryMethodsGenerator().AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, true)
        );
        driver = driver.RunGenerators(compilation);

        var other = compilation.SyntaxTrees.AsValueEnumerable().Last();
        var edited = compilation.ReplaceSyntaxTree(
            other,
            other.WithChangedText(
                Microsoft.CodeAnalysis.Text.SourceText.From(
                    "namespace Game.Presenter; internal static class Other { public const int Edited = 1; }"
                )
            )
        );
        var run = driver.RunGenerators(edited).GetRunResult().Results[0];

        var step = run.TrackedSteps[QueryMethodsGenerator.QueriesStep];
        Assert.All(
            step.AsValueEnumerable().SelectMany(each => each.Outputs).ToArray(),
            output =>
                Assert.True(output.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged)
        );
    }

    [Fact]
    public void An_assembly_that_sees_no_session_gets_nothing()
    {
        var compilation = CSharpCompilation.Create(
            "Bare",
            [CSharpSyntaxTree.ParseText("namespace Bare; public readonly record struct Asked(int X);")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]
        );

        var run = CSharpGeneratorDriver.Create(new QueryMethodsGenerator()).RunGenerators(compilation).GetRunResult();

        Assert.Empty(run.GeneratedTrees);
    }
}
