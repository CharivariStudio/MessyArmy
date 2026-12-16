#if TOOLS
using Godot;
using Loum.Presentation;
using Loum.Values;

namespace Loum.GodotKit.Editor;

/// <summary>
/// In the editor only, what a <see cref="FootprintNode"/>'s colliders block (#149, decision 443): an internal child of
/// it, drawing over the art each sub-tile they block with the element standing at a tile's centre, read through the
/// same path as Write footprints (<see cref="FootprintShapes.Read(Node, Isometric)"/>, then
/// <see cref="Footprints.Of(int, Shapes, ValueTuple{int, int})"/> at the game's sub-tiles), and what its node warns of.
/// It reads them a few times a second, so a collider moved, resized, added, removed, enabled or disabled shows within
/// one read, without following each node's signals. Never in a game that runs: <see cref="FootprintNode"/> adds it only
/// in the editor.
/// </summary>
[Tool]
internal sealed partial class FootprintPreview : Node2D
{
    // How often the colliders are read, in seconds: often enough to follow a drag, few enough to cost nothing.
    private const double Every = 0.2;

    private static readonly Color Fill = new(1f, 0.35f, 0.1f, 0.35f);
    private static readonly Color Edge = new(1f, 0.35f, 0.1f, 0.9f);

    private EditorGame? _game;
    private Isometric? _projection;
    private int _subTiles;
    private DateTime _read; // when the generated file was last written, as read
    private string? _generated; // its text then
    private Footprint? _blocked;
    private double _since = Every; // the first frame reads them

    // The scene's root whose colliders it reads: its parent, asked each time, so a reload of the assembly, which keeps
    // the nodes but not every C# field, never leaves it reading nothing.
    private FootprintNode? Root => GetParent() as FootprintNode;

    /// <summary>What its node warns of now (<see cref="FootprintNode._GetConfigurationWarnings"/>).</summary>
    public string[] Warnings { get; private set; } = [];

    /// <summary>
    /// What <paramref name="root"/>'s colliders block standing at a tile's centre, through <paramref name="projection"/>
    /// at <paramref name="subTiles"/> a side (<paramref name="game"/>'s, read once by the caller), null when nothing, or
    /// when its box is unticked; and what its node warns of, the scene being the one at
    /// <paramref name="path"/> (empty when it's in no file): no collider (and that the build then fails, when the map
    /// places it), a collider the tool can't read or blocking nothing, a scene in no element's list, and a footprint
    /// out of date, what the colliders give not being what <paramref name="generated"/> holds, the text of the data's
    /// generated file (null when there's none): read from the file, so whatever wrote it, or failed to, counts.
    /// </summary>
    public static (Footprint? Blocked, string[] Warnings) Look(
        FootprintNode root,
        EditorGame game,
        Isometric projection,
        int subTiles,
        string path,
        string? generated
    )
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(projection);
        ArgumentNullException.ThrowIfNull(path);
        if (!root.FootprintFromColliders)
            return (null, []);
        var warnings = new List<string>();
        var element = path.Length > 0 ? FootprintSave.Element(game, path) : null;
        if (path.Length > 0 && element is null)
        {
            warnings.Add(
                $"This scene is no element's in the game's list (`{EditorGame.Setting}`): saving it writes no footprint."
            );
        }
        Footprint? blocked = null;
        try
        {
            var shapes = FootprintShapes.Read(root, projection);
            if (shapes.Length == 0)
            {
                warnings.Add(
                    "No collider: this object blocks nothing, and saving the scene removes its footprint"
                        + (
                            element is not null && game.Placed(element)
                                ? "; the map places this object, so the data's check then refuses it and the build fails until a collider is back"
                                : ""
                        )
                        + ". Draw what it blocks as a CollisionShape2D or a CollisionPolygon2D under a StaticBody2D, or untick Footprint From Colliders to keep the footprint written."
                );
            }
            if (
                element is not null
                && !FootprintCommand.Current(generated, FootprintCommand.Key(element), shapes, subTiles)
            )
            {
                warnings.Add(
                    $"Footprint out of date: what its colliders block isn't what `{FootprintCommand.GeneratedFile}` holds. Save the scene, or run Write footprints."
                );
            }
            if (shapes.Length > 0)
            {
                blocked = Footprints.Of(subTiles, new Shapes(shapes), Footprints.TileCentre);
                if (blocked is null || blocked.Masks.Empty) // one that cuts a tile by its centre alone blocks nothing
                {
                    warnings.Add(
                        $"Its colliders cover no sub-tile's centre at {subTiles} sub-tiles a tile, so saving the scene writes no footprint: draw what it blocks."
                    );
                }
            }
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) // what the tool would refuse
        {
            warnings.Add(e.Message);
        }
        return (blocked, [.. warnings]);
    }

    /// <inheritdoc/>
    public override void _Ready() => ZIndex = 1; // over the art, which sits at its root's own

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        _since += delta;
        if (_since < Every || Root is not { } root)
            return;
        _since = 0;
        Footprint? blocked;
        string[] warnings;
        try
        {
            if (_game is null)
            {
                // Once: the data's sub-tiles and the map's tile size change only with a build, which makes it anew.
                var game = EditorGame.Load();
                (_projection, _subTiles, _game) = (game.Projection, game.SubTiles, game);
            }
            var file = Path.Combine(ProjectSettings.GlobalizePath(_game.DataFolder), FootprintCommand.GeneratedFile);
            // Read again only when it was written since: five reads a second of an unchanged file cost nothing.
            var written = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : default;
            if (written != _read)
                (_read, _generated) = (written, written == default ? null : File.ReadAllText(file));
            (blocked, warnings) = Look(root, _game, _projection!, _subTiles, root.SceneFilePath, _generated); // !: set with the game
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) // no game named, no map's TileSet, or the file unread: said on the node
        {
            (blocked, warnings) = (null, [e.Message]);
        }
        if (!warnings.AsSpan().SequenceEqual(Warnings))
        {
            Warnings = warnings;
            root.UpdateConfigurationWarnings();
        }
        if (blocked != _blocked)
        {
            _blocked = blocked;
            QueueRedraw();
        }
    }

    /// <inheritdoc/>
    public override void _Draw()
    {
        if (_blocked is not { } footprint || _projection is not { } projection)
            return;
        var masks = footprint.Masks;
        var n = masks.SubTiles;
        // The element's origin, its root's, is the point it stands on: a tile's centre here.
        var (cx, cy) = Footprints.TileCentre;
        var origin = projection.MilliTilesToScreen(cx, cy).ToVector2();
        for (var ty = 0; ty < masks.Height; ty++)
        {
            for (var tx = 0; tx < masks.Width; tx++)
            {
                var mask = masks[tx, ty];
                for (var sy = 0; sy < n; sy++)
                {
                    for (var sx = 0; sx < n; sx++)
                    {
                        if ((mask & TileMasks.Bit(n, sx, sy)) == 0)
                            continue;
                        // In sub-tiles from the corner of the tile it stands on.
                        int x = ((footprint.From.X + tx) * n) + sx,
                            y = ((footprint.From.Y + ty) * n) + sy;
                        Vector2[] corners =
                        [
                            Corner(projection, n, x, y) - origin,
                            Corner(projection, n, x + 1, y) - origin,
                            Corner(projection, n, x + 1, y + 1) - origin,
                            Corner(projection, n, x, y + 1) - origin,
                        ];
                        DrawColoredPolygon(corners, Fill);
                        DrawPolyline([.. corners, corners[0]], Edge);
                    }
                }
            }
        }
    }

    // A corner of sub-tile (x, y), counted in sub-tiles of `n` a tile, in the map's pixels.
    private static Vector2 Corner(Isometric projection, int n, int x, int y) =>
        projection.TilesToScreen((double)x / n, (double)y / n).ToVector2();
}
#endif
