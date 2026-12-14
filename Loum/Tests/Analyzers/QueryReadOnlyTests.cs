using System.Globalization;
using Loum.Analyzers;
using Loum.Ecs;
using Loum.TestGame;
using Loum.Tests.Ecs;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Loum.Tests.Analyzers;

/// <summary>
/// LOUM2007 to LOUM2009 (decision 517): a query's handler is read-only, so asking leaves every peer's sim as it was. In
/// its <c>Answer</c>, a query with a write term, a call marked <c>[ChangesSim]</c> and a random draw are refused; the
/// same in the system's <c>Run</c>, and a query of reads in <c>Answer</c>, are not. Each source is compiled against
/// Loum, the test game and this test assembly, whose generated queries it uses.
/// </summary>
public sealed class QueryReadOnlyTests
{
    private const string Prelude = """
        using Loum.Core;
        using Loum.Ecs;
        using Loum.Tests.Ecs;

        public readonly record struct Asked(int X) : IQuery<int>;

        // A game's own service, its walk sent as Messy's MovementSystem.Send is: marked as changing the sim.
        public sealed class Walker
        {
            [ChangesSim]
            public void Send(SimId unit, int to) { }
        }

        public sealed class Answering : ISystem, IQueryHandler<Asked, int>
        {
            private readonly NeedsQuery _needs = default;
            private readonly FoodQuery _food = default;
            private readonly World _world = null!;
            private readonly SpawnSystem _spawning = null!;
            private readonly Assigning _assigning = null!;
            private readonly CommandRejections _rejections = null!;
            private readonly SimRandom _random = null!;
            private readonly Walker _walker = new();
            private readonly EventReader<ZoneChanged> _reader = null!;
            private readonly PathSearches _searches = null!;

            public void Run(in Tick tick)
            {
                foreach (var row in _needs) { }
                _spawning.Despawn(default);
                _ = _random.Next(3);
            }

        """;

    [Theory]
    [InlineData("a loop over it", "foreach (var row in _needs) answer.Add(1);")]
    [InlineData("its chunks", "foreach (var chunk in _needs.Chunks) answer.Add(1);")]
    [InlineData("one built", "_ = NeedsQuery.Build(_world);")]
    public void A_query_with_a_write_term_in_an_answer_is_refused(string what, string line)
    {
        var errors = Analyze(line);

        Assert.True(errors.Length == 1, $"{what}: {string.Join("; ", errors)}");
        Assert.Equal("LOUM2007", errors[0].Id);
        Assert.Contains("NeedsQuery", errors[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a spawn", "_spawning.Despawn(default);", "SpawnSystem.Despawn")]
    [InlineData("a state added", "_spawning.Add(default(SimId), new Loum.TestGame.Trot(0, 1));", "SpawnSystem.Add")]
    [InlineData("a state taken off", "_spawning.Remove<Loum.TestGame.Trot>(default);", "SpawnSystem.Remove")]
    [InlineData(
        "a job assigned",
        "_assigning.Assign(default, new Loum.TestGame.HaulJob(default));",
        "Assigning.Assign"
    )]
    [InlineData("a job ended", "_assigning.Complete<Loum.TestGame.DigJob>(default);", "Assigning.Complete")]
    [InlineData("a job cancelled", "_assigning.Cancel<Loum.TestGame.DigJob>(default);", "Assigning.Cancel")]
    [InlineData("a walk sent", "_walker.Send(default, 4);", "Walker.Send")]
    [InlineData("a rejection published", "_rejections.Reject(default, 1);", "CommandRejections.Reject")]
    [InlineData("events read", "answer.Add(_reader.Read().Length);", "EventReader.Read")]
    [InlineData("ways on taken", "_searches.Deliver(default);", "PathSearches.Deliver")]
    [InlineData("in a lambda", "System.Action drop = () => _spawning.Despawn(default); drop();", "SpawnSystem.Despawn")]
    [InlineData("in a local function", "void Drop() => _walker.Send(default, 1); Drop();", "Walker.Send")]
    [InlineData("as a method group", "System.Action<SimId> drop = _spawning.Despawn;", "SpawnSystem.Despawn")]
    public void A_call_that_changes_the_sim_in_an_answer_is_refused(string what, string line, string call)
    {
        var errors = Analyze(line);

        Assert.True(errors.Length == 1, $"{what}: {string.Join("; ", errors)}");
        Assert.Equal("LOUM2008", errors[0].Id);
        Assert.Contains(call, errors[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a draw", "answer.Add(_random.Next(3));", "SimRandom.Next")]
    [InlineData("a chance", "_ = _random.Chance(50);", "SimRandom.Chance")]
    [InlineData(
        "a keyed draw",
        "_ = _random.For(default, default, DrawPurpose.Of(\"pick\")).Next(2);",
        "SimRandom.For"
    )]
    public void A_random_draw_in_an_answer_is_refused(string what, string line, string draw)
    {
        var errors = Analyze(line);

        Assert.True(errors.Length >= 1, what);
        Assert.All(errors, error => Assert.Equal("LOUM2009", error.Id));
        Assert.Contains(errors, error => error.Message.Contains(draw, StringComparison.Ordinal));
    }

    [Fact]
    public void Reads_in_an_answer_and_writes_in_the_systems_run_are_let_through()
    {
        var errors = Analyze(
            """
            foreach (var row in _food) answer.Add(1);
            foreach (var holder in _assigning.On(default)) answer.Add(holder.Layer);
            answer.Add(_spawning.IsAlive(default) ? 1 : 0);
            """
        );

        Assert.Empty(errors);
    }

    [Fact]
    public void An_explicit_answer_is_checked_too()
    {
        var errors = Analyze(
            "",
            """
            public sealed class Explicit : IQueryHandler<Asked, int>
            {
                private readonly SpawnSystem _spawning = null!;

                void IQueryHandler<Asked, int>.Answer(in Asked query, Answer<int> answer) => _spawning.Despawn(default);
            }
            """
        );

        Assert.Equal(["LOUM2008"], errors.AsValueEnumerable().Select(error => error.Id).ToArray());
    }

    [Fact]
    public void A_method_named_answer_of_no_query_handler_is_not_checked()
    {
        var errors = Analyze(
            "",
            """
            public sealed class Other
            {
                private readonly SpawnSystem _spawning = null!;

                public void Answer(in Asked query, Answer<int> answer) => _spawning.Despawn(default);
            }
            """
        );

        Assert.Empty(errors);
    }

    private static readonly MetadataReference[] References = AppDomain
        .CurrentDomain.GetAssemblies()
        .AsValueEnumerable()
        .Where(assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
        .Append(typeof(World).Assembly)
        .Append(typeof(NeedsQuery).Assembly)
        .Append(typeof(DigJob).Assembly)
        .Distinct()
        .Select(assembly => (MetadataReference)MetadataReference.CreateFromFile(assembly.Location))
        .ToArray();

    // LOUM2007 to 2009's errors, for a line in Answering's Answer and any other declarations. A compile error, or the
    // analyzer throwing (AD0001), fails the test first.
    private static (string Id, string Message)[] Analyze(string line, string others = "")
    {
        var source =
            Prelude
            + $$"""
                    public void Answer(in Asked query, Answer<int> answer)
                    {
                        {{line}}
                    }
                }

                {{others}}
                """;
        var compilation = CSharpCompilation.Create(
            "Game.Answers",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest))],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        var compileErrors = compilation
            .GetDiagnostics()
            .AsValueEnumerable()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.True(compileErrors.Length == 0, compileErrors.AsValueEnumerable().JoinToString("\n"));

        var all = compilation.WithAnalyzers([new QueryReadOnlyAnalyzer()]).GetAnalyzerDiagnosticsAsync().Result;
        Assert.DoesNotContain(all, d => d.Id == "AD0001");
        return all.AsValueEnumerable()
            .Where(d => d.Id is "LOUM2007" or "LOUM2008" or "LOUM2009")
            .Select(d => (d.Id, d.GetMessage(CultureInfo.InvariantCulture)))
            .ToArray();
    }
}
