using Godot;
using Messy.Content;

namespace Messy.Presenter;

/// <summary>
/// Messy's map (#104): each tile a square of its terrain's color, drawn once, as the sim made the map. Tile
/// <c>(x, y)</c> covers pixels <c>(x, y) × TileSize</c>, the units view's convention.
/// </summary>
public sealed partial class MapView : Node2D
{
    private MessySimHost? _host;

    /// <summary>The host whose map it draws.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    /// <summary>A tile's side, in pixels.</summary>
    [Export]
    public float TileSize { get; set; } = 16;

    /// <inheritdoc/>
    public override void _Ready()
    {
        _host = GetNode<MessySimHost>(Host);
        QueueRedraw();
    }

    /// <inheritdoc/>
    public override void _Draw()
    {
        if (_host is not { Running: true })
            return;
        var map = _host.Map;
        var tiles = map.Tiles;
        var colors = TerrainColors(map.Terrains);
        for (var y = 0; y < map.Size; y++)
        {
            for (var x = 0; x < map.Size; x++)
            {
                var tile = new Rect2(x * TileSize, y * TileSize, TileSize, TileSize);
                DrawRect(tile, colors[tiles[(y * map.Size) + x]]);
            }
        }
    }

    // A stand-in (#104, decision 425): each terrain's flat color, by its place on the map, a tile holding its
    // terrain's place. Grass green, dirt brown, water blue, rock grey, each named by its handle, so a terrain
    // renamed in the data stops this build; magenta for a terrain the table doesn't know yet, so it shows. The map
    // as a `TileMapLayer` drawn from a `TileSet`, keyed the same way, replaces this table and the squares: terrain
    // visuals belong to that Godot resource, never to `GD.yaml`, the sim knowing a terrain's key and its costs
    // only, and "visuals come from data" holds through the TileSet.
    private static Color[] TerrainColors(Messy.Game.MessyTerrains terrains)
    {
        var colors = new Color[terrains.Count];
        Array.Fill(colors, Colors.Magenta);
        void Paint(int place, string color)
        {
            if (place >= 0)
                colors[place] = new Color(color);
        }
        Paint(terrains.Place(Terrains.Grass), "#5E8C3A");
        Paint(terrains.Place(Terrains.Dirt), "#8A6A45");
        Paint(terrains.Place(Terrains.Water), "#3A6EA5");
        Paint(terrains.Place(Terrains.Rock), "#6E6E6E");
        return colors;
    }
}
