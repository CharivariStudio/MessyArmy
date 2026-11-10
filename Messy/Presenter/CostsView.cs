using Godot;
#if LOUM_NAMES
using System.Globalization;
using Messy.Game;
#endif

namespace Messy.Presenter;

/// <summary>
/// The terrain costs' debug overlay (#111), dev builds only: F2 shows over the map what crossing each tile costs a
/// walker, darker the dearer, its number written on it, and hatches the tiles a walker can't cross; F2 again hides
/// it. The costs are the map's, read once: they never change in play. Nothing here reaches the sim.
/// </summary>
public sealed partial class CostsView : Node2D
{
    /// <summary>The host whose map it shows.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    /// <summary>The map view it lies over, whose tile side it takes.</summary>
    [Export]
    public NodePath Map { get; set; } = new("../Map");

#if LOUM_NAMES
    private static readonly Color Hatch = new(0.1f, 0.05f, 0.05f, 0.85f);
    private static readonly Color Text = new(1, 1, 1, 0.9f);
    private MessySimHost? _host;
    private float _tileSize; // the map view's, read once ready

    /// <inheritdoc/>
    public override void _Ready()
    {
        _host = GetNode<MessySimHost>(Host);
        _tileSize = GetNode<MapView>(Map).TileSize;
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
    public override void _Draw()
    {
        if (_host is not { Running: true })
            return;
        var map = _host.Map;
        var walk = map.Terrains.Kind(MessyTerrains.Walk);
        if (walk < 0)
            return; // no terrain says what walking costs: nothing to show
        var dearest = 1;
        for (var terrain = 0; terrain < map.Terrains.Count; terrain++)
            dearest = Math.Max(dearest, map.Terrains.Cost(walk, terrain));
        var font = ThemeDB.FallbackFont;
        var fontSize = Math.Max(6, (int)(_tileSize * 0.5f));
        for (var y = 0; y < map.Size; y++)
        {
            for (var x = 0; x < map.Size; x++)
            {
                var tile = new Rect2(x * _tileSize, y * _tileSize, _tileSize, _tileSize);
                var cost = map.Cost(walk, x, y);
                if (cost == 0)
                {
                    Hatched(tile);
                    continue;
                }
                // The cheapest a light veil, the dearest nearly black: a shade the costs' range spreads over.
                DrawRect(tile, new Color(0, 0, 0, 0.15f + (0.55f * (cost - 1) / Math.Max(1, dearest - 1))));
                var text = cost.ToString(CultureInfo.InvariantCulture);
                var baseline = tile.Position + new Vector2(0, (_tileSize + (fontSize * 0.7f)) / 2);
                DrawString(font, baseline, text, HorizontalAlignment.Center, _tileSize, fontSize, Text);
            }
        }
    }

    // A tile no walker crosses: dark, with three diagonal strokes.
    private void Hatched(Rect2 tile)
    {
        DrawRect(tile, new Color(Hatch, 0.45f));
        var (left, top, side) = (tile.Position.X, tile.Position.Y, _tileSize);
        DrawLine(new Vector2(left, top + (side / 2)), new Vector2(left + (side / 2), top), Hatch, 1);
        DrawLine(new Vector2(left, top + side), new Vector2(left + side, top), Hatch, 1);
        DrawLine(new Vector2(left + (side / 2), top + side), new Vector2(left + side, top + (side / 2)), Hatch, 1);
    }
#endif
}
