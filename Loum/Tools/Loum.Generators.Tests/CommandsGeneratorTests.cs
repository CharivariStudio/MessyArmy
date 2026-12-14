using Loum.Generators.Commands;
using Loum.Generators.Components;
using Loum.Generators.Data;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Loum.Generators.Tests;

/// <summary>
/// The command catalogue (#226): what it writes for an assembly's handled commands, each kind of field, refusals,
/// names, dev-only and hidden ones among them, each of its errors, and that what it writes compiles. The catalogue's
/// use is tested in Loum.Tests (SimCommandsTests) and Messy.Tests. The snapshots are in
/// Snapshots/CommandsGeneratorTests.*.verified.*.
/// </summary>
public class CommandsGeneratorTests
{
    private const string Commands = """
        using Loum.Authoring;
        using Loum.Core;
        namespace Game.Rules;

        public enum Way { Left, Right }

        public enum MoveRefusal { OffMap = 1, Unreachable = 5 }

        [SectionData("units")]
        public partial struct UnitEntry { }

        /// <summary>Sends a <see cref="SimId"/> <c>somewhere</c>.</summary>
        /// <param name="Unit">The unit, by its id.</param>
        /// <param name="WayToGo">Which <paramref name="Unit"/> way.</param>
        [Refusals(typeof(MoveRefusal))]
        public readonly record struct MoveUnit(SimId Unit, Way WayToGo, Ref<UnitEntry> Kind, long Far);

        [DevOnly]
        public readonly record struct GiveGold(int Amount);

        [ConsoleName("camera.shake")]
        public readonly record struct Shake;

        [ConsoleHidden]
        public readonly struct Secret { }

        internal sealed class Handler : ICommandHandler<MoveUnit>, ICommandHandler<GiveGold>, ICommandHandler<Shake>, ICommandHandler<Secret>
        {
            public void Handle(in Tick tick, in Command<MoveUnit> command) { }
            public void Handle(in Tick tick, in Command<GiveGold> command) { }
            public void Handle(in Tick tick, in Command<Shake> command) { }
            public void Handle(in Tick tick, in Command<Secret> command) { }
        }

        // A command its system handles through a generic base: it's in the catalogue.
        public readonly record struct Wave(int Size);

        internal abstract class HandlerBase<T> : ICommandHandler<T>
            where T : unmanaged
        {
            public void Handle(in Tick tick, in Command<T> command) { }
        }

        internal sealed class Waving : HandlerBase<Wave>;
        """;

    // Commands no generated code can name: no catalogue makes them, and a build refuses them (LOUM1607), the save's
    // command log having no writer for them (decision 414).
    private const string Unnameable = """
        using Loum.Core;
        namespace Game.Rules;

        // A command only its own file can name: no catalogue can make it.
        file readonly record struct Local(int X);

        file sealed class LocalHandler : ICommandHandler<Local>
        {
            public void Handle(in Tick tick, in Command<Local> command) { }
        }

        // A command only its own class can name: no catalogue can make it.
        internal static class Tests
        {
            private readonly record struct Private(int X);

            private sealed class Handler : ICommandHandler<Private>
            {
                public void Handle(in Tick tick, in Command<Private> command) { }
            }
        }
        """;

    [Fact]
    public Task The_catalogue_names_each_handled_command_with_its_fields_and_refusals() =>
        Verify(Generate.Run(new CommandsGenerator(), Commands, Unnameable));

    [Theory]
    [InlineData("a release build's")]
    [InlineData("LOUM_NAMES")]
    public void What_it_writes_compiles_in_a_release_build_and_a_dev_one(string symbol)
    {
        // With Loum's generators, as a build runs them: the data's gives UnitEntry its ISectionData<UnitEntry>.
        var options =
            symbol == "LOUM_NAMES"
                ? CSharpParseOptions.Default.WithPreprocessorSymbols("LOUM_NAMES")
                : CSharpParseOptions.Default;
        IIncrementalGenerator[] loums = [new DataGenerator(), new ComponentsGenerator()];
        var (files, problems) = Generate.CompileWithOutput(options, [new CommandsGenerator(), .. loums], Commands);
        var (_, refused) = Generate.CompileWithOutput(
            options,
            [new CommandsGenerator(), .. loums],
            Commands,
            Unnameable
        );
        var (loumsFiles, _) = Generate.CompileWithOutput(options, loums, Commands);

        Assert.Equal(1, files - loumsFiles);
        Assert.Empty(problems);
        Assert.Equal(["LOUM1607", "LOUM1607"], refused.AsValueEnumerable().Select(static p => p.Id).ToArray()); // decision 414
    }

    [Fact]
    public void An_assembly_with_no_command_gets_no_catalogue()
    {
        var run = Generate
            .Run(
                new CommandsGenerator(),
                """
                namespace Game.Rules;
                public sealed class Plain : System.IDisposable { public void Dispose() { } }
                """
            )
            .GetRunResult();

        Assert.Empty(run.GeneratedTrees);
        Assert.Empty(run.Diagnostics);
    }

    [Fact]
    public Task Each_broken_rule_is_an_error_on_its_command_and_it_is_left_out() =>
        Verify(
            Generate.Run(
                new CommandsGenerator(),
                """
                using Loum.Core;
                namespace Game.Rules;

                public readonly struct Plain { public int X { get; init; } }

                [ConsoleName("Camera Shake")]
                public readonly record struct Shake;

                [Refusals(typeof(int))]
                public readonly record struct Odd(int X);

                public readonly record struct BuildHouse(int X);

                [ConsoleName("build_house")]
                public readonly record struct Build(int X);

                public readonly record struct Help(int X);

                public enum Big : long { Huge = 1L << 40 }

                [Refusals(typeof(Big))]
                public readonly record struct Far(int X);

                internal sealed class Handler : ICommandHandler<Plain>, ICommandHandler<Shake>, ICommandHandler<Odd>, ICommandHandler<BuildHouse>, ICommandHandler<Build>, ICommandHandler<Help>, ICommandHandler<Far>
                {
                    public void Handle(in Tick tick, in Command<Help> command) { }
                    public void Handle(in Tick tick, in Command<Far> command) { }
                    public void Handle(in Tick tick, in Command<Plain> command) { }
                    public void Handle(in Tick tick, in Command<Shake> command) { }
                    public void Handle(in Tick tick, in Command<Odd> command) { }
                    public void Handle(in Tick tick, in Command<BuildHouse> command) { }
                    public void Handle(in Tick tick, in Command<Build> command) { }
                }
                """
            )
        );

    // Decision 517: queries beside a command, each kind of field, a parameter named by a keyword, dev-only, renamed and
    // hidden ones, and one answered through a generic base.
    private const string Queries = """
        using Loum.Authoring;
        using Loum.Core;
        namespace Game.Rules;

        public enum Way { Left, Right }

        [SectionData("units")]
        public partial struct UnitEntry { }

        /// <summary>What stands at <paramref name="X"/>, <c>Y</c> &amp; <see cref="Way"/>, the <c>&lt;first&gt;</c>.</summary>
        /// <param name="X">Across, in tiles.</param>
        /// <param name="Y">Down.</param>
        public readonly record struct At(int X, int Y) : IQuery<SimId>;

        /// <summary>Dev builds only: a unit's secret count, for a debug view.</summary>
        [DevOnly]
        public readonly record struct Peek(SimId Unit) : IQuery<int>;

        /// <summary>How many of a kind there are. Ask it each frame.</summary>
        [ConsoleName("count.of")]
        public readonly record struct CountOf(Ref<UnitEntry> Kind, Way Event, int Session) : IQuery<long>;

        [ConsoleHidden]
        public readonly record struct Hidden(int X) : IQuery<int>;

        public readonly record struct Everything : IQuery<int>;

        public readonly record struct Move(SimId Unit);

        internal sealed class Answers
            : ICommandHandler<Move>,
                IQueryHandler<At, SimId>,
                IQueryHandler<Peek, int>,
                IQueryHandler<CountOf, long>,
                IQueryHandler<Hidden, int>
        {
            public void Handle(in Tick tick, in Command<Move> command) { }
            public void Answer(in At query, Answer<SimId> answer) { }
            public void Answer(in Peek query, Answer<int> answer) { }
            public void Answer(in CountOf query, Answer<long> answer) { }
            public void Answer(in Hidden query, Answer<int> answer) { }
        }

        internal abstract class AnswersBase<T> : IQueryHandler<T, int>
            where T : unmanaged, IQuery<int>
        {
            public void Answer(in T query, Answer<int> answer) { }
        }

        internal sealed class All : AnswersBase<Everything>;
        """;

    // Loum's own case: the assembly declares the session, as Loum does, so its queries get their methods here.
    private const string Session = """
        namespace Loum.Presentation;

        public sealed class SimSession;
        """;

    [Fact]
    public Task The_catalogue_names_each_answered_query_and_a_session_asks_each_by_its_own_method() =>
        Verify(Generate.Run(new CommandsGenerator(), Queries, Session));

    // #382: a game's sim assembly sees Loum's session and never names it (CSharpRules A1): its queries' methods are its
    // presenter's, written by Loum.Presentation.Generators.
    [Fact]
    public void A_sim_assembly_that_only_sees_the_session_gets_its_catalogue_and_no_methods()
    {
        var run = Generate.Run(new CommandsGenerator(), Queries).GetRunResult();

        var written = Assert.Single(run.GeneratedTrees).GetText().ToString();
        Assert.Contains("class LoumCommands", written, StringComparison.Ordinal);
        Assert.Contains("\"at\"", written, StringComparison.Ordinal);
        Assert.DoesNotContain("LoumQueries", written, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a release build's")]
    [InlineData("LOUM_NAMES")]
    public void What_it_writes_for_queries_compiles_in_a_release_build_and_a_dev_one(string symbol)
    {
        var options =
            symbol == "LOUM_NAMES"
                ? CSharpParseOptions.Default.WithPreprocessorSymbols("LOUM_NAMES")
                : CSharpParseOptions.Default;
        IIncrementalGenerator[] loums = [new DataGenerator(), new ComponentsGenerator()];
        var (files, problems) = Generate.CompileWithOutput(options, [new CommandsGenerator(), .. loums], Queries);
        var (loumsFiles, _) = Generate.CompileWithOutput(options, loums, Queries);

        Assert.Equal(1, files - loumsFiles);
        Assert.Empty(problems);
    }

    [Fact]
    public Task A_broken_query_is_an_error_on_it_and_it_is_left_out() =>
        Verify(
            Generate.Run(
                new CommandsGenerator(),
                """
                using Loum.Core;
                namespace Game.Rules;

                public readonly struct Plain : IQuery<int> { public int X { get; init; } }

                [ConsoleName("Bad Name")]
                public readonly record struct Named(int X) : IQuery<int>;

                public readonly record struct Look(int X) : IQuery<int>;

                [ConsoleName("look")]
                public readonly record struct Glance(int X);

                public enum Why { Gone = 1 }

                [Refusals(typeof(Why))]
                public readonly record struct Refused(int X) : IQuery<int>;

                internal sealed class Answers
                    : IQueryHandler<Plain, int>,
                        IQueryHandler<Named, int>,
                        IQueryHandler<Look, int>,
                        IQueryHandler<Refused, int>,
                        ICommandHandler<Glance>
                {
                    public void Answer(in Plain query, Answer<int> answer) { }
                    public void Answer(in Named query, Answer<int> answer) { }
                    public void Answer(in Look query, Answer<int> answer) { }
                    public void Answer(in Refused query, Answer<int> answer) { }
                    public void Handle(in Tick tick, in Command<Glance> command) { }
                }
                """
            )
        );

    // LOUM1610 (#390): one struct handled as a command by one system and as a query by another, one handled as a
    // command though it's a query, and one hidden from consoles, still sent and asked: neither kind is picked, and it's
    // left out.
    [Fact]
    public Task A_struct_both_a_command_and_a_query_is_an_error_and_it_is_left_out() =>
        Verify(
            Generate.Run(
                new CommandsGenerator(),
                """
                using Loum.Core;
                namespace Game.Rules;

                public readonly record struct Look(int X) : IQuery<int>;

                public readonly record struct Peek(int X) : IQuery<int>;

                public readonly record struct Fine(int X);

                // Out of consoles: only LOUM1610, though it isn't positional and takes Fine's console name.
                [ConsoleHidden, ConsoleName("fine")]
                public readonly struct Unseen : IQuery<int> { public int X { get; init; } }

                internal sealed class Sends
                    : ICommandHandler<Look>,
                        ICommandHandler<Peek>,
                        ICommandHandler<Fine>,
                        ICommandHandler<Unseen>
                {
                    public void Handle(in Tick tick, in Command<Look> command) { }
                    public void Handle(in Tick tick, in Command<Peek> command) { }
                    public void Handle(in Tick tick, in Command<Fine> command) { }
                    public void Handle(in Tick tick, in Command<Unseen> command) { }
                }

                internal sealed class Answers : IQueryHandler<Look, int>
                {
                    public void Answer(in Look query, Answer<int> answer) { }
                }
                """
            )
        );

    // A hidden struct both sent and asked is LOUM1610 alone, and no catalogue is written for it.
    [Fact]
    public void A_hidden_struct_both_a_command_and_a_query_gets_its_error_and_no_catalogue()
    {
        var run = Generate
            .Run(
                new CommandsGenerator(),
                """
                using Loum.Core;
                namespace Game.Rules;

                [ConsoleHidden]
                public readonly record struct Unseen(int X) : IQuery<int>;

                internal sealed class Sends : ICommandHandler<Unseen>
                {
                    public void Handle(in Tick tick, in Command<Unseen> command) { }
                }
                """
            )
            .GetRunResult();

        Assert.Empty(run.GeneratedTrees);
        Assert.Equal(["LOUM1610"], run.Diagnostics.AsValueEnumerable().Select(static d => d.Id).ToArray());
    }

    // LOUM1611 (#390): a query answering two IQuery<T>, which its handler and its method each give one of.
    [Fact]
    public Task A_query_with_two_answers_is_an_error_and_it_is_left_out() =>
        Verify(
            Generate.Run(
                new CommandsGenerator(),
                """
                using Loum.Core;
                namespace Game.Rules;

                public readonly record struct Both(int X) : IQuery<int>, IQuery<long>;

                public readonly record struct One(int X) : IQuery<int>;

                internal sealed class Answers : IQueryHandler<Both, int>, IQueryHandler<Both, long>, IQueryHandler<One, int>
                {
                    public void Answer(in Both query, Answer<int> answer) { }
                    public void Answer(in Both query, Answer<long> answer) { }
                    public void Answer(in One query, Answer<int> answer) { }
                }
                """
            )
        );

    // LOUM1612 (#390): in Loum, which declares the session, a query named as a member of the session, which a call
    // would reach instead, and two named alike in two namespaces, their console names apart, whose methods would be
    // written twice: each left out, the first of the two kept.
    [Fact]
    public Task A_query_of_loums_whose_method_name_is_taken_is_an_error_and_it_is_left_out() =>
        Verify(
            Generate.Run(
                new CommandsGenerator(),
                """
                using Loum.Core;
                namespace Game.Rules;

                public readonly record struct Step(int Ticks) : IQuery<int>;

                public readonly record struct Near(int X) : IQuery<int>;

                public static class Other
                {
                    [ConsoleName("other.near")]
                    public readonly record struct Near(long Far) : IQuery<int>;
                }

                internal sealed class Answers : IQueryHandler<Step, int>, IQueryHandler<Near, int>, IQueryHandler<Other.Near, int>
                {
                    public void Answer(in Step query, Answer<int> answer) { }
                    public void Answer(in Near query, Answer<int> answer) { }
                    public void Answer(in Other.Near query, Answer<int> answer) { }
                }
                """,
                """
                namespace Loum.Presentation;

                public sealed class SimSession
                {
                    public void Step() { }
                }
                """
            )
        );

    [Fact]
    public void An_edit_that_only_moves_a_command_writes_nothing_again()
    {
        var compilation = Generate.Compilation(Commands);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new CommandsGenerator().AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, true)
        );
        driver = driver.RunGenerators(compilation);

        var tree = compilation.SyntaxTrees.AsValueEnumerable().First();
        var moved = compilation.ReplaceSyntaxTree(
            tree,
            tree.WithChangedText(Microsoft.CodeAnalysis.Text.SourceText.From("\n\n" + Commands))
        );
        var run = driver.RunGenerators(moved).GetRunResult().Results[0];

        // The places differ, so the commands' step runs again; the catalogue's text is the same, so nothing is written.
        Assert.All(
            run.TrackedOutputSteps.AsValueEnumerable()
                .SelectMany(step => step.Value)
                .SelectMany(step => step.Outputs)
                .ToArray(),
            output =>
                Assert.True(output.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged)
        );
    }
}
