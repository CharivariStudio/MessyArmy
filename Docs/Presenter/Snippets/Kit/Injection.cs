using Godot;
using Loum.Presentation;
using Loum.Presentation.Console;

namespace Messy.Snippets;

#region Inject
/// <summary>A node given the game's console by the composition, which binds every client service.</summary>
internal sealed partial class CameraCommands : Node
{
    [Inject]
    internal IConsole Console { get; set; } = null!; // !: filled in the constructor, before _EnterTree

    public override void _EnterTree() => Console.Add(this);

    public override void _ExitTree() => Console.Remove(this);

    /// <summary>Says where the camera looks.</summary>
    [ConsoleCommand("camera.where")]
    public string Where() => GetViewport().GetCamera2D()?.GlobalPosition.ToString() ?? "no camera";
}
#endregion

#region SceneServices
/// <summary>The game's speed, a service only the game's scene has: no menu does.</summary>
internal interface IGameSpeed
{
    /// <summary>How fast the game runs: 1 for its own speed.</summary>
    float Scale { get; }
}

/// <summary>Offered to the nodes of its scene while it's in the tree.</summary>
[ProvideToScene(typeof(IGameSpeed))]
internal sealed partial class GameSpeed : Node, IGameSpeed
{
    public float Scale { get; set; } = 1;
}

/// <summary>A node of the game's scene, which finds its scene's speed.</summary>
internal sealed partial class Windmill : Node2D
{
    private IGameSpeed? _speed;

    [InjectFromScene]
    internal partial IGameSpeed? Speed { get; } // null in a scene without one; read from _Ready on

    // Read once: a found one is kept, but a miss walks up the tree again at every read.
    public override void _Ready() => _speed = Speed;

    public override void _Process(double delta) => Rotation += (float)delta * (_speed?.Scale ?? 1);
}
#endregion
