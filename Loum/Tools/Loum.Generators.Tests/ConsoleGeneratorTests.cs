using Loum.Generators.Components;
using Loum.Generators.Data;
using Loum.Presentation.Generators.Console;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Loum.Generators.Tests;

/// <summary>
/// The console generator (#225): what it writes for a class with commands, every kind of return and parameter among
/// them, each of its errors, and that what it writes compiles. The behaviour of the written code is tested in
/// Loum.Tests (ConsoleTests). The snapshots are in Snapshots/ConsoleGeneratorTests.*.verified.*.
/// </summary>
public class ConsoleGeneratorTests
{
    private const string Commands = """
        using System.Threading.Tasks;
        using Loum.Authoring;
        using Loum.Core;
        using Loum.Presentation.Console;
        namespace Game.Rules;

        public enum Facing { North, East }

        [SectionData("units")]
        public partial struct UnitEntry { }

        public static partial class Views
        {
            /// <summary>The camera's commands.</summary>
            internal sealed partial class Camera<T>
            {
                /// <summary>Centres the camera on a tile, <see cref="Camera{T}"/>'s <c>own</c>.</summary>
                /// <param name="x">The <paramref name="x"/> column, <see langword="true"/> to <see cref="M:Game.Rules.Views.Camera`1.Zoom(System.Single)">the zoom</see>.</param>
                [ConsoleCommand("camera.goto")]
                public void GoTo(int x, int y) { }

                [ConsoleCommand("camera.zoom")]
                public ConsoleResult Zoom(float zoom = 1.5f) => ConsoleResult.Done();

                [ConsoleCommand("camera.say")]
                public static string Say(string text = "hi \"there\"", bool loud = false, long count = 3, double scale = 0.25, Facing facing = Facing.East, string? none = null) => text;

                [ConsoleCommand("camera.cheat", DevOnly = true)]
                public ValueTask Cheat(SimId unit) => default;

                [ConsoleCommand("camera.pick")]
                public ValueTask<ConsoleResult> Pick(Ref<UnitEntry> unit, Facing facing) => default;

                [ConsoleCommand("camera.wait")]
                public Task Wait() => Task.CompletedTask;

                [ConsoleCommand("camera.text")]
                public Task<string> Text() => Task.FromResult("");

                [ConsoleCommand("camera.later", DevOnly = true)]
                public ValueTask<string> Later() => default;

                [ConsoleCommand("camera.result")]
                public Task<ConsoleResult> Result() => Task.FromResult(ConsoleResult.Done());
            }
        }

        internal sealed partial class Global
        {
            [ConsoleCommand("global")]
            public void Run() { }
        }
        """;

    [Fact]
    public Task A_class_gets_its_commands_described_and_run_the_dev_only_ones_last() =>
        Verify(Generate.Run(new ConsoleGenerator(), Commands));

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
        var (files, problems) = Generate.CompileWithOutput(options, [new ConsoleGenerator(), .. loums], Commands);
        var (loumsFiles, _) = Generate.CompileWithOutput(options, loums, Commands);

        Assert.Equal(2, files - loumsFiles);
        Assert.Empty(problems);
    }

    [Fact]
    public void A_default_with_no_literal_and_a_method_named_as_a_keyword_compile()
    {
        var (files, problems) = Generate.CompileWithOutput(
            [new ConsoleGenerator()],
            """
            using System;
            using System.Collections.Generic;
            using Loum.Presentation.Console;
            namespace Game.Rules;

            internal sealed partial class Odd
            {
                [ConsoleCommand("odd.floats")]
                public void Floats(float nan = float.NaN, double up = double.PositiveInfinity, float down = float.NegativeInfinity) { }

                [ConsoleCommand("odd.exact")]
                public void Exact(decimal amount = 1.5m, uint count = 3, ulong big = 4) { }

                [ConsoleCommand("odd.event")]
                public void @event() { }
            }

            [ConsoleParser(typeof(decimal))]
            internal sealed class Decimals : IConsoleParser<decimal>
            {
                public string TypeName => "decimal";
                public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out decimal value, out string? problem) { value = 0; problem = null; return true; }
                public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into) { }
            }

            [ConsoleParser(typeof(uint))]
            internal sealed class Uints : IConsoleParser<uint>
            {
                public string TypeName => "uint";
                public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out uint value, out string? problem) { value = 0; problem = null; return true; }
                public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into) { }
            }

            [ConsoleParser(typeof(ulong))]
            internal sealed class Ulongs : IConsoleParser<ulong>
            {
                public string TypeName => "ulong";
                public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out ulong value, out string? problem) { value = 0; problem = null; return true; }
                public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into) { }
            }
            """
        );

        Assert.Equal(1, files);
        Assert.Empty(problems);
    }

    [Fact]
    public Task A_class_in_the_global_namespace_is_written_there() =>
        Verify(
            Generate.Run(
                new ConsoleGenerator(),
                """
                using Loum.Presentation.Console;
                internal sealed partial class Loose
                {
                    [ConsoleCommand("loose")]
                    public void Run() { }
                }
                """
            )
        );

    [Fact]
    public Task Each_broken_rule_of_a_class_is_an_error_and_nothing_is_written_for_it_a_valid_base_written() =>
        Verify(
            Generate.Run(
                new ConsoleGenerator(),
                """
                using Loum.Presentation.Console;
                namespace Game.Rules;

                internal sealed class Whole
                {
                    [ConsoleCommand("whole")]
                    public void Run() { }
                }

                public static class Outer
                {
                    internal sealed partial class Inner
                    {
                        [ConsoleCommand("inner")]
                        public void Run() { }
                    }
                }

                internal static partial class Statics
                {
                    [ConsoleCommand("statics")]
                    public static void Run() { }
                }

                internal partial struct Value
                {
                    [ConsoleCommand("value")]
                    public void Run() { }
                }

                file sealed partial class Hidden
                {
                    [ConsoleCommand("hidden")]
                    public void Run() { }
                }

                internal partial class Base
                {
                    [ConsoleCommand("base.one")]
                    public void One() { }
                }

                internal sealed partial class Derived : Base
                {
                    [ConsoleCommand("derived.two")]
                    public void Two() { }
                }
                """
            )
        );

    [Fact]
    public Task Each_broken_rule_of_a_command_is_an_error_on_it() =>
        Verify(
            Generate.Run(
                new ConsoleGenerator(),
                """
                using System.Collections.Generic;
                using Loum.Presentation.Console;
                namespace Game.Rules;

                internal sealed partial class Broken
                {
                    [ConsoleCommand("Camera Go")]
                    public void BadName() { }

                    [ConsoleCommand("twice")]
                    public void Once() { }

                    [ConsoleCommand("twice")]
                    public void Twice() { }

                    [ConsoleCommand("number")]
                    public int Number() => 0;

                    [ConsoleCommand("list")]
                    public System.Threading.Tasks.Task<List<string>> List() => null!;

                    [ConsoleCommand("by.ref")]
                    public void ByRef(ref int value, out int result, params int[] rest) => result = 0;

                    [ConsoleCommand("generic")]
                    public void Generic<T>() { }

                    [ConsoleCommand("clear")]
                    public void ClearAll() { }

                    [ConsoleCommand("async.void")]
                    public async void Later() => await System.Threading.Tasks.Task.Yield();
                }
                """
            )
        );

    [Fact]
    public Task A_games_type_needs_a_marked_parser_reading_it() =>
        Verify(
            Generate.Run(
                new ConsoleGenerator(),
                """
                using System;
                using System.Collections.Generic;
                using Loum.Presentation.Console;
                namespace Game.Rules;

                public readonly record struct Point(int X, int Y);
                public readonly record struct Size(int Width, int Height);
                public readonly record struct Angle(int Degrees);

                internal sealed partial class Shapes
                {
                    [ConsoleCommand("point")]
                    public void AtPoint(Point at) { }

                    [ConsoleCommand("size")]
                    public void OfSize(Size size, int? maybe) { }
                }

                [ConsoleParser(typeof(Point))]
                internal sealed class PointParser : IConsoleParser<Point>
                {
                    public string TypeName => "point";
                    public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out Point value, out string? problem) { value = default; problem = null; return true; }
                    public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into) { }
                }

                [ConsoleParser(typeof(Angle))]
                internal sealed class AngleParser : IConsoleParser<Point>
                {
                    public string TypeName => "angle";
                    public bool TryParse(ReadOnlySpan<char> text, ConsoleContext context, out Point value, out string? problem) { value = default; problem = null; return true; }
                    public void Complete(ReadOnlySpan<char> start, ConsoleContext context, List<string> into) { }
                }
                """
            )
        );

    [Fact]
    public void A_moved_class_is_not_written_again()
    {
        var compilation = Generate.Compilation(Commands);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new ConsoleGenerator().AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, true)
        );
        driver = driver.RunGenerators(compilation);

        var tree = compilation.SyntaxTrees.AsValueEnumerable().First();
        var moved = compilation.ReplaceSyntaxTree(tree, tree.WithChangedText(SourceText.From("\n\n" + Commands)));
        var run = driver.RunGenerators(moved).GetRunResult().Results[0];

        var sources = run.TrackedSteps[ConsoleGenerator.SourcesStep];
        Assert.NotEmpty(sources);
        Assert.All(
            sources.AsValueEnumerable().SelectMany(step => step.Outputs).ToArray(),
            output =>
                Assert.True(output.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged)
        );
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
