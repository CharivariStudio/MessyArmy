using System.Reflection;
using System.Runtime.Loader;
using Loum.Godot.Generators.Injection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Loum.Generators.Tests;

/// <summary>
/// The injection generator (decision 477): the constructor each kind of node gets, each of its errors, and, run with
/// Pure.DI's own generator as a build runs them, a node really filled. Godot's types are stand-ins, the few the
/// generator names. The snapshots are in Snapshots/InjectionGeneratorTests.*.verified.*.
/// </summary>
public class InjectionGeneratorTests
{
    private const string Godot = """
        namespace Godot
        {
            public class GodotObject { }
            public class Node : GodotObject { }
            public static class Engine { public static bool IsEditorHint() => false; }
            [System.AttributeUsage(System.AttributeTargets.All)] public sealed class ExportAttribute : System.Attribute { }
            [System.AttributeUsage(System.AttributeTargets.Class)] public sealed class ToolAttribute : System.Attribute { }
        }
        """;

    private const string Composition = """
        [assembly: Loum.Presentation.LoumComposition(typeof(Game.Rules.Composition))]
        namespace Game.Rules;
        internal sealed partial class Composition;
        """;

    private const string Services = """
        namespace Game.Rules;
        public interface IAudio { string Name { get; } }
        """;

    [Fact]
    public Task A_node_without_a_constructor_gets_one_and_the_composition_its_instance() =>
        Verify(
            Generate.RunPreview(
                new InjectionGenerator(),
                Godot,
                Composition,
                Services,
                """
                using Loum.Presentation;
                namespace Game.Rules;
                public partial class Door : Godot.Node
                {
                    [Inject] public IAudio Audio { get; set; } = null!;
                    [Inject("loud")] public IAudio? Loud;
                    public void Open([Inject] IAudio audio) { }
                }

                public static partial class Doors
                {
                    internal sealed partial class Hatch : Godot.Node
                    {
                        [Inject] internal void Receive(IAudio audio) { }
                    }
                }
                """
            )
        );

    [Fact]
    public Task A_partial_constructor_gets_its_body_and_an_own_one_calls_the_injection() =>
        Verify(
            Generate.RunPreview(
                new InjectionGenerator(),
                Godot,
                Composition,
                Services,
                """
                using Loum.Presentation;
                namespace Game.Rules;
                public partial class Door : Godot.Node
                {
                    internal partial Door();
                    [Inject] public IAudio Audio { get; set; } = null!;
                }

                public partial class Wall : Godot.Node
                {
                    public Wall() { Name = "wall"; InjectDependencies(); }
                    public string Name { get; set; }
                    [Inject] public IAudio Audio { get; set; } = null!;
                }

                // Both halves of a partial constructor written: it's the class's own.
                public partial class Floor : Godot.Node
                {
                    public partial Floor();
                    public partial Floor() { InjectDependencies(); }
                    [Inject] public IAudio Audio { get; set; } = null!;
                }
                """
            )
        );

    [Fact]
    public Task A_subclass_of_an_injected_node_and_a_class_the_composition_builds_get_nothing() =>
        Verify(
            Generate.RunPreview(
                new InjectionGenerator(),
                Godot,
                Composition,
                Services,
                """
                using Loum.Presentation;
                namespace Game.Rules;
                public abstract partial class Door : Godot.Node
                {
                    [Inject] public IAudio Audio { get; set; } = null!;
                }

                // Its base's constructor builds it up by its runtime type, its own members with the base's.
                public class GreenDoor : Door
                {
                    [Inject] public IAudio? Bell { get; set; }
                }

                // Not a node: Pure.DI fills it when the composition builds it.
                public class Mixer
                {
                    [Inject] public IAudio? Audio { get; set; }
                }

                // A constructor's parameter isn't a member Pure.DI's builders fill.
                public class Gate : Godot.Node
                {
                    public Gate() { }
                    public Gate([Inject] IAudio audio) { }
                }
                """
            )
        );

    [Fact]
    public Task Each_broken_rule_is_an_error_and_the_node_gets_nothing() =>
        Verify(
            Generate.RunPreview(
                new InjectionGenerator(),
                Godot,
                Composition,
                Services,
                """
                using Loum.Presentation;
                namespace Game.Rules;
                public class NotPartial : Godot.Node
                {
                    [Inject] public IAudio? Audio { get; set; }
                }

                public static class Outer
                {
                    public partial class InNotPartial : Godot.Node
                    {
                        [Inject] public IAudio? Audio { get; set; }
                    }
                }

                public partial class Exported : Godot.Node
                {
                    [Inject, Godot.Export] public IAudio? Audio { get; set; }
                }

                [Godot.Tool]
                public partial class Tool : Godot.Node
                {
                    [Inject] public IAudio? Audio { get; set; }
                }

                public partial class OwnConstructor : Godot.Node
                {
                    public OwnConstructor() { }
                    [Inject] public IAudio? Audio { get; set; }
                }

                file partial class FileLocal : Godot.Node
                {
                    [Inject] public IAudio? Audio { get; set; }
                }

                public partial class Primary(int size) : Godot.Node
                {
                    [Inject] public IAudio? Audio { get; set; }
                    public int Size => size;
                }

                public partial class EmptyPrimary() : Godot.Node
                {
                    [Inject] public IAudio? Audio { get; set; }
                }
                """
            )
        );

    [Fact]
    public Task Injected_nodes_without_a_composition_are_an_error() =>
        Verify(
            Generate.RunPreview(
                new InjectionGenerator(),
                Godot,
                Services,
                """
                using Loum.Presentation;
                namespace Game.Rules;
                public partial class Door : Godot.Node
                {
                    [Inject] public IAudio? Audio { get; set; }
                }
                """
            )
        );

    [Fact]
    public Task A_composition_that_is_not_a_partial_class_of_the_assembly_is_an_error() =>
        Verify(
            Generate.RunPreview(
                new InjectionGenerator(),
                Godot,
                Services,
                """
                [assembly: Loum.Presentation.LoumComposition(typeof(Game.Rules.Composition))]
                namespace Game.Rules;
                internal sealed class Composition;
                """,
                """
                using Loum.Presentation;
                namespace Game.Rules;
                public partial class Door : Godot.Node
                {
                    [Inject] public IAudio? Audio { get; set; }
                }
                """
            )
        );

    [Fact]
    public Task Members_Pure_DI_wouldnt_fill_are_an_error_each_and_the_node_gets_nothing() =>
        Verify(
            Generate.RunPreview(
                new InjectionGenerator(),
                Godot,
                Composition,
                Services,
                """
                using Loum.Presentation;
                namespace Game.Rules;
                public interface IHasAudio { IAudio Audio { get; set; } }

                public partial class Door : Godot.Node, IHasAudio
                {
                    [Inject] internal IAudio GetOnly { get; } = null!;
                    [Inject] internal IAudio? InitOnly { get; init; }
                    [Inject] internal readonly IAudio? ReadOnly;
                    [Inject] private IAudio? PrivateProperty { get; set; }
                    [Inject] protected IAudio? ProtectedField;
                    [Inject] internal IAudio? PrivateSetter { get; private set; }
                    [Inject] private void Receive(IAudio audio) { }
                    [Inject] internal static IAudio? Static { get; set; }
                    [Inject] protected internal IAudio? ProtectedInternal { get; set; }
                    [Inject] private protected IAudio? PrivateProtected;
                    [Inject] IAudio IHasAudio.Audio { get; set; } = null!;
                    [Inject] internal ref IAudio? RefProperty => ref _kept;
                    [Inject] internal IAudio? this[int index] { get => null; set { } }
                    internal void OnlyParameter([Inject] IAudio audio) { }
                    private void PrivateParameter([Inject] IAudio audio) { }
                    // Filled by Pure.DI: no error.
                    [Inject] public IAudio? ProtectedInternalSetter { get; protected internal set; }
                    [Inject] internal IAudio? SetterWithBody { get => _kept; set => _kept = value; }
                    [Inject] internal IAudio? Fine { get; set; }
                    [Inject] public IAudio? FineField;
                    private IAudio? _kept;
                    [Inject] internal void Keep(IAudio audio) => _kept = audio;
                }
                """
            )
        );

    [Fact]
    public Task A_generic_node_and_one_in_a_generic_class_get_files_named_by_metadata() =>
        Verify(
            Generate.RunPreview(
                new InjectionGenerator(),
                Godot,
                Composition,
                Services,
                """
                using Loum.Presentation;
                namespace Game.Rules;
                public abstract partial class Door<T> : Godot.Node
                {
                    [Inject] public IAudio? Audio { get; set; }
                }

                public partial class Doors<T>
                {
                    public partial class Hatch : Godot.Node
                    {
                        [Inject] public IAudio? Audio { get; set; }
                    }
                }
                """
            )
        );

    [Fact]
    public Task A_record_composition_is_an_error() =>
        Verify(
            Generate.RunPreview(
                new InjectionGenerator(),
                Godot,
                Services,
                """
                [assembly: Loum.Presentation.LoumComposition(typeof(Game.Rules.Composition))]
                namespace Game.Rules;
                internal sealed partial record Composition;
                """
            )
        );

    [Fact]
    public Task A_composition_nested_in_a_struct_or_a_class_not_partial_is_an_error() =>
        Verify(
            Generate.RunPreview(
                new InjectionGenerator(),
                Godot,
                Services,
                """
                [assembly: Loum.Presentation.LoumComposition(typeof(Game.Rules.Outer.Composition))]
                namespace Game.Rules;
                internal class Outer
                {
                    internal sealed partial class Composition;
                }
                """
            )
        );

    /// <summary>
    /// The whole chain as the game builds it: the kit's global setup, the game's composition, Pure.DI's generator and
    /// this one; then a node constructed as Godot does, with no argument, has its members filled, a subclass's too.
    /// </summary>
    [Fact]
    public void With_PureDI_a_constructed_node_has_its_members_filled()
    {
        var sources = new[]
        {
            Godot,
            Services,
            """
                using System.Diagnostics;
                using Godot;
                using Loum.Presentation;
                using Pure.DI;
                namespace Kit;
                internal static partial class Injection
                {
                    [Conditional("DI")]
                    private static void Setup() =>
                        DI.Setup("", CompositionKind.Global)
                            .OrdinalAttribute<InjectAttribute>(1)
                            .TagAttribute<InjectAttribute>()
                            .Builders<Node, InjectAttribute>("BuildUp", searchInCompilation: true);
                }
                """,
            """
                using System.Diagnostics;
                using Pure.DI;
                [assembly: Loum.Presentation.LoumComposition(typeof(Game.Rules.Composition))]
                namespace Game.Rules;
                internal sealed partial class Composition
                {
                    [Conditional("DI")]
                    private static void Setup() =>
                        DI.Setup(nameof(Composition))
                            .Bind().As(Lifetime.Singleton).To<Quiet>()
                            .Bind("loud").To<Loud>();
                }
                internal sealed class Quiet : IAudio { public string Name => "quiet"; }
                internal sealed class Loud : IAudio { public string Name => "loud"; }
                """,
            """
                using Loum.Presentation;
                namespace Game.Rules;
                public partial class Door : Godot.Node
                {
                    [Inject] public IAudio? Audio { get; set; }
                }
                public sealed partial class GreenDoor : Door
                {
                    [Inject("loud")] public IAudio? Bell;
                    public string? Opened;
                    [Inject] public void Open(IAudio audio) => Opened = audio.Name;
                    // What the README recommends: an internal member, and private storage assigned by an internal method.
                    [Inject("loud")] internal IAudio? Knocker { get; set; }
                    private IAudio? _hinge;
                    [Inject] internal void Inject(IAudio hinge) => _hinge = hinge;
                    public string Kept => $"{Knocker?.Name} {_hinge?.Name}";
                }
                public partial class Wall : Godot.Node
                {
                    public partial Wall();
                    [Inject] public IAudio? Audio { get; set; }
                }
                public static class Probe
                {
                    public static string Run()
                    {
                        var green = new GreenDoor();
                        var wall = new Wall();
                        return $"{green.Audio?.Name} {green.Bell?.Name} {green.Opened} {wall.Audio?.Name} {green.Kept}";
                    }
                }
                """,
        };

        var result = Run(sources);

        Assert.Equal("quiet loud quiet quiet loud quiet", result);
    }

    // Compiles the sources with Pure.DI's generator and this one, as the game's build does, and runs Probe.Run.
    private static string Run(string[] sources)
    {
        var compilation = CSharpCompilation.Create(
            "Game.Rules",
            sources.AsValueEnumerable().Select(source => CSharpSyntaxTree.ParseText(source, PureDiParse)).ToArray(),
            References,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable
            )
        );
        var generators = PureDi().AsValueEnumerable().Append(new InjectionGenerator().AsSourceGenerator()).ToArray();
        CSharpGeneratorDriver
            .Create(generators, parseOptions: PureDiParse)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var run);
        var errors = run.AsValueEnumerable()
            .Concat(output.GetDiagnostics())
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(diagnostic => diagnostic.ToString())
            .ToArray();
        Assert.Empty(errors);

        using var image = new MemoryStream();
        var emitted = output.Emit(image);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext("Injection", isCollectible: true);
        try
        {
            var probe = context.LoadFromStream(image).GetType("Game.Rules.Probe");
            Assert.NotNull(probe);
            var method = probe.GetMethod("Run");
            Assert.NotNull(method);
            var result = method.Invoke(null, null) as string;
            Assert.NotNull(result);
            return result;
        }
        finally
        {
            context.Unload();
        }
    }

    private static readonly CSharpParseOptions PureDiParse = new(LanguageVersion.Preview);

    private static readonly MetadataReference[] References = AppDomain
        .CurrentDomain.GetAssemblies()
        .AsValueEnumerable()
        .Where(assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
        .Append(typeof(Loum.Presentation.InjectAttribute).Assembly)
        .Distinct()
        .Select(assembly => (MetadataReference)MetadataReference.CreateFromFile(assembly.Location))
        .ToArray();

    // Pure.DI's generator from its package, the build for the Roslyn these tests compile with.
    private static ISourceGenerator[] PureDi()
    {
        var package = typeof(InjectionGeneratorTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .AsValueEnumerable()
            .First(attribute => attribute.Key == "PureDIPackage")
            .Value!; // !: the project file always sets it, from GeneratePathProperty
        var path = Path.Combine(package, "analyzers", "dotnet", "roslyn4.8", "cs", "Pure.DI.dll");
        return [.. new AnalyzerFileReference(path, new Loader()).GetGenerators(LanguageNames.CSharp)];
    }

    private sealed class Loader : IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath) { }

        public Assembly LoadFromPath(string fullPath) => Assembly.LoadFrom(fullPath);
    }
}
