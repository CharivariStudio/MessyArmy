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

    // The first test's map, written: a trunk on tile (1, 1), three route kinds of two movements, and their hashes.
    private static string Written(out ulong[] hashes)
    {
        byte[] costs = [1, 0, 1, 2, 1, 1, 2, 0, 2, 4, 2, 2, 1, 0, 1, 2, 1, 1];
        var ground = new MapGround(5, [Trunk], [0, 0, 200]);
        var masks = new ulong[6];
        var footprint = Footprints.Of(5, Trunk, (1_500, 1_500))!; // !: a trunk covers its own sub-tile
        masks[(footprint.From.Y * 3) + footprint.From.X] = footprint.Masks[0, 0];
        MapObject[] objects = [new(new MapPoint(1_500, 1_500), 0)];
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        hashes = MosaicMapFile.Write(output, "a test's map", 3, 2, 3, costs, ground, masks, objects);
        return output.ToString();
    }

    [Fact]
    public void A_map_read_back_is_the_one_written_each_part_with_its_line()
    {
        var text = Written(out var hashes);

        var read = MosaicMapFile.Read(new StringReader(text));

        Assert.Equal((3, 2, 5, 2), (read.Width, read.Height, read.SubTiles, read.Movements));
        Assert.Equal([1, 0, 1, 2, 1, 1, 2, 0, 2, 4, 2, 2], read.Costs.ToArray()); // a movement's after another's
        Assert.Equal([(0, 0), (1, 0), (0, 200)], read.Bodies);
        Assert.Equal([Trunk], read.Kinds); // its half milli-tiles halved
        var masks = new ulong[6];
        masks[4] = Footprints.Of(5, Trunk, (1_500, 1_500))!.Masks[0, 0]; // !: as written
        Assert.Equal(masks, read.Masks.ToArray());
        Assert.Equal([new MapObject(new MapPoint(1_500, 1_500), 0)], read.Objects.ToArray());
        Assert.Equal(hashes, read.TablesHashes.ToArray());
        var lines = read.Lines;
        Assert.Equal(
            (3, 5, 14, 16, 18),
            (lines.Size, lines.Movements, lines.ObjectKinds, lines.MasksHead, lines.ObjectsHead)
        );
        Assert.Equal([15], lines.Kinds);
        Assert.Equal([(4, 17)], lines.Masks);
        Assert.Equal([19], lines.Objects);
    }

    [Fact]
    public void A_map_without_hashes_masks_or_objects_is_read_its_comments_and_spaces_meaning_nothing()
    {
        const string Text =
            "# a map\nmosaic-map 1 size 2 1\n  sub_tiles 4 # a comment\nmovements 1 3 0 bodies 1 0 0\n"
            + "object_kinds 0 masks 0 objects 0\n# the end\n";

        var read = MosaicMapFile.Read(new StringReader(Text));

        Assert.Equal((2, 1, 4, 1), (read.Width, read.Height, read.SubTiles, read.Movements));
        Assert.Equal([3, 0], read.Costs.ToArray());
        Assert.True(read.Masks.IsEmpty && read.Objects.IsEmpty && read.TablesHashes.IsEmpty);
        Assert.Empty(read.Kinds);
        Assert.Equal((5, 5), (read.Lines.MasksHead, read.Lines.ObjectsHead));
    }

    // A line of the first test's map replaced (its place from 0), and the line and the reason it's refused for.
    public static TheoryData<int, string, int, string> Refusals =>
        new()
        {
            { 1, "mosaic-map 2", 2, "2 isn't within 1 to 1" },
            { 2, "size 3 0", 3, "0 isn't within 1 to 32768" },
            { 2, "size 32768 32768", 5, "more costs than the file holds" },
            { 3, "sub_tiles 3", 4, "sub_tiles is 2, 4, 5 or 8" },
            { 5, "1 0 x", 6, "a whole number expected, `x` found" },
            { 5, "+1 0 1", 6, "a whole number expected, `+1` found" },
            { 6, "2 1 256", 7, "256 isn't within 0 to 255" },
            { 10, "2 0", 11, "2 isn't within 0 to 1" },
            { 14, "1 1 3 1 0 0 2 2 0", 15, "a vertex (1, 0) of half milli-tiles that aren't whole milli-tiles" },
            { 14, "1 1 2 0 0 2 2", 15, "2 isn't within 3 to" },
            {
                14,
                "1 1 3 0 0 2000002 0 0 2",
                15,
                "a vertex (2000002, 0) more than 1000000 milli-tiles from its object's point"
            },
            {
                14,
                "1 1 3 0 0 30000 0 0 2",
                15,
                "an object kind whose shapes span 15000 milli-tiles or more (decision 446)"
            },
            { 16, "1 1 0", 17, "a mask of 0" },
            { 16, "1 1 33554432", 17, "a mask with a bit past sub_tiles squared" },
            { 16, "3 1 1", 17, "3 isn't within 0 to 2" },
            { 18, "3000 1500 0", 19, "an object at (3000, 1500) mt, off the map's 3 by 2 tiles" },
            { 18, "1500 1500 1", 19, "1 isn't within 0 to 0" },
            { 19, "tables_hash 2", 20, "2 isn't within 3 to 3" },
            { 20, "123", 21, "a hash of 16 hexadecimal digits expected, `123` found" },
        };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void A_file_written_otherwise_is_refused_at_its_line_saying_why(int place, string line, int at, string why)
    {
        var lines = Written(out _).Split('\n');
        lines[place] = line;

        var error = Assert.Throws<MapFileException>(() =>
            MosaicMapFile.Read(new StringReader(lines.AsValueEnumerable().JoinToString("\n")))
        );

        Assert.Equal(at, error.Line);
        Assert.StartsWith(why, error.Reason, StringComparison.Ordinal);
        Assert.Equal($"line {at}: {error.Reason}", error.Message);
    }

    [Fact]
    public void A_file_cut_short_is_refused_saying_what_was_expected()
    {
        var text = Written(out _);
        var cut = text[..text.IndexOf("bodies", StringComparison.Ordinal)];

        var error = Assert.Throws<MapFileException>(() => MosaicMapFile.Read(new StringReader(cut)));

        Assert.Equal("`bodies` expected, the file ends", error.Reason);
    }

    [Fact]
    public void A_file_with_more_after_its_last_section_is_refused_at_that_line()
    {
        var error = Assert.Throws<MapFileException>(() =>
            MosaicMapFile.Read(new StringReader(Written(out _) + "more\n"))
        );

        Assert.Equal((24, "more after the map's last section"), (error.Line, error.Reason));
    }

    [Fact]
    public void Masks_out_of_tile_order_are_refused_at_the_first_that_goes_back()
    {
        var lines = Written(out _).Split('\n');
        lines[15] = "masks 2";
        lines[16] = "1 1 1\n0 1 1";

        var error = Assert.Throws<MapFileException>(() =>
            MosaicMapFile.Read(new StringReader(lines.AsValueEnumerable().JoinToString("\n")))
        );

        Assert.Equal((18, "the masks aren't in tile order, each tile once"), (error.Line, error.Reason));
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
