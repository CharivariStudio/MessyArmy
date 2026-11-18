using Loum.Values;

namespace Loum.Core;

/// <summary>
/// A map object placed on a map, as its routes take it (decision 457): the point it stands on, in milli-tiles, and its
/// kind's place among the map's <see cref="MapGround.Kinds"/>.
/// </summary>
/// <param name="At">Where it stands, a point of the map.</param>
/// <param name="Kind">Its kind's place among <see cref="MapGround.Kinds"/>, from 0.</param>
public readonly record struct MapObject(MapPoint At, int Kind);

/// <summary>
/// What a map's objects are, for its routes (m5b; decisions 445, 454 and 457): how many sub-tiles a side a tile is cut
/// into where a footprint stands, each kind of map object's shapes, and what each kind of movement grows them by. What
/// stands where, each tile's mask and each placed <see cref="MapObject"/>, is given with the map's costs and with each
/// edit (<see cref="SystemSetup.Map(int, int, int, ReadOnlySpan{byte}, MapGround, ReadOnlySpan{ulong}, ReadOnlySpan{MapObject}, Search)"/>,
/// <see cref="MapEditing.Edit(int, int, int, int, ReadOnlySpan{byte}, ReadOnlySpan{ulong}, ReadOnlySpan{MapObject})"/>).
/// Under the Mosaic a tile with a mask is its sub-tiles, the blocked ones holes, and no route's step touches a shape
/// grown by its kind's radius; under JPSW a tile with a mask is crossed by nothing, whole (decision 433). Never changed
/// once made.
/// </summary>
public sealed class MapGround
{
    private readonly Shapes[] _kinds;
    private readonly int[] _radii;

    /// <summary>
    /// <paramref name="subTiles"/> a side, one of <see cref="TileMasks.Sides"/>; <paramref name="kinds"/>, each map
    /// object kind's shapes, by its place; and <paramref name="radii"/>, what each kind of movement grows the shapes by
    /// in milli-tiles, by its place, 0 to <see cref="MaxRadius"/>, or none for every kind 0 (decision 429's hook: units
    /// have none yet).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="subTiles"/> isn't one of <see cref="TileMasks.Sides"/>, or a radius isn't 0 to <see cref="MaxRadius"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="kinds"/> or one of them is null.</exception>
    /// <exception cref="ArgumentException">A kind's shapes span <see cref="Footprints.MaxSpan"/> milli-tiles or more either way (decision 446).</exception>
    public MapGround(int subTiles, IReadOnlyList<Shapes> kinds, IReadOnlyList<int>? radii = null)
    {
        TileMasks.ThrowIfNoSide(subTiles, nameof(subTiles));
        ArgumentNullException.ThrowIfNull(kinds);
        SubTiles = subTiles;
        _kinds = new Shapes[kinds.Count];
        for (var kind = 0; kind < kinds.Count; kind++)
        {
            _kinds[kind] =
                kinds[kind]
                ?? throw new ArgumentNullException(
                    nameof(kinds),
                    "A kind of map object has no shapes: give Shapes.None."
                );
            var (low, top, high, bottom) = _kinds[kind].Box; // empty, low past high, for no shape that covers
            if ((long)high - low >= Footprints.MaxSpan || (long)bottom - top >= Footprints.MaxSpan)
            {
                throw new ArgumentException(
                    $"Kind {kind}'s shapes span {Footprints.MaxSpan} milli-tiles or more: decision 446 holds a footprint under it each way.",
                    nameof(kinds)
                );
            }
        }
        _radii = radii is null ? [] : new int[radii.Count];
        for (var kind = 0; kind < _radii.Length; kind++)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(radii![kind], nameof(radii)); // !: sized from it
            ArgumentOutOfRangeException.ThrowIfGreaterThan(radii[kind], MaxRadius, nameof(radii));
            _radii[kind] = radii[kind];
        }
        Stream = StreamOf(_kinds);
    }

    /// <summary>A map with no object: the Mosaic's leaves its tiles, at five sub-tiles a side should an edit cut one.</summary>
    public static MapGround None { get; } = new(5, []);

    /// <summary>The most a kind of movement grows the shapes by, in milli-tiles.</summary>
    public const int MaxRadius = Interop.Native.MosaicMaxRadius;

    /// <summary>Sub-tiles a side of a tile a footprint stands on (decision 445).</summary>
    public int SubTiles { get; }

    /// <summary>Each map object kind's shapes, by its place: what a <see cref="MapObject"/>'s kind names.</summary>
    public IReadOnlyList<Shapes> Kinds => _kinds;

    /// <summary>What each kind of movement grows the shapes by, in milli-tiles, by its place; empty when every kind's is 0.</summary>
    public IReadOnlyList<int> Radii => _radii;

    /// <summary>The kinds' shapes as <c>loum_mosaic_new</c> takes them: a kind's count of shapes, each shape's of rings, each ring's of vertices, then its vertices in half milli-tiles.</summary>
    internal int[] Stream { get; }

    /// <summary>The radius of each of <paramref name="kinds"/> kinds of movement: those given, 0 past them.</summary>
    internal int[] RadiiOf(int kinds)
    {
        var radii = new int[kinds];
        _radii.AsSpan(0, Math.Min(kinds, _radii.Length)).CopyTo(radii);
        return radii;
    }

    // Each kind's shapes that enclose something, their vertices doubled (Shapes.Covering), as one stream.
    private static int[] StreamOf(Shapes[] kinds)
    {
        var stream = new List<int>();
        foreach (var kind in kinds)
        {
            var shapes = kind.Covering;
            stream.Add(shapes.Length);
            foreach (var rings in shapes)
            {
                stream.Add(rings.Length);
                foreach (var ring in rings)
                {
                    stream.Add(ring.Length);
                    foreach (var (x, y) in ring)
                    {
                        stream.Add(x);
                        stream.Add(y);
                    }
                }
            }
        }
        return [.. stream];
    }

    /// <summary>
    /// The placed objects as the Mosaic takes them, three numbers each, x then y then kind, into a new array: each
    /// checked to stand in the tiles from (<paramref name="left"/>, <paramref name="top"/>) to
    /// (<paramref name="right"/>, <paramref name="bottom"/>), and to be of a kind of the ground's.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">An object stands outside those tiles, or its kind isn't one of <see cref="Kinds"/>.</exception>
    internal int[] Numbers(ReadOnlySpan<MapObject> objects, int left, int top, int right, int bottom)
    {
        var numbers = new int[objects.Length * 3];
        for (var i = 0; i < objects.Length; i++)
        {
            var (at, kind) = objects[i];
            if (
                at.X < 0
                || at.Y < 0
                || at.X / Map.PerTile < left
                || at.X / Map.PerTile > right
                || at.Y / Map.PerTile < top
                || at.Y / Map.PerTile > bottom
            )
            {
                throw new ArgumentOutOfRangeException(
                    nameof(objects),
                    at,
                    "A map object stands outside the tiles it's given for."
                );
            }
            ArgumentOutOfRangeException.ThrowIfNegative(kind, nameof(objects));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(kind, _kinds.Length, nameof(objects));
            (numbers[3 * i], numbers[(3 * i) + 1], numbers[(3 * i) + 2]) = (at.X, at.Y, kind);
        }
        return numbers;
    }

    /// <summary>
    /// Refuses <paramref name="masks"/> that aren't none or one for each of <paramref name="tiles"/> tiles, or have a
    /// bit past <see cref="SubTiles"/> squared.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">They aren't.</exception>
    internal void Check(ReadOnlySpan<ulong> masks, long tiles)
    {
        if (masks.IsEmpty)
            return;
        ArgumentOutOfRangeException.ThrowIfNotEqual(masks.Length, tiles, nameof(masks));
        var bits = SubTiles * SubTiles;
        if (bits >= 64)
            return;
        var past = ~((1UL << bits) - 1);
        foreach (var mask in masks)
        {
            if ((mask & past) != 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(masks),
                    mask,
                    $"A tile's mask has a bit past its {bits} sub-tiles."
                );
            }
        }
    }
}
