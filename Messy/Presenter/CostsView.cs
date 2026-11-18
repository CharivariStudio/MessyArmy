using Godot;
#if LOUM_NAMES
using System.Globalization;
using Loum.GodotKit;
using Loum.Presentation;
using Loum.Values;
using Messy.Game;
#endif

namespace Messy.Presenter;

/// <summary>
/// The terrain costs' debug overlay (#111), dev builds only: F2 shows over the map what crossing each tile costs a
/// walker, its diamond darker the dearer (#116), its number written on it, hatches the tiles a walker can't cross, and
/// over every tile, darker, each sub-tile a footprint blocks (decision 437): its tile crossed by nothing under JPSW
/// (decision 433), at its open sub-tiles under the Mosaic (m5b, decision 460), its cost then written on it; F2 again
/// hides it. The costs are the map's, drawn again when an edit changed its tiles (decision 432). Nothing here
/// reaches the sim.
/// </summary>
public sealed partial class CostsView : Node2D
{
    /// <summary>The host whose map it shows.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    /// <summary>The map view it lies over, whose projection it draws with.</summary>
    [Export]
    public NodePath Map { get; set; } = new("../Map");

#if LOUM_NAMES
    private static readonly Color Hatch = new(0.1f, 0.05f, 0.05f, 0.85f);
    private static readonly Color Text = new(1, 1, 1, 0.9f);
    private readonly Vector2[] _diamond = new Vector2[4]; // one tile's corners, filled per tile
    private MessySimHost? _host;
    private Isometric? _projection; // the map view's, read once ready
    private long _edits; // the map's edits when it was last drawn

    /// <inheritdoc/>
    public override void _Ready()
    {
        _host = GetNode<MessySimHost>(Host);
        var map = GetNode<MapView>(Map);
        _projection = map.Size > 0 ? map.Projection : null; // none when its sim or its tile set failed, saying so
        Visible = false; // F2 shows it
    }

    /// <inheritdoc/>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.F2 })
            return;
        Visible = !Visible;
        QueueRedraw(); // drawn once, as it's first shown
        GetViewport().SetInputAsHandled();
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        if (Visible && _host is { Running: true } && _host.Map.Edits != _edits)
            QueueRedraw(); // an edit changed what tiles cost
    }

    /// <inheritdoc/>
    public override void _Draw()
    {
        if (_host is not { Running: true } || _projection is null)
            return;
        var map = _host.Map;
        _edits = map.Edits;
        var walk = map.Terrains.Kind(MessyTerrains.Walk);
        if (walk < 0)
            return; // no terrain says what walking costs: nothing to show
        var dearest = 1;
        for (var terrain = 0; terrain < map.Terrains.Count; terrain++)
            dearest = Math.Max(dearest, map.Terrains.Cost(walk, terrain));
        Masks = 0;
        var font = ThemeDB.FallbackFont;
        var (width, height) = (_projection.TileWidth, _projection.TileHeight);
        var fontSize = Math.Max(6, height / 2);
        for (var y = 0; y < map.Size; y++)
        {
            for (var x = 0; x < map.Size; x++)
            {
                var cost = map.Cost(walk, x, y);
                if (cost == 0)
                {
                    Hatched(x, y);
                    Masked(x, y, map.SubTiles, map.Mask(x, y));
                    continue;
                }
                // The cheapest a light veil, the dearest nearly black: a shade the costs' range spreads over.
                DrawColoredPolygon(
                    Diamond(x, y),
                    new Color(0, 0, 0, 0.15f + (0.55f * (cost - 1) / Math.Max(1, dearest - 1)))
                );
                Masked(x, y, map.SubTiles, map.Mask(x, y)); // a cut tile crossed at its open sub-tiles
                var text = cost.ToString(CultureInfo.InvariantCulture);
                var centre = _projection.TileCentre(x, y).ToVector2();
                var baseline = centre + new Vector2(-width / 2f, fontSize * 0.35f);
                DrawString(font, baseline, text, HorizontalAlignment.Center, width, fontSize, Text);
            }
        }
    }

    // The tile's diamond: its corners projected, top, right, bottom, left.
    private Vector2[] Diamond(int x, int y)
    {
        _diamond[0] = Point(x, y);
        _diamond[1] = Point(x + 1, y);
        _diamond[2] = Point(x + 1, y + 1);
        _diamond[3] = Point(x, y + 1);
        return _diamond;
    }

    // A point of the map in fractional tiles, projected: every shape here is drawn in the sim's space first.
    private Vector2 Point(double x, double y) => _projection!.TilesToScreen(x, y).ToVector2(); // !: drawn once ready

    /// <summary>How many blocked sub-tiles it hatched when last drawn: what the smoke run counts.</summary>
    public int Masks { get; private set; }

    // The sub-tiles of tile (x, y), `n` a side (decision 445), its mask blocks: each darker, with a stroke across it,
    // level on screen.
    private void Masked(int x, int y, int n, ulong mask)
    {
        var sub = 1.0 / n;
        for (var sy = 0; sy < n; sy++)
        {
            for (var sx = 0; sx < n; sx++)
            {
                if ((mask & TileMasks.Bit(n, sx, sy)) == 0)
                    continue;
                double left = x + (sx * sub),
                    top = y + (sy * sub);
                DrawColoredPolygon(
                    [Point(left, top), Point(left + sub, top), Point(left + sub, top + sub), Point(left, top + sub)],
                    new Color(Hatch, 0.8f)
                );
                DrawLine(Point(left, top + sub), Point(left + sub, top), Text, -1);
                Masks++;
            }
        }
    }

    // A tile no walker crosses: dark, with three strokes across it, level on screen (each of one x + y).
    private void Hatched(int x, int y)
    {
        DrawColoredPolygon(Diamond(x, y), new Color(Hatch, 0.45f));
        DrawLine(Point(x, y + 0.5), Point(x + 0.5, y), Hatch, -1);
        DrawLine(Point(x, y + 1), Point(x + 1, y), Hatch, -1);
        DrawLine(Point(x + 0.5, y + 1), Point(x + 1, y + 0.5), Hatch, -1);
    }
#endif
}
