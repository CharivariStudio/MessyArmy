using Loum.Core;
using Loum.Values;

namespace Loum.Benchmarks;

/// <summary>
/// How the routes benchmark's maps are drawn from a seed (decision 433, <c>RouteMap</c>, which says what they hold): the
/// costs from two fields of value noise, and on a wooded map Messy's trees and boulders (m5b). In a file of its own,
/// on Loum's public types alone, so Messy's <c>mosaic-maps</c> command compiles it too and writes the benchmark's maps
/// for the Mosaic library's tests, the same maps as these (decision 478, mosaic#3's step 1).
/// </summary>
internal static class RouteDraws
{
    /// <summary>The seed the benchmark's reports and Messy's <c>mosaic-maps</c> draw its maps from.</summary>
    public const int Seed = 20261112;

    /// <summary>Tiles a side of the benchmark's maps, but the edits' report's larger one.</summary>
    public const int Side = 512;

    /// <summary>Sub-tiles a side of a tile a footprint stands on, on a wooded map: Messy's (decision 445).</summary>
    public const int SubTiles = 5;

    // Messy's tree and boulder as its editor tool wrote them (Messy/Data/Generated/footprints.yaml, decision 441):
    // copied here so the benchmark runs without Messy's data (decision 452). A trunk 0.42 tiles across, a boulder 0.5.
    private static readonly Shapes Tree = new([
        [
            [
                (112, -75),
                (144, -35),
                (171, 6),
                (191, 46),
                (204, 85),
                (210, 121),
                (207, 152),
                (196, 177),
                (177, 196),
                (152, 207),
                (121, 210),
                (85, 204),
                (46, 191),
                (6, 171),
                (-35, 144),
                (-75, 112),
                (-112, 75),
                (-144, 35),
                (-171, -6),
                (-191, -46),
                (-204, -85),
                (-210, -121),
                (-207, -152),
                (-196, -177),
                (-177, -196),
                (-152, -207),
                (-121, -210),
                (-85, -204),
                (-46, -191),
                (-6, -171),
                (35, -144),
                (75, -112),
            ],
        ],
    ]);

    private static readonly Shapes Boulder = new([
        [
            [
                (70, 241),
                (49, 250),
                (23, 253),
                (-7, 248),
                (-39, 238),
                (-73, 221),
                (-108, 198),
                (-141, 171),
                (-171, 141),
                (-198, 108),
                (-221, 73),
                (-238, 39),
                (-248, 7),
                (-253, -23),
                (-250, -49),
                (-241, -70),
                (-70, -241),
                (-49, -250),
                (-23, -253),
                (7, -248),
                (39, -238),
                (73, -221),
                (108, -198),
                (141, -171),
                (171, -141),
                (198, -108),
                (221, -73),
                (238, -39),
                (248, -7),
                (253, 23),
                (250, 49),
                (241, 70),
            ],
        ],
    ]);

    /// <summary>
    /// What crossing each tile of the map of <paramref name="seed"/>, <paramref name="side"/> tiles a side, costs, row by
    /// row, 0 for none: the two fields of noise, the first's widest 256 tiles a side and the second's 128; water on the
    /// lowest 12 % of the first and rock on its highest 10 %; of the rest, grass, 1, on the lower half of the second, dirt,
    /// 2, on the next 30 %, and mud, 3, above. They are the first draws of the seed's stream, <paramref name="random"/>,
    /// which goes on for what's drawn after them, the map's pairs.
    /// </summary>
    public static byte[] Costs(int seed, int side, out Random random)
    {
        random = new Random(seed); // a tool's draw, outside any sim; seeded, so the same map each run
        var high = Noise(random, 256, side);
        var soil = Noise(random, 128, side);
        long water = Level(high, 120),
            rock = Level(high, 900),
            grass = Level(soil, 500),
            dirt = Level(soil, 800);
        var costs = new byte[side * side];
        for (var tile = 0; tile < costs.Length; tile++)
        {
            if (high[tile] < water || high[tile] >= rock)
                continue;
            costs[tile] = (byte)(
                soil[tile] < grass ? 1
                : soil[tile] < dirt ? 2
                : 3
            );
        }
        return costs;
    }

    /// <summary>
    /// What stands on the map of <paramref name="seed"/>, <paramref name="side"/> tiles a side costing
    /// <paramref name="costs"/>, as Messy's throwaway generator places it (decisions 437 and 444): on each tile something
    /// crosses, a tree on 5 in a hundred and a boulder on 1, each at a point drawn to the milli-tile in its tile, its
    /// mask made from its shape there at <see cref="SubTiles"/> a side. Its ground, each tile's mask, and the objects.
    /// </summary>
    public static (MapGround Ground, ulong[] Masks, MapObject[] Objects) Woods(int seed, byte[] costs, int side)
    {
        var random = new Random(seed + 1); // a tool's draw, outside any sim; seeded, so the same map each run
        var ground = new MapGround(SubTiles, [Tree, Boulder]);
        var masks = new ulong[costs.Length];
        var objects = new List<MapObject>();
        for (var tile = 0; tile < costs.Length; tile++)
        {
            if (costs[tile] == 0)
                continue;
            var roll = random.Next(100);
            if (roll >= 6)
                continue;
            var kind = roll < 5 ? 0 : 1;
            var at = new MapPoint(
                ((tile % side) * Map.PerTile) + random.Next(Map.PerTile),
                ((tile / side) * Map.PerTile) + random.Next(Map.PerTile)
            );
            objects.Add(new MapObject(at, kind));
            var footprint = Footprints.Of(SubTiles, ground.Kinds[kind], (at.X, at.Y));
            if (footprint is null)
                continue;
            for (var y = 0; y < footprint.Masks.Height; y++)
            {
                for (var x = 0; x < footprint.Masks.Width; x++)
                {
                    int tx = footprint.From.X + x,
                        ty = footprint.From.Y + y;
                    if (tx >= 0 && ty >= 0 && tx < side && ty < side)
                        masks[(ty * side) + tx] |= footprint.Masks[x, y];
                }
            }
        }
        return (ground, masks, [.. objects]);
    }

    // Four octaves of value noise over a map `side` tiles a side, the widest `cell` tiles a side: a random height at
    // each corner of a grid, and between them each tile's from its four corners by where it lies among them. Whole
    // numbers only.
    private static long[] Noise(Random random, int cell, int side)
    {
        var field = new long[side * side];
        for (var octave = 1; octave <= 8; octave *= 2)
        {
            var size = cell / octave;
            var across = (side / size) + 2;
            var corners = new long[across * across];
            for (var i = 0; i < corners.Length; i++)
                corners[i] = random.Next(1024);
            for (var tile = 0; tile < field.Length; tile++)
            {
                int left = tile % side / size,
                    above = tile / side / size;
                long along = tile % side % size,
                    below = tile / side % size;
                var upper =
                    (corners[(above * across) + left] * (size - along))
                    + (corners[(above * across) + left + 1] * along);
                var lower =
                    (corners[((above + 1) * across) + left] * (size - along))
                    + (corners[((above + 1) * across) + left + 1] * along);
                field[tile] += ((upper * (size - below)) + (lower * below)) / size; // a wide octave counts for more
            }
        }
        return field;
    }

    // The value below which `share` in a thousand of `values` lie.
    private static long Level(long[] values, int share)
    {
        var sorted = (long[])values.Clone();
        Array.Sort(sorted);
        return sorted[Math.Min(sorted.Length - 1, (int)((long)sorted.Length * share / 1000))];
    }
}
