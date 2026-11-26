using Loum.Values;

namespace Loum.Core;

/// <summary>
/// A map as a file in the Mosaic library's test format holds it (<see cref="MosaicMapFile.Read"/>, decisions 478 and
/// 487 to 490): its size, the sub-tiles a cut tile has a side, each movement's costs, the bodies, each object kind's
/// shapes, the masks, the placed objects and the tables hashes, each checked as the file alone bounds it; and the line
/// each part was read at, so a game that refuses what it can't play says where. Read-only once read.
/// </summary>
public sealed class MosaicMapText
{
    /// <summary>A map as <see cref="MosaicMapFile.Read"/> read it, each part checked there.</summary>
    internal MosaicMapText(
        int width,
        int height,
        int subTiles,
        int movements,
        byte[] costs,
        (int Movement, int Radius)[] bodies,
        Shapes[] kinds,
        ulong[] masks,
        MapObject[] objects,
        ulong[] tablesHashes,
        MosaicMapLines lines
    )
    {
        Width = width;
        Height = height;
        SubTiles = subTiles;
        Movements = movements;
        _costs = costs;
        _bodies = bodies;
        _kinds = kinds;
        _masks = masks;
        _objects = objects;
        _hashes = tablesHashes;
        Lines = lines;
    }

    private readonly byte[] _costs;
    private readonly (int Movement, int Radius)[] _bodies;
    private readonly Shapes[] _kinds;
    private readonly ulong[] _masks;
    private readonly MapObject[] _objects;
    private readonly ulong[] _hashes;

    /// <summary>Tiles a row.</summary>
    public int Width { get; }

    /// <summary>Rows.</summary>
    public int Height { get; }

    /// <summary>A cut tile's sub-tiles a side: 2, 4, 5 or 8 (decision 445).</summary>
    public int SubTiles { get; }

    /// <summary>How many movements the file gives costs for, 1 to 16.</summary>
    public int Movements { get; }

    /// <summary>
    /// What crossing each tile costs each movement, 1 to 255, 0 for a tile it doesn't cross: a movement's tiles after
    /// another's, each row by row, so movement <c>m</c>'s tile <c>(x, y)</c> is at <c>m × Width × Height + y × Width + x</c>.
    /// </summary>
    public ReadOnlySpan<byte> Costs => _costs;

    /// <summary>The bodies, each a movement's place and a radius in milli-tiles: read, as the library's tests take them.</summary>
    public IReadOnlyList<(int Movement, int Radius)> Bodies => _bodies;

    /// <summary>Each object kind's shapes, by its place, in milli-tiles from its point: the file's half milli-tiles halved.</summary>
    public IReadOnlyList<Shapes> Kinds => _kinds;

    /// <summary>Each tile's mask, row by row, 0 where the file lists none; empty when it lists none at all.</summary>
    public ReadOnlySpan<ulong> Masks => _masks;

    /// <summary>The placed objects, in the file's order, each on the map and of one of <see cref="Kinds"/>.</summary>
    public ReadOnlySpan<MapObject> Objects => _objects;

    /// <summary>Each body's tables hash, as the kernel that wrote the file gave it; empty when the file holds none.</summary>
    public ReadOnlySpan<ulong> TablesHashes => _hashes;

    /// <summary>The lines each part was read at, from 1.</summary>
    public MosaicMapLines Lines { get; }
}

/// <summary>
/// Where a map file's parts are (<see cref="MosaicMapText.Lines"/>), each a line from 1: what a game that refuses a part
/// names.
/// </summary>
public sealed class MosaicMapLines
{
    /// <summary>The lines <see cref="MosaicMapFile.Read"/> read each part at.</summary>
    internal MosaicMapLines(
        int size,
        int movements,
        int objectKinds,
        int[] kinds,
        int masksHead,
        (int Tile, int Line)[] masks,
        int objectsHead,
        int[] objects
    )
    {
        Size = size;
        Movements = movements;
        ObjectKinds = objectKinds;
        Kinds = kinds;
        MasksHead = masksHead;
        Masks = masks;
        ObjectsHead = objectsHead;
        Objects = objects;
    }

    /// <summary>The <c>size</c> line.</summary>
    public int Size { get; }

    /// <summary>The <c>movements</c> line.</summary>
    public int Movements { get; }

    /// <summary>The <c>object_kinds</c> line.</summary>
    public int ObjectKinds { get; }

    /// <summary>Each object kind's first line, by its place.</summary>
    public IReadOnlyList<int> Kinds { get; }

    /// <summary>The <c>masks</c> line.</summary>
    public int MasksHead { get; }

    /// <summary>Each listed mask's tile, row by row from 0, and its line, in tile order.</summary>
    public IReadOnlyList<(int Tile, int Line)> Masks { get; }

    /// <summary>The <c>objects</c> line.</summary>
    public int ObjectsHead { get; }

    /// <summary>Each placed object's line, by its place in <see cref="MosaicMapText.Objects"/>.</summary>
    public IReadOnlyList<int> Objects { get; }
}

/// <summary>
/// A map file refused (decisions 478 and 489): the line it's refused at, from 1, and why, as
/// <c>line 12: a mask of 0</c>. Thrown by <see cref="MosaicMapFile.Read"/> for what the file alone says is wrong, and by
/// a game for what it can't play.
/// </summary>
public sealed class MapFileException : FormatException
{
    /// <summary>Refused for no reason said, at no line.</summary>
    public MapFileException()
        : base(NoReason) => Reason = NoReason;

    /// <summary>Refused as <paramref name="message"/> says, at no line.</summary>
    public MapFileException(string message)
        : base(message) => Reason = message;

    /// <summary>Refused as <paramref name="message"/> says, at no line, <paramref name="inner"/> what found it.</summary>
    public MapFileException(string message, Exception inner)
        : base(message, inner) => Reason = message;

    private const string NoReason = "A map file refused.";

    /// <summary>Refused at line <paramref name="line"/>, from 1, for <paramref name="reason"/>.</summary>
    public MapFileException(int line, string reason)
        : base($"line {line}: {reason}")
    {
        Line = line;
        Reason = reason;
    }

    /// <summary>The line it's refused at, from 1; 0 for none.</summary>
    public int Line { get; }

    /// <summary>Why, without the line.</summary>
    public string Reason { get; }
}
