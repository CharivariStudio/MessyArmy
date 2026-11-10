using Godot;
using Messy.Game;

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
        for (var y = 0; y < map.Size; y++)
        {
            for (var x = 0; x < map.Size; x++)
            {
                var tile = new Rect2(x * TileSize, y * TileSize, TileSize, TileSize);
                DrawRect(tile, TerrainColors.Of(tiles[(y * map.Size) + x]));
            }
        }
    }
}

/// <summary>
/// A stand-in (#104): each terrain's flat color, until the map is a <c>TileMapLayer</c> drawn from a <c>TileSet</c>,
/// keyed by terrain type, which replaces this table and <see cref="MapView"/>'s squares. Terrain visuals belong to
/// that Godot resource, never to <c>GD.yaml</c>: the sim knows a terrain's type only (its weights later), and
/// "visuals come from data" holds through the TileSet.
/// </summary>
internal static class TerrainColors
{
    /// <summary>The stand-in color of <paramref name="terrain"/>: grass green, dirt brown, water blue, rock grey.</summary>
    public static Color Of(Terrain terrain) =>
        terrain switch
        {
            Terrain.Grass => new Color("#5E8C3A"),
            Terrain.Dirt => new Color("#8A6A45"),
            Terrain.Water => new Color("#3A6EA5"),
            Terrain.Rock => new Color("#6E6E6E"),
            _ => Colors.Magenta,
        };
}
