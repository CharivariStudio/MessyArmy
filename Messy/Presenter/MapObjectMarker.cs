using Godot;
using Loum.GodotKit;
using Loum.Presentation;
using Loum.Values;

namespace Messy.Presenter;

/// <summary>
/// One map object on the map (#131, decision 437), the root of its scene (<c>Art/Objects/</c>): placed by
/// <see cref="ObjectsView"/> at the front corner of what it blocks, by which Godot's Y-sort orders it with the units.
/// Until its art comes, a placeholder: each sub-tile its footprint blocks a flat diamond of <see cref="Color"/>, drawn
/// through the map's projection, so it lies on the sub-tiles the sim blocks at any tile size. Its scene is drawn with
/// its origin at the centre of its tile, the collision shapes of its <c>StaticBody2D</c> what it blocks (#143): Loum's
/// editor tool writes them into the data as its footprint.
/// </summary>
public sealed partial class MapObjectMarker : Node2D
{
    private Isometric? _projection;
    private Footprint? _footprint;
    private (int X, int Y) _tile;
    private Vector2 _shifted; // how far its children are moved from where the scene draws them

    /// <summary>The placeholder's colour.</summary>
    [Export]
    public Color Color { get; set; } = Colors.Magenta;

    /// <summary>
    /// Puts it on tile <paramref name="tile"/> of the map that <paramref name="projection"/> draws, blocking what
    /// <paramref name="footprint"/> masks: its position the bottom corner, on screen, of its sub-tiles, where a unit
    /// in front of it stands lower. Placed again, it moves, its children with it.
    /// </summary>
    public void Place(Isometric projection, (int X, int Y) tile, Footprint footprint)
    {
        ArgumentNullException.ThrowIfNull(projection);
        ArgumentNullException.ThrowIfNull(footprint);
        (_projection, _tile, _footprint) = (projection, tile, footprint);
        // The front corner: the blocked sub-tile furthest along x + y, its far corner.
        var front = double.NegativeInfinity;
        var at = Vector2.Zero;
        foreach (var (x, y) in Blocked())
        {
            var corner = Point(x + 1, y + 1);
            if (corner.Y > front)
                (front, at) = (corner.Y, corner);
        }
        // The scene is drawn round its tile's centre, as the editor tool reads its collision shapes (#143): the root
        // moved to the front corner, its children move back by as much, so its art stays where it was drawn; placed
        // again, they move by the difference only. Its static bodies, at any depth, as the tool reads them, are the
        // tool's source only, what blocks being the sim's, from the data: dropped, the deepest first.
        var bodies = FindChildren("*", nameof(StaticBody2D), recursive: true, owned: false);
        for (var i = bodies.Count - 1; i >= 0; i--)
        {
            bodies[i].GetParent().RemoveChild(bodies[i]);
            bodies[i].Free();
        }
        const int Half = TileMasks.SubTiles / 2; // a tile's centre, in sub-tiles from its corner
        var shift = Point((tile.X * TileMasks.SubTiles) + Half, (tile.Y * TileMasks.SubTiles) + Half) - at;
        var by = shift - _shifted;
        foreach (var child in GetChildren())
        {
            if (child is Node2D node)
                node.Position += by;
            else if (child is Control control)
                control.Position += by;
        }
        _shifted = shift;
        Position = at;
        QueueRedraw();
    }

    /// <summary>How many sub-tiles it draws: what the smoke run counts.</summary>
    public int Drawn { get; private set; }

    /// <inheritdoc/>
    public override void _Draw()
    {
        Drawn = 0;
        foreach (var (x, y) in Blocked())
        {
            DrawColoredPolygon(
                [
                    Point(x, y) - Position,
                    Point(x + 1, y) - Position,
                    Point(x + 1, y + 1) - Position,
                    Point(x, y + 1) - Position,
                ],
                Color
            );
            Drawn++;
        }
    }

    // Each sub-tile its footprint blocks, in sub-tiles from the map's corner.
    private IEnumerable<(int X, int Y)> Blocked()
    {
        if (_footprint is not { } footprint)
            yield break;
        var masks = footprint.Masks;
        for (var ty = 0; ty < masks.Height; ty++)
        {
            for (var tx = 0; tx < masks.Width; tx++)
            {
                var mask = masks[tx, ty];
                for (var sy = 0; sy < TileMasks.SubTiles; sy++)
                {
                    for (var sx = 0; sx < TileMasks.SubTiles; sx++)
                    {
                        if ((mask & TileMasks.Bit(sx, sy)) == 0)
                            continue;
                        yield return (
                            ((_tile.X + footprint.From.X + tx) * TileMasks.SubTiles) + sx,
                            ((_tile.Y + footprint.From.Y + ty) * TileMasks.SubTiles) + sy
                        );
                    }
                }
            }
        }
    }

    // A corner of sub-tile (x, y), counted in sub-tiles from the map's corner, in the map's pixels.
    private Vector2 Point(int x, int y) =>
        _projection!.TilesToScreen((double)x / TileMasks.SubTiles, (double)y / TileMasks.SubTiles).ToVector2(); // !: placed first
}
