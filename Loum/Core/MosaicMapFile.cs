using System.Globalization;
using System.Text;
using Loum.Values;

namespace Loum.Core;

/// <summary>
/// A map's routes written as the Mosaic library's tests read a map (decision 478, mosaic#3's step 1): what
/// <c>loum_mosaic_new</c> is made from, read back from a mosaic made of it as decision 430's check reads what it makes
/// one anew from, and each route kind's tables hash the Mosaic gives it (decision 428). The library's frozen copy of
/// the kernel it was ported from, built from the file, must give the same hashes: the first check of the kernel's move.
/// The format is the library's, set out in its <c>tests/maps/SOURCE.md</c>: lines of words and whole numbers, versioned
/// by <see cref="Format"/>. Read back by <see cref="Read"/>, which a game plays a map from (decisions 487 to 490). A
/// tool's door, outside any sim.
/// </summary>
// D7: a tool's file, written and read outside the sim: every number in the invariant culture.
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

    /// <summary>
    /// Reads a map file from <paramref name="input"/> as the library's tests read one (its <c>tests/map_file.cpp</c>):
    /// words and whole numbers past <c>#</c> comments, each section in turn and each count and range the file alone
    /// bounds checked as it's read, so a file cut short or written otherwise is refused at its line. Beyond the
    /// library's checks, as a game plays it (decisions 487 to 490): each placed object stands on the map, and each
    /// object kind's vertices, in half milli-tiles, are whole milli-tiles within a footprint's reach and span, since a
    /// game's shapes are (decisions 437 and 446).
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is null.</exception>
    /// <exception cref="MapFileException">The file isn't a map of the format, or breaks one of those bounds: its line and why.</exception>
    public static MosaicMapText Read(TextReader input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var reader = new Reader(input.ReadToEnd());
        reader.Word("mosaic-map");
        _ = reader.Number(1, 1);
        reader.Word("size");
        var sizeLine = reader.Line;
        var width = (int)reader.Number(1, MostSide);
        var height = (int)reader.Number(1, MostSide);
        reader.Word("sub_tiles");
        var subTiles = (int)reader.Number(2, 8);
        if (!TileMasks.IsSide(subTiles))
            throw reader.Refused("sub_tiles is 2, 4, 5 or 8");

        reader.Word("movements");
        var movementsLine = reader.Line;
        var movements = (int)reader.Number(1, MostKinds);
        var tiles = (long)width * height;
        if (tiles * movements > reader.Most)
            throw reader.Refused("more costs than the file holds");
        var costs = new byte[tiles * movements];
        for (var i = 0; i < costs.Length; i++)
            costs[i] = (byte)reader.Number(0, Map.MaxCost);

        reader.Word("bodies");
        var bodies = new (int Movement, int Radius)[reader.Number(1, MostKinds)];
        for (var i = 0; i < bodies.Length; i++)
            bodies[i] = ((int)reader.Number(0, movements - 1), (int)reader.Number(0, MapGround.MaxRadius));

        reader.Word("object_kinds");
        var kindsLine = reader.Line;
        var kinds = new Shapes[reader.Number(0, reader.Most)];
        var kindLines = new int[kinds.Length];
        for (var kind = 0; kind < kinds.Length; kind++)
            kinds[kind] = Kind(reader, out kindLines[kind]);

        reader.Word("masks");
        var masksHead = reader.Line;
        var listed = reader.Number(0, Math.Min(tiles, reader.Most));
        var masks = listed > 0 ? new ulong[tiles] : [];
        var maskLines = new (int Tile, int Line)[listed];
        var bits = subTiles * subTiles;
        var last = -1L;
        for (var i = 0; i < listed; i++)
        {
            var x = reader.Number(0, width - 1);
            var y = reader.Number(0, height - 1);
            var mask = reader.Mask();
            if (bits < 64 && mask >> bits != 0)
                throw reader.Refused("a mask with a bit past sub_tiles squared");
            var tile = (y * width) + x;
            if (tile <= last)
                throw reader.Refused("the masks aren't in tile order, each tile once");
            last = tile;
            masks[tile] = mask;
            maskLines[i] = ((int)tile, reader.Line);
        }

        reader.Word("objects");
        var objectsHead = reader.Line;
        var objects = new MapObject[reader.Number(0, reader.Most)];
        var objectLines = new int[objects.Length];
        for (var i = 0; i < objects.Length; i++)
        {
            var x = (int)reader.Number(0, int.MaxValue);
            objectLines[i] = reader.Line;
            var y = (int)reader.Number(0, int.MaxValue);
            var kind = (int)reader.Number(0, kinds.Length - 1L);
            if ((long)x >= (long)width * PerTile || (long)y >= (long)height * PerTile)
                throw reader.Refused($"an object at ({x}, {y}) mt, off the map's {width} by {height} tiles");
            objects[i] = new MapObject(new MapPoint(x, y), kind);
        }

        var hashes = Array.Empty<ulong>();
        if (!reader.AtEnd())
        {
            reader.Word("tables_hash");
            hashes = new ulong[reader.Number(bodies.Length, bodies.Length)];
            for (var i = 0; i < hashes.Length; i++)
                hashes[i] = reader.Hash();
            if (!reader.AtEnd())
                throw reader.Refused("more after the map's last section");
        }
        var lines = new MosaicMapLines(
            sizeLine,
            movementsLine,
            kindsLine,
            kindLines,
            masksHead,
            maskLines,
            objectsHead,
            objectLines
        );
        return new MosaicMapText(
            width,
            height,
            subTiles,
            movements,
            costs,
            bodies,
            kinds,
            masks,
            objects,
            hashes,
            lines
        );
    }

    // The format's bounds, the library's reader's: a side's tiles, the movements and the bodies, a ring's vertices.
    private const int MostSide = 32_768,
        MostKinds = 16,
        LeastVertices = 3,
        PerTile = 1000;

    // One object kind, its first line said: its count of shapes, each shape's of rings, each ring's of vertices and its
    // vertices, x then y, in half milli-tiles; each one whole milli-tiles, as a game's shapes are.
    private static Shapes Kind(Reader reader, out int line)
    {
        var shapes = new (int X, int Y)[reader.Number(0, reader.Most)][][];
        line = reader.Line;
        for (var shape = 0; shape < shapes.Length; shape++)
        {
            var rings = shapes[shape] = new (int X, int Y)[reader.Number(0, reader.Most)][];
            for (var ring = 0; ring < rings.Length; ring++)
            {
                var vertices = rings[ring] = new (int X, int Y)[reader.Number(LeastVertices, reader.Most)];
                for (var vertex = 0; vertex < vertices.Length; vertex++)
                {
                    long x = reader.Number(int.MinValue, int.MaxValue),
                        y = reader.Number(int.MinValue, int.MaxValue);
                    if (x % 2 != 0 || y % 2 != 0)
                        throw reader.Refused($"a vertex ({x}, {y}) of half milli-tiles that aren't whole milli-tiles");
                    if (Math.Abs(x / 2) > Footprints.MaxReach || Math.Abs(y / 2) > Footprints.MaxReach)
                    {
                        throw reader.Refused(
                            $"a vertex ({x}, {y}) more than {Footprints.MaxReach} milli-tiles from its object's point"
                        );
                    }
                    vertices[vertex] = ((int)(x / 2), (int)(y / 2));
                }
            }
        }
        var made = new Shapes(shapes);
        var (low, top, high, bottom) = made.Box; // empty, low past high, for none that covers
        if ((long)high - low >= Footprints.MaxSpan || (long)bottom - top >= Footprints.MaxSpan)
        {
            throw new MapFileException(
                line,
                $"an object kind whose shapes span {Footprints.MaxSpan} milli-tiles or more (decision 446)"
            );
        }
        return made;
    }

    // The file's words in turn, past `#` comments, each number checked as it's read; the first that fails is refused
    // with its line.
    private sealed class Reader(string text)
    {
        private int _at; // the next character to look at
        private int _line = 1; // the line `_at` is on
        private int _wordLine = 1; // the line of the last word read

        // The line of the last word read, from 1.
        public int Line => _wordLine;

        // How many of anything the file can list at most: each takes a character at the least, so a count past it is
        // refused before anything is made for it.
        public long Most => text.Length;

        public void Word(string expected)
        {
            if (!Next(out var word))
                throw Refused($"`{expected}` expected, the file ends");
            if (!word.SequenceEqual(expected))
                throw Refused($"`{expected}` expected, `{word}` found");
        }

        public long Number(long low, long high)
        {
            if (!Next(out var word))
                throw Refused("a number expected, the file ends");
            // As the library's std::from_chars: a minus sign, never a plus.
            if (
                word.StartsWith('+')
                || !long.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
            )
            {
                throw Refused($"a whole number expected, `{word}` found");
            }
            if (value < low || value > high)
                throw Refused($"{value} isn't within {low} to {high}");
            return value;
        }

        // A tile's mask: 64 bits, written in decimal, 1 or more (a tile with none isn't listed).
        public ulong Mask()
        {
            if (!Next(out var word))
                throw Refused("a number expected, the file ends");
            if (!ulong.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var mask))
                throw Refused($"a whole number of 64 bits expected, `{word}` found");
            return mask != 0 ? mask : throw Refused("a mask of 0");
        }

        // A tables hash: 16 hexadecimal digits.
        public ulong Hash()
        {
            if (!Next(out var word))
                throw Refused("a hash expected, the file ends");
            if (
                word.Length != 16
                || !ulong.TryParse(word, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hash)
            )
            {
                throw Refused($"a hash of 16 hexadecimal digits expected, `{word}` found");
            }
            return hash;
        }

        // True when nothing but spaces and comments is left; the line is then the next word's.
        public bool AtEnd()
        {
            Skip();
            _wordLine = _line;
            return _at >= text.Length;
        }

        public MapFileException Refused(string why) => new(_wordLine, why);

        // The next word, past spaces and comments: false at the file's end.
        private bool Next(out ReadOnlySpan<char> word)
        {
            Skip();
            _wordLine = _line;
            var start = _at;
            while (_at < text.Length && !IsSpace(text[_at]))
                _at++;
            word = text.AsSpan(start, _at - start);
            return word.Length > 0;
        }

        // What separates words: C++'s isspace in the C locale, as the library's reader has it, no other.
        private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\v' or '\f' or '\r';

        // Spaces, and comments: a word that starts with `#` starts one, to the line's end.
        private void Skip()
        {
            while (_at < text.Length)
            {
                var c = text[_at];
                if (c == '#')
                {
                    while (_at < text.Length && text[_at] != '\n')
                        _at++;
                    continue;
                }
                if (!IsSpace(c))
                    return;
                if (c == '\n')
                    _line++;
                _at++;
            }
        }
    }
}
