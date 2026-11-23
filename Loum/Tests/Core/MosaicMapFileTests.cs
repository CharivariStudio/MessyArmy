using System.Globalization;
using Loum.Core;
using Loum.Values;

namespace Loum.Tests.Core;

/// <summary>
/// A map written for the Mosaic library's tests (decision 478, mosaic#3's step 1; <see cref="MosaicMapFile"/>): what
/// the Mosaic is made from, line by line as the library reads it, and each route kind's tables hash it gives, which the
/// library's frozen copy of the kernel it was ported from must give too.
/// </summary>
public sealed class MosaicMapFileTests
{
    // A trunk, a diamond 150 milli-tiles each way round its point: the sub-tile its point is on at five a side.
    private static readonly Shapes Trunk = new([
        [
            [(-150, 0), (0, -150), (150, 0), (0, 150)],
        ],
    ]);

    [Fact]
    public void A_map_is_written_line_by_line_its_kinds_of_one_cost_one_movement_and_its_hashes_the_kernels()
    {
        // Three by two tiles, rock in the middle of the first row; kinds 0 and 2 cross them at the same costs, a point
        // and a body of 200, kind 1 at twice them; a trunk at the middle of tile (1, 1).
        byte[] costs = [1, 0, 1, 2, 1, 1, 2, 0, 2, 4, 2, 2, 1, 0, 1, 2, 1, 1];
        var ground = new MapGround(5, [Trunk], [0, 0, 200]);
        var masks = new ulong[6];
        var footprint = Footprints.Of(5, Trunk, (1_500, 1_500))!; // !: a trunk covers its own sub-tile
        masks[(footprint.From.Y * 3) + footprint.From.X] = footprint.Masks[0, 0];
        MapObject[] objects = [new(new MapPoint(1_500, 1_500), 0)];
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };

        var hashes = MosaicMapFile.Write(output, "a test's map", 3, 2, 3, costs, ground, masks, objects);

        using var mosaic = new Mosaic(3, 2, 3, costs, 1, ground, masks, objects);
        Assert.Equal([mosaic.TablesHash(0), mosaic.TablesHash(1), mosaic.TablesHash(2)], hashes);
        Assert.Equal(3, hashes.AsValueEnumerable().Distinct().Count()); // the costs and the radius both in the hash
        var ring = Trunk.Covering[0][0]; // the vertices as the kernel takes them, in half milli-tiles
        string[] expected =
        [
            "# a test's map",
            "mosaic-map 1",
            "size 3 2",
            "sub_tiles 5",
            "movements 2",
            "1 0 1",
            "2 1 1",
            "2 0 2",
            "4 2 2",
            "bodies 3",
            "0 0",
            "1 0",
            "0 200",
            "object_kinds 1",
            $"1 1 {ring.Length} {ring.AsValueEnumerable().Select(static v => string.Create(CultureInfo.InvariantCulture, $"{v.X} {v.Y}")).JoinToString(" ")}",
            "masks 1",
            $"1 1 {footprint.Masks[0, 0]}",
            "objects 1",
            "1500 1500 0",
            "tables_hash 3",
            .. hashes.AsValueEnumerable().Select(static hash => hash.ToString("x16", CultureInfo.InvariantCulture)),
        ];
        Assert.Equal(expected.AsValueEnumerable().JoinToString("\n") + "\n", output.ToString());
    }

    [Fact]
    public void A_bare_map_has_no_mask_no_object_kind_and_no_object()
    {
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };

        var hashes = MosaicMapFile.Write(output, "bare", 2, 1, 1, [1, 1], MapGround.None, [], []);

        var lines = output.ToString().Split('\n');
        Assert.Equal(["object_kinds 0", "masks 0", "objects 0", "tables_hash 1"], lines[8..12]);
        using var mosaic = new Mosaic(2, 1, 1, [1, 1]);
        Assert.Equal(mosaic.TablesHash(0).ToString("x16", CultureInfo.InvariantCulture), lines[12]);
        Assert.Equal([mosaic.TablesHash(0)], hashes);
    }

    [Fact]
    public void A_title_of_more_than_one_line_is_refused()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            MosaicMapFile.Write(TextWriter.Null, "two\nlines", 1, 1, 1, [1], MapGround.None, [], [])
        );
        Assert.Equal("title", error.ParamName);
    }
}
