using System.Runtime.Loader;
using Loum.Godot.Generators.Injection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Loum.Generators.Tests;

/// <summary>
/// A scene's services (decision 486): what the injection generator writes for a node marked [ProvideToScene], what
/// the scene generator writes for a property marked [InjectFromScene], each of their errors, and, run on stand-ins
/// for Godot's tree and the kit's SceneServices, a provider found from below and gone once it leaves. The snapshots
/// are in Snapshots/SceneServicesGeneratorTests.*.verified.*.
/// </summary>
public class SceneServicesGeneratorTests
{
    // Godot's tree, as much of it as the generated code uses: a node's owner and parent, its tree signals, its
    // metadata; AddChild and RemoveChild send the signals down the subtree, as Godot does.
    private const string Godot = """
        namespace Godot
        {
            public class GodotObject { public static bool IsInstanceValid(GodotObject? held) => held is not null; }
            public class Node : GodotObject
            {
                private readonly System.Collections.Generic.List<Node> _children = new();
                private readonly System.Collections.Generic.Dictionary<string, object> _meta = new();
                private Node? _parent;
                private bool _inTree;
                public Node? Owner { get; set; }
                public event System.Action? TreeEntered;
                public event System.Action? TreeExiting;
                public Node? GetParent() => _parent;
                public bool IsInsideTree() => _inTree;
                public bool HasMeta(string name) => _meta.ContainsKey(name);
                public object GetMeta(string name) => _meta[name];
                public void SetMeta(string name, object value) => _meta[name] = value;
                public void RemoveMeta(string name) => _meta.Remove(name);
                public void EnterAsRoot() => Enter();
                public void AddChild(Node child)
                {
                    child._parent = this;
                    _children.Add(child);
                    if (_inTree)
                        child.Enter();
                }
                public void RemoveChild(Node child)
                {
                    if (_inTree)
                        child.Exit();
                    _children.Remove(child);
                    child._parent = null;
                }
                private void Enter()
                {
                    _inTree = true;
                    TreeEntered?.Invoke();
                    foreach (var child in _children)
                        child.Enter();
                }
                private void Exit()
                {
                    foreach (var child in _children)
                        child.Exit();
                    TreeExiting?.Invoke();
                    _inTree = false;
                }
            }
            public static class Engine { public static bool IsEditorHint() => false; }
            [System.AttributeUsage(System.AttributeTargets.All)] public sealed class ExportAttribute : System.Attribute { }
            [System.AttributeUsage(System.AttributeTargets.Class)] public sealed class ToolAttribute : System.Attribute { }
        }
        """;

    // The kit's SceneServices, as it holds them: metadata on the scene's root, found by walking up.
    private const string Kit = """
        namespace Loum.GodotKit
        {
            public static class SceneServices
            {
                public static void Offer<T>(global::Godot.Node scene, T service) where T : class => scene.SetMeta(typeof(T).FullName!, service);
                public static void Withdraw<T>(global::Godot.Node scene, T service) where T : class
                {
                    if (scene.HasMeta(typeof(T).FullName!) && ReferenceEquals(scene.GetMeta(typeof(T).FullName!), service))
                        scene.RemoveMeta(typeof(T).FullName!);
                }
                public static bool TryGetInScene<T>(this global::Godot.Node from, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out T? service) where T : class
                {
                    for (var node = from; node is not null; node = node.GetParent())
                    {
                        if (node.HasMeta(typeof(T).FullName!) && node.GetMeta(typeof(T).FullName!) is T found)
                        {
                            service = found;
                            return true;
                        }
                    }
                    service = null;
                    return false;
                }
            }
        }
        """;

    private const string Composition = """
        [assembly: Loum.Presentation.LoumComposition(typeof(Game.Rules.Composition))]
        namespace Game.Rules;
        internal sealed partial class Composition;
        """;

    private const string Services = """
        namespace Game.Rules;
        public interface ITime { float Scale { get; } }
        public interface IWeather { string Sky { get; } }
        public interface IAudio { string Name { get; } }
        """;

    [Fact]
    public Task A_provider_offers_itself_from_its_constructor_with_or_without_Inject() =>
        Verify(
            Generate.RunPreview(
                new InjectionGenerator(),
                Godot,
                Composition,
                Services,
                """
                using Loum.Presentation;
                namespace Game.Rules;

                // Providing alone: a constructor with the hooks, no composition used.
                [ProvideToScene(typeof(ITime))]
                public sealed partial class Clock : Godot.Node, ITime
                {
                    public float Scale => 1;
                }

                // Injecting and providing two services: one constructor does both.
                [ProvideToScene(typeof(ITime))]
                [ProvideToScene(typeof(IWeather))]
                public sealed partial class Sky : Godot.Node, ITime, IWeather
                {
                    [Inject] internal IAudio? Audio { get; set; }
                    public float Scale => 2;
                    public string Sky => "blue";
                }

                // Its own constructor, calling InjectDependencies(): the hooks are in it.
                [ProvideToScene(typeof(ITime))]
                public sealed partial class Hourglass : Godot.Node, ITime
                {
                    public Hourglass() { Sand = 3; InjectDependencies(); }
                    public int Sand { get; }
                    public float Scale => Sand;
                }

                // A subclass of an injected node: its base builds it up; its constructor only provides.
                public abstract partial class Door : Godot.Node
                {
                    [Inject] internal IAudio? Audio { get; set; }
                }
                [ProvideToScene(typeof(IWeather))]
                public sealed partial class Window : Door, IWeather
                {
                    public string Sky => "grey";
                }

                // A partial constructor gets its body; a service named twice is offered once.
                [ProvideToScene(typeof(ITime))]
                [ProvideToScene(typeof(ITime))]
                public sealed partial class Bell : Godot.Node, ITime
                {
                    public partial Bell();
                    public float Scale => 1;
                }
                """
            )
        );

    [Fact]
    public Task A_provider_that_is_not_what_it_provides_or_breaks_a_constructor_rule_is_an_error() =>
        Verify(
            Generate.RunPreview(
                new InjectionGenerator(),
                Godot,
                Services,
                """
                using Loum.Presentation;
                namespace Game.Rules;
                public struct Tick { }

                [ProvideToScene(typeof(ITime))]
                public sealed partial class NotATime : Godot.Node { }

                [ProvideToScene(typeof(Tick))]
                public sealed partial class AStruct : Godot.Node { }

                [ProvideToScene(typeof(ITime))]
                public sealed class NotPartial : Godot.Node, ITime { public float Scale => 1; }

                [ProvideToScene(typeof(ITime))]
                public sealed partial class OwnConstructor : Godot.Node, ITime
                {
                    public OwnConstructor() { }
                    public float Scale => 1;
                }

                [Godot.Tool]
                [ProvideToScene(typeof(ITime))]
                public sealed partial class Tool : Godot.Node, ITime { public float Scale => 1; }

                // Not a node: it's in no scene.
                [ProvideToScene(typeof(ITime))]
                public sealed class Plain : ITime { public float Scale => 1; }

                public static class Helpers { }

                [ProvideToScene(typeof(Helpers))]
                public sealed partial class AStatic : Godot.Node { }

                // A type that doesn't exist: the compiler's error alone, nothing of the generator's.
                [ProvideToScene(typeof(Missing))]
                public sealed partial class Unresolved : Godot.Node { }
                """
            )
        );

    [Fact]
    public Task A_property_from_the_scene_gets_its_getter_nullable_or_throwing() =>
        Verify(
            Generate.RunPreview(
                new FromSceneGenerator(),
                Godot,
                Services,
                """
                using Loum.Presentation;
                namespace Game.Rules;
                public sealed partial class Unit : Godot.Node
                {
                    [InjectFromScene] internal partial ITime? Time { get; }
                    [InjectFromScene] public partial IWeather Weather { get; }
                }

                public static partial class Units
                {
                    internal sealed partial class Flag : Godot.Node
                    {
                        [InjectFromScene] private partial ITime? Time { get; }
                    }
                }
                """,
                // In the global namespace, its property with no modifier.
                """
                using Loum.Presentation;
                public sealed partial class Banner : Godot.Node
                {
                    [InjectFromScene] partial Game.Rules.ITime? Time { get; }
                }
                """
            )
        );

    [Fact]
    public Task A_property_the_scene_cant_fill_is_an_error_and_its_class_gets_nothing() =>
        Verify(
            Generate.RunPreview(
                new FromSceneGenerator(),
                Godot,
                Services,
                """
                using Loum.Presentation;
                namespace Game.Rules;
                public sealed partial class Unit : Godot.Node
                {
                    [InjectFromScene] internal ITime? NotPartial { get; }
                    [InjectFromScene] internal partial ITime? WithSetter { get; set; }
                    [InjectFromScene] internal static partial ITime? Static { get; }
                    [InjectFromScene] internal partial int Number { get; }
                }

                public sealed class NotPartialClass : Godot.Node
                {
                    [InjectFromScene] internal ITime? Time { get; }
                }

                public sealed partial class NotANode
                {
                    [InjectFromScene] internal partial ITime? Time { get; }
                }

                file sealed partial class FileLocal : Godot.Node
                {
                    [InjectFromScene] internal partial ITime? Time { get; }
                }

                public sealed partial class Indexed : Godot.Node
                {
                    [InjectFromScene] internal ITime? this[int index] => null;
                }

                // A Godot class: Godot would read it as the script's variable.
                public sealed partial class Parented : Godot.Node
                {
                    [InjectFromScene] internal partial Godot.Node? Parent { get; }
                }
                """
            )
        );

    /// <summary>
    /// The whole round on stand-ins: a scene whose root holds a provider and, deeper, a user; the user finds the
    /// provider once in the tree, not before; a node of another scene doesn't; the provider gone, neither the user nor
    /// a new one finds it, and a non-nullable one throws.
    /// </summary>
    [Fact]
    public void A_user_finds_its_scenes_provider_and_none_once_it_leaves()
    {
        var result = Run(
            Godot,
            Kit,
            Services,
            """
            using Loum.Presentation;
            namespace Game.Rules;
            [ProvideToScene(typeof(ITime))]
            public sealed partial class Clock : Godot.Node, ITime
            {
                public float Scale => 2;
            }
            public sealed partial class Unit : Godot.Node
            {
                [InjectFromScene] internal partial ITime? Time { get; }
                [InjectFromScene] internal partial ITime Required { get; }
                public string Read() => Time?.Scale.ToString() ?? "none";
                public string ReadRequired()
                {
                    try { return Required.Scale.ToString(); }
                    catch (System.InvalidOperationException) { return "thrown"; }
                }
            }
            public static class Probe
            {
                public static string Run()
                {
                    var world = new Godot.Node();
                    world.EnterAsRoot();
                    var game = new Godot.Node();
                    var clock = new Clock { Owner = game };
                    var units = new Godot.Node { Owner = game };
                    var unit = new Unit { Owner = game };
                    game.AddChild(clock);
                    game.AddChild(units);
                    units.AddChild(unit);
                    var before = unit.Read(); // not in the tree yet
                    world.AddChild(game);
                    var inGame = unit.Read() + " " + unit.ReadRequired();
                    var menu = new Godot.Node();
                    var other = new Unit { Owner = menu };
                    menu.AddChild(other);
                    world.AddChild(menu);
                    var inMenu = other.Read() + " " + other.ReadRequired();
                    game.RemoveChild(clock);
                    var late = new Unit();
                    units.AddChild(late);
                    return $"{before} | {inGame} | {inMenu} | {late.Read()} {late.ReadRequired()} | {unit.Read()}";
                }
            }
            """
        );

        // Once the provider left, neither the user that had found it nor one that came after finds one.
        Assert.Equal("none | 2 2 | none thrown | none thrown | none", result);
    }

    // Compiles the sources with both generators, as the game's build does, and runs Probe.Run.
    private static string Run(params string[] sources)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = Generate
            .Compilation()
            .WithOptions(
                new CSharpCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary,
                    nullableContextOptions: NullableContextOptions.Enable
                )
            )
            .AddSyntaxTrees(
                sources.AsValueEnumerable().Select(source => CSharpSyntaxTree.ParseText(source, parse)).ToArray()
            );
        CSharpGeneratorDriver
            .Create(
                [new InjectionGenerator().AsSourceGenerator(), new FromSceneGenerator().AsSourceGenerator()],
                parseOptions: parse
            )
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var run);
        var errors = run.AsValueEnumerable()
            .Concat(output.GetDiagnostics())
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(diagnostic => diagnostic.ToString())
            .ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors));

        using var image = new MemoryStream();
        var emitted = output.Emit(image);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext("SceneServices", isCollectible: true);
        try
        {
            var probe = context.LoadFromStream(image).GetType("Game.Rules.Probe");
            Assert.NotNull(probe);
            var result = probe.GetMethod("Run")?.Invoke(null, null) as string;
            Assert.NotNull(result);
            return result;
        }
        finally
        {
            context.Unload();
        }
    }
}
