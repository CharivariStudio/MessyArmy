using System.Globalization;
using System.Text;

namespace Loum.Core;

/// <summary>
/// A map's routes written as the Mosaic library's tests read a map (decision 478, mosaic#3's step 1): what
/// <c>loum_mosaic_new</c> is made from, read back from a mosaic made of it as decision 430's check reads what it makes
/// one anew from, and each route kind's tables hash the Mosaic gives it (decision 428). The library's frozen copy of
/// the kernel it was ported from, built from the file, must give the same hashes: the first check of the kernel's move.
/// The format is the library's, set out in its <c>tests/maps/SOURCE.md</c>: lines of words and whole numbers, versioned
/// by <see cref="Format"/>. A tool's door, outside any sim.
/// </summary>
// D7: a tool's file, written outside the sim: every number in the invariant culture.
public static class MosaicMapFile
{
    /// <summary>The format's name and version: the file's first line after its title.</summary>
    public const string Format = "mosaic-map 1";

    /// <summary>
    /// Writes the map <paramref name="width"/> by <paramref name="height"/> tiles that a <see cref="Map"/> under the
    /// Mosaic is made of from the same arguments (<see cref="SystemSetup.Map(int, int, int, ReadOnlySpan{byte}, MapGround, ReadOnlySpan{ulong}, ReadOnlySpan{MapObject}, Search)"/>)
    /// to <paramref name="output"/>, a line a section's head and a line an item, each line ended by the writer's
    /// <see cref="TextWriter.NewLine"/>: <paramref name="title"/> first, a comment; then the costs of each movement, the
    /// route kinds whose costs are the same sharing one; then the bodies, a route kind each by its place, its movement
    /// and its radius; then the sub-tiles, the object kinds' shapes, each tile's mask but 0 and the placed objects, as
    /// the mosaic holds them; and last each kind's tables hash.
    /// </summary>
    /// <returns>Each route kind's tables hash, by its place: what the file's last section holds.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="output"/>, <paramref name="title"/> or <paramref name="ground"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="title"/> holds a line's end.</exception>
    /// <exception cref="ArgumentOutOfRangeException">As <see cref="SystemSetup.Map(int, int, int, ReadOnlySpan{byte}, MapGround, ReadOnlySpan{ulong}, ReadOnlySpan{MapObject}, Search)"/>'s.</exception>
    /// <exception cref="InsufficientMemoryException">The mosaic's memory can't be had.</exception>
    /// <exception cref="Interop.LoumNativeException">The kernel refused the map.</exception>
    public static ulong[] Write(
        TextWriter output,
        string title,
        int width,
        int height,
        int kinds,
        ReadOnlySpan<byte> costs,
        MapGround ground,
        ReadOnlySpan<ulong> masks,
        ReadOnlySpan<MapObject> objects
    )
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(ground);
        if (title.AsSpan().ContainsAny('\r', '\n'))
            throw new ArgumentException("A map file's title is one line.", nameof(title));
        using var mosaic = new Mosaic(width, height, kinds, costs, 1, ground, masks, objects);
        var held = mosaic.Costs();
        var (standing, placed) = mosaic.Standing();
        var tiles = width * height; // at most 32,768 squared: an int
        var (firsts, movements) = Movements(held, kinds, tiles);
        var radii = ground.RadiiOf(kinds);
        var hashes = new ulong[kinds];
        for (var kind = 0; kind < kinds; kind++)
            hashes[kind] = mosaic.TablesHash(kind);

        Line(output, $"# {title}");
        output.WriteLine(Format);
        Line(output, $"size {width} {height}");
        Line(output, $"sub_tiles {ground.SubTiles}");
        Line(output, $"movements {firsts.Length}");
        var row = new StringBuilder();
        foreach (var first in firsts)
        {
            for (var y = 0; y < height; y++)
            {
                row.Clear();
                var start = (first * tiles) + (y * width);
                for (var x = 0; x < width; x++)
                    row.Append(CultureInfo.InvariantCulture, $"{(x == 0 ? "" : " ")}{held[start + x]}");
                output.WriteLine(row);
            }
        }
        Line(output, $"bodies {kinds}");
        for (var kind = 0; kind < kinds; kind++)
            Line(output, $"{movements[kind]} {radii[kind]}");
        WriteShapes(output, ground, row);
        Line(output, $"masks {standing.AsValueEnumerable().Count(static mask => mask != 0)}");
        for (var tile = 0; tile < standing.Length; tile++)
        {
            if (standing[tile] != 0)
                Line(output, $"{tile % width} {tile / width} {standing[tile]}");
        }
        Line(output, $"objects {placed.Length}");
        foreach (var (at, kind) in placed)
            Line(output, $"{at.X} {at.Y} {kind}");
        Line(output, $"tables_hash {kinds}");
        foreach (var hash in hashes)
            Line(output, $"{hash:x16}");
        return hashes;
    }

    // The movements of `kinds` route kinds whose costs, `tiles` each, are `held`, a kind's after another's: each
    // movement by its first kind, the kinds whose costs are the same sharing one, and each kind's movement by its place.
    private static (int[] Firsts, int[] Movements) Movements(byte[] held, int kinds, int tiles)
    {
        var firsts = new List<int>();
        var movements = new int[kinds];
        for (var kind = 0; kind < kinds; kind++)
        {
            var own = held.AsSpan(kind * tiles, tiles);
            var movement = 0;
            while (movement < firsts.Count && !held.AsSpan(firsts[movement] * tiles, tiles).SequenceEqual(own))
                movement++;
            if (movement == firsts.Count)
                firsts.Add(kind);
            movements[kind] = movement;
        }
        return ([.. firsts], movements);
    }

    // The object kinds' shapes, a line a kind, as loum_mosaic_new takes them (MapGround.Stream): its count of shapes,
    // each shape's of rings, each ring's of vertices and then its vertices, x then y in half milli-tiles.
    private static void WriteShapes(TextWriter output, MapGround ground, StringBuilder line)
    {
        var stream = ground.Stream;
        Line(output, $"object_kinds {ground.Kinds.Count}");
        var at = 0;
        for (var kind = 0; kind < ground.Kinds.Count; kind++)
        {
            var start = at;
            var shapes = stream[at++];
            for (var shape = 0; shape < shapes; shape++)
            {
                var rings = stream[at++];
                for (var ring = 0; ring < rings; ring++)
                    at += 1 + (2 * stream[at]); // its count of vertices, then two numbers each
            }
            line.Clear();
            for (var i = start; i < at; i++)
                line.Append(CultureInfo.InvariantCulture, $"{(i == start ? "" : " ")}{stream[i]}");
            output.WriteLine(line);
        }
    }

    // A line, its numbers written as the format has them whatever the culture: a minus sign, no group separator.
    private static void Line(TextWriter output, FormattableString line) =>
        output.WriteLine(line.ToString(CultureInfo.InvariantCulture));
}
