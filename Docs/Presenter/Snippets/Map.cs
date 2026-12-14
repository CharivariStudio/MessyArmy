using Loum.Presentation;
using Messy.Content;

namespace Messy.Snippets;

/// <summary>The map's fixed facts: a terrain named by the bake's handle, read once.</summary>
internal sealed class MapSnippets(SimSession session)
{
    #region Terrain
    // A terrain named by the bake's handle, its place among the map's terrains looked up once: -1 if it has none.
    private readonly int _water = session.Map.TerrainOf(Terrains.Water);

    // A tile's terrain, in an answer to TilesOf: its place among the map's terrains, row by row.
    public bool IsWater(QueryAnswer<byte> tiles, int x, int y) => tiles[(y * session.Map.Width) + x] == _water;
    #endregion
}
