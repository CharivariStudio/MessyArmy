using System.Diagnostics;
using Godot;
using Loum.Presentation;
using Loum.Presentation.Console;
using Loum.Presentation.Scenes;
using Pure.DI;

namespace Loum.GodotKit;

/// <summary>
/// The kit's part of every composition in the game's assembly (decision 477), a Pure.DI global setup: a member marked
/// [Inject] is an injection point, its tag and ordinal read from the attribute, and each node class with one gets a
/// <c>BuildUp</c>, which the constructor Loum.Godot.Generators writes for it calls. Only those classes: the setup's file
/// sees every Godot node type, which <c>Builders&lt;Node&gt;</c> alone would all take (decision 477's prototype).
/// </summary>
internal static partial class Injection
{
    [Conditional("DI")]
    private static void Setup() =>
        DI.Setup("", CompositionKind.Global)
            .OrdinalAttribute<InjectAttribute>(1)
            .TagAttribute<InjectAttribute>()
            .Builders<Node, InjectAttribute>("BuildUp", searchInCompilation: true)
            // The scenes: every game gets them.
            .Bind<ISceneService>()
            .As(Lifetime.Singleton)
            .To<SceneService>()
            // The in-game console (#227): one for the game, its view and every node with commands sharing it.
            .Bind<IConsole>()
            .As(Lifetime.Singleton)
            .To<CommandConsole>();
}
