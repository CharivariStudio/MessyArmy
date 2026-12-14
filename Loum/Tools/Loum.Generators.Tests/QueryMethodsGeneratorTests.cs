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

    // #390: queries of two assemblies, each with names of its own, asked from one file importing both namespaces.
    [Fact]
    public void Queries_of_two_assemblies_named_apart_each_get_a_method()
    {
        var asks = """
            using Game.Other;
            using Game.Rules;
            using Loum.Presentation;
            namespace Game.Presenter;

            internal static class Asking
            {
                public static void Both(SimSession session)
                {
                    _ = session.Near(1);
                    _ = session.Far(2);
                }
            }
            """;

        var (driver, problems) = Generate.RunWith(
            "Game.Presenter",
            [
                Generate.Built(
                    "Game.Rules",
                    "namespace Game.Rules; public readonly record struct Near(int X) : Loum.Core.IQuery<int>;"
                ),
                Generate.Built(
                    "Game.Other",
                    "namespace Game.Other; public readonly record struct Far(int X) : Loum.Core.IQuery<int>;"
                ),
            ],
            CSharpParseOptions.Default,
            new QueryMethodsGenerator(),
            asks
        );

        Assert.Equal(2, driver.GetRunResult().GeneratedTrees.Length); // Game.Rules' and Game.Other's
        Assert.Empty(problems);
    }

    // LOUM1514 (#390): queries named as one of another assembly's (Game.Other's Far as the presenter's, Game.Rules'
    // Near as Game.Other's) and as Loum's CrewOf: two extension methods of one name, which a file importing both namespaces
    // couldn't tell apart. The later one is left out: Loum's come first, then the presenter's own, then the references
    // by name.
    [Fact]
    public Task A_query_whose_method_name_another_assembly_takes_is_an_error_and_gets_none() =>
        Verify(
            Generate
                .RunWith(
                    "Game.Presenter",
                    [
                        Generate.Built(
                            "Game.Rules",
                            """
                            namespace Game.Rules;
                            public readonly record struct Near(int X) : Loum.Core.IQuery<int>;
                            public readonly record struct CrewOf(Loum.Core.SimId Target) : Loum.Core.IQuery<int>;
                            """
                        ),
                        Generate.Built(
                            "Game.Other",
                            """
                            namespace Game.Other;
                            public readonly record struct Near(long Far) : Loum.Core.IQuery<int>;
                            public readonly record struct Far(int X) : Loum.Core.IQuery<long>;
                            """
                        ),
                    ],
                    CSharpParseOptions.Default,
                    new QueryMethodsGenerator(),
                    "namespace Game.Presenter; public readonly record struct Far(int X) : Loum.Core.IQuery<int>;"
                )
                .Driver
        );

    // LOUM1515 (#390): a query answering two IQuery<T>, whose method returns one: none is picked.
    [Fact]
    public Task A_query_with_two_answers_is_an_error_and_gets_no_method() =>
        Verify(
            Generate
                .RunWith(
                    "Game.Presenter",
                    Generate.Built(
                        "Game.Rules",
                        """
                        using Loum.Core;
                        namespace Game.Rules;
                        public readonly record struct Both(int X) : IQuery<int>, IQuery<long>;
                        public readonly record struct Three(int X) : IQuery<int>, IQuery<long>, IQuery<Loum.Core.SimId>;
                        public readonly record struct One(int X) : IQuery<int>;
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
