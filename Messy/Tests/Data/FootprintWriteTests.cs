using System.Globalization;
using Loum.Presentation;
using Loum.Values;
using Messy.Content;
using Messy.Game;

namespace Messy.Tests.Data;

/// <summary>
/// Messy's footprints written by Loum's <c>footprints</c> command (#143, decisions 437 and 441), as the Godot tool runs
/// it: the trunk's and the boulder's shapes, cut and converted as the tool cuts and converts them, are the committed
/// generated file; a trunk moved by one sub-tile is written over it, the same bytes each run; and a footprint the map
/// needs and the file lacks is written in one run, the data's checks failing until it is.
/// </summary>
public sealed class FootprintWriteTests : IDisposable
{
    // The tile size of Terrain.tres, which the tool reads.
    private static readonly Isometric Projection = new(256);

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("messy-footprints-");

    public FootprintWriteTests()
    {
        File.Copy(Path.Combine(GameDataFileTests.Folder, "GD.yaml"), Path.Combine(_folder.FullName, "GD.yaml"));
        _ = Directory.CreateDirectory(Path.Combine(_folder.FullName, "Generated"));
        File.Copy(Path.Combine(GameDataFileTests.Folder, FootprintCommand.GeneratedFile), Generated);
    }

    public void Dispose() => _folder.Delete(recursive: true);

    private string Generated => Path.Combine(_folder.FullName, FootprintCommand.GeneratedFile);

    private string Text => File.ReadAllText(Generated);

    // Tree.tscn's trunk, a circle of 24 pixels at (x, y) from its tile's centre, and Boulder.tscn's stone, a capsule of
    // 20 by 80 turned a quarter, as the tool's JSON: each a list of shapes, each of rings, each of [x, y].
    private static string Shapes(double trunkX, double trunkY)
    {
        static string Json(ScreenPoint[] ring) =>
            "[[["
            + ShapeOutlines
                .Vertices(Projection, ring)
                .AsValueEnumerable()
                .Select(static v => string.Create(CultureInfo.InvariantCulture, $"[{v.X}, {v.Y}]"))
                .JoinToString(", ")
            + "]]]";
        var trunk = Json(ShapeOutlines.Circle(24, Affine.Of(trunkX, trunkY, 0, 1, 1)));
        var stone = Json(ShapeOutlines.Capsule(20, 80, Affine.Of(0, 0, 1.5707964f, 1, 1)));
        return $$"""
            { "elements": [
              { "name": "{{MessyObjects.Element(MapObjects.Tree)}}", "shapes": {{trunk}} },
              { "name": "{{MessyObjects.Element(MapObjects.Boulder)}}", "shapes": {{stone}} } ] }
            """;
    }

    private (int Exit, string Output) Run(string shapes)
    {
        using var output = new StringWriter();
        var exit = FootprintCommand.Run(
            [_folder.FullName, "-"],
            LoumGame.Definition,
            "map_objects",
            "footprints",
            new StringReader(shapes),
            output
        );
        return (exit, output.ToString());
    }

    [Fact]
    public void The_trunks_and_boulders_shapes_are_the_committed_generated_file()
    {
        var before = Text;

        var (exit, output) = Run(Shapes(0, -16));

        Assert.Equal(0, exit);
        Assert.Contains(
            "2 element(s): 0 written, 2 unchanged; `Generated/footprints.yaml` already so.",
            output,
            StringComparison.Ordinal
        );
        Assert.Equal(before, Text);
    }

    [Fact]
    public void A_trunk_moved_by_one_sub_tile_is_written_the_same_bytes_each_run()
    {
        var before = Text;

        Assert.Equal(0, Run(Shapes(32, 0)).Exit); // one sub-tile along the sim's x
        var written = Text;
        var (exit, output) = Run(Shapes(32, 0));

        Assert.Equal(0, exit);
        Assert.Contains(
            "2 element(s): 0 written, 2 unchanged; `Generated/footprints.yaml` already so.",
            output,
            StringComparison.Ordinal
        );
        Assert.Equal(written, Text);
        Assert.Equal(
            before.Replace(
                """      rows: [ "....", ".x..", "....", "...." ]""",
                """      rows: [ "....", "..x.", "....", "...." ]""",
                StringComparison.Ordinal
            ),
            written
        );
        var load = Loum.Authoring.GameData.LoadFolder(
            _folder.FullName,
            LoumGame.Definition,
            Path.Combine(GameDataFileTests.Root, "Messy", "Art")
        );
        var objects = MessyObjects.Of(load.Data!); // !: it loads, or the command would have written nothing
        Assert.Equal(
            new Footprint(new TileOffset(0, 0), TileMasks.Of("....", "..x.", "....", "....")),
            objects.Footprint(objects.Place(MapObjects.Tree))
        );
    }

    [Fact]
    public void A_footprint_the_map_needs_and_the_file_lacks_is_written_in_one_run()
    {
        var whole = Text;
        var tree = """
                tree:
                  rows: [ "....", ".x..", "....", "...." ]

            """;
        Assert.Contains(tree, whole, StringComparison.Ordinal);
        File.WriteAllText(Generated, whole.Replace(tree, "", StringComparison.Ordinal));
        var art = Path.Combine(GameDataFileTests.Root, "Messy", "Art");
        Assert.Contains(
            Loum.Authoring.GameData.LoadFolder(_folder.FullName, LoumGame.Definition, art).Diagnostics,
            static d =>
                d.Message.Contains("`tree`", StringComparison.Ordinal)
                && d.Message.Contains("no entry in `footprints:`", StringComparison.Ordinal)
        );

        var (exit, output) = Run(Shapes(0, -16));

        Assert.Equal(0, exit);
        Assert.Contains("map_objects.tree: 1×1 tile(s) from [0, 0], written", output, StringComparison.Ordinal);
        Assert.Equal(whole, Text);
    }
}
