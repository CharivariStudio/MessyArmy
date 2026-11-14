using Godot;
using Loum.GodotKit;
using Loum.Presentation;
using Loum.Values;

namespace Messy.Presenter;

/// <summary>
/// One map object on the map (#131, decisions 437 and 444), the root of its scene (<c>Art/Objects/</c>): placed by
/// <see cref="ObjectsView"/> where it stands, to the milli-tile, through the map's projection, and Y-sorted with the
/// units by that point. Its scene is drawn round its origin, the point it stands on, the collision shapes of its
/// <c>StaticBody2D</c> what it blocks (#143): Loum's editor tool writes them into the data as its footprint's shapes,
/// which the sim moves to where it stands. Until its art comes, a placeholder: each sub-tile its shapes block there a
/// flat diamond of <see cref="Color"/>, drawn through the map's projection, so it lies on the sub-tiles the sim blocks
/// at any tile size and any number of sub-tiles a tile. A <see cref="FootprintNode"/> (#149, decision 443): its box,
/// Footprint From Colliders, has the editor show what its shapes block and write its footprint when the scene is saved;
/// a <c>[Tool]</c> for that, its own code running only in a game.
/// </summary>
[Tool]
public sealed partial class MapObjectMarker : FootprintNode
{
    private Isometric? _projection;
    private Footprint? _footprint;

    /// <summary>The placeholder's colour.</summary>
    [Export]
    public Color Color { get; set; } = Colors.Magenta;

    /// <summary>
    /// Puts it at <paramref name="at"/>, in milli-tiles, on the map that <paramref name="projection"/> draws, blocking
    /// what <paramref name="footprint"/> masks there (null for nothing), its <see cref="Footprint.From"/> a tile of the
    /// map: its position the point it stands on, by which Godot's Y-sort orders it with the units. Placed again, it
    /// moves.
    /// </summary>
    public void Place(Isometric projection, (int X, int Y) at, Footprint? footprint)
    {
        ArgumentNullException.ThrowIfNull(projection);
        (_projection, _footprint) = (projection, footprint);
        // Its static bodies, at any depth, as the tool reads them, are the tool's source only, what blocks being the
        // sim's, from the data: dropped, the deepest first.
        var bodies = FindChildren("*", nameof(StaticBody2D), recursive: true, owned: false);
        for (var i = bodies.Count - 1; i >= 0; i--)
        {
            bodies[i].GetParent().RemoveChild(bodies[i]);
            bodies[i].Free();
        }
        Position = projection.MilliTilesToScreen(at.X, at.Y).ToVector2();
        QueueRedraw();
    }

    /// <summary>How many sub-tiles it draws: what the smoke run counts.</summary>
    public int Drawn { get; private set; }

    /// <inheritdoc/>
    public override void _Draw()
    {
        Drawn = 0;
        if (_footprint is not { } footprint)
            return;
        var masks = footprint.Masks;
        var n = masks.SubTiles;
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
                        // In sub-tiles from the map's corner.
                        int x = ((footprint.From.X + tx) * n) + sx,
                            y = ((footprint.From.Y + ty) * n) + sy;
                        DrawColoredPolygon(
                            [
                                Point(n, x, y) - Position,
                                Point(n, x + 1, y) - Position,
                                Point(n, x + 1, y + 1) - Position,
                                Point(n, x, y + 1) - Position,
                            ],
                            Color
                        );
                        Drawn++;
                    }
                }
            }
        }
    }

    // A corner of sub-tile (x, y), counted in sub-tiles of `n` a tile from the map's corner, in the map's pixels.
    private Vector2 Point(int n, int x, int y) => _projection!.TilesToScreen((double)x / n, (double)y / n).ToVector2(); // !: placed first
}
