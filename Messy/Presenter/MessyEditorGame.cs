#if TOOLS
using Godot;
using Loum.GodotKit.Editor;
using Loum.Presentation;
using Messy.Content;
using Messy.Game;

namespace Messy.Presenter;

/// <summary>
/// What Loum's editor tools need of Messy (#143), named in <c>project.godot</c> under <c>loum/editor/game</c>: the
/// data folder, Messy's program as the build publishes it, the map's projection from <c>Terrain.tres</c>, the sub-tiles
/// its content was baked with, and the map objects whose footprint their scene's collision shapes draw
/// (<see cref="ObjectScenes"/>).
/// </summary>
[Tool]
public sealed partial class MessyEditorGame : EditorGame
{
    // The map's TileSet, the one place the tile size is set (MapView).
    private const string Tiles = "res://Messy/Presenter/Art/Tiles/Terrain.tres";

    /// <inheritdoc/>
    public override string DataFolder => "res://Messy/Data";

    /// <summary>
    /// Messy's program as every build of it publishes it, self-contained, for the language server too (decision 232):
    /// a Godot build of the project builds it first, its content's bake running it. Its folder is the platform the build
    /// published for, which the build writes in <c>artifacts/server/platform.txt</c>; empty when it never ran.
    /// </summary>
    public override string Program
    {
        get
        {
            var server = ProjectSettings.GlobalizePath("res://artifacts/server/");
            var named = Path.Combine(server, "platform.txt");
            if (!File.Exists(named))
                return "";
            var platform = File.ReadAllText(named).Trim();
            return Path.Combine(server, platform, OperatingSystem.IsWindows() ? "Messy.Cli.exe" : "Messy.Cli");
        }
    }

    /// <inheritdoc/>
    public override Isometric Projection =>
        new(
            (
                ResourceLoader.Load<TileSet>(Tiles)
                ?? throw new InvalidOperationException($"`{Tiles}` isn't the map's TileSet: it sets the tile size.")
            )
                .TileSize
                .X
        );

    /// <summary>The data's <c>map: { sub_tiles }</c> as this build baked it (decision 445).</summary>
    public override int SubTiles => MessyObjects.SubTilesOf(BakedContent.Data);

    /// <inheritdoc/>
    public override bool Placed(string element) => MessyObjects.Placed(element);

    /// <inheritdoc/>
    public override IReadOnlyList<(string Element, string Scene)> Footprinted
    {
        get
        {
            var elements = new List<(string, string)>();
            foreach (var (entry, scene) in ObjectScenes.All)
                elements.Add((MessyObjects.Element(entry), scene));
            return elements;
        }
    }
}
#endif
