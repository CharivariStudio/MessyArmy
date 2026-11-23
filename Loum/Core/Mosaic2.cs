using Loum.Interop;

namespace Loum.Core;

/// <summary>
/// The Mosaic library behind a <see cref="Map"/> (decision 478), over <c>loum_mosaic2</c>: today's kernel ported into
/// its own repository and held to it bit for bit, so every call answers as <see cref="Mosaic"/>'s does, the same tables,
/// hashes and routes, before and after every edit (#228, <see cref="Search.Mosaic2"/>). One difference of shape: the
/// library takes each kind of movement's costs once, and each route kind, a body (decision 474), names its kind of
/// movement, where today's kernel takes each route kind's costs. A map made from route kinds' costs, as
/// <see cref="Mosaic"/>'s are, gives each its own kind of movement.
/// </summary>
internal sealed class Mosaic2 : MosaicMap
{
    private readonly int[] _movements; // each route kind's kind of movement, by its place
    private readonly int[] _firsts; // each kind of movement's first route kind, whose costs an edit hands on as its
    private readonly bool _ownMovements; // each route kind is its own kind of movement: an edit's costs go as given
    private byte[] _patch = []; // an edit's costs by kind of movement, grown once to the largest
    private ulong _handle;

    /// <summary>
    /// A mosaic of <paramref name="width"/> by <paramref name="height"/> tiles from <paramref name="costs"/>, a route
    /// kind's tiles after another's, each its own kind of movement, <paramref name="searches"/> of which run at once,
    /// nothing standing on it: as <see cref="Mosaic"/>'s.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">As <see cref="Mosaic"/>'s.</exception>
    internal Mosaic2(int width, int height, int kinds, ReadOnlySpan<byte> costs, int searches = 1)
        : this(width, height, kinds, costs, searches, MapGround.None, [], []) { }

    /// <summary>
    /// The same, with what stands on the map (m5b, decision 457): <paramref name="ground"/>'s sub-tiles, kinds and
    /// radii, <paramref name="masks"/>, each tile's mask row by row or none for none masked, and
    /// <paramref name="objects"/>, each placed on the map. As <see cref="Mosaic"/>'s.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">As <see cref="Mosaic"/>'s.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="ground"/> is null.</exception>
    internal Mosaic2(
        int width,
        int height,
        int kinds,
        ReadOnlySpan<byte> costs,
        int searches,
        MapGround ground,
        ReadOnlySpan<ulong> masks,
        ReadOnlySpan<MapObject> objects
    )
        : this(width, height, kinds, costs, OwnMovements(kinds), searches, ground, masks, objects) { }

    /// <summary>
    /// A mosaic of <paramref name="width"/> by <paramref name="height"/> tiles for <paramref name="movements"/> kinds of
    /// movement from <paramref name="costs"/>, a kind of movement's tiles after another's, each row by row; its route
    /// kinds, each its kind of movement's place in <paramref name="kinds"/>, every kind of movement some route kind's,
    /// and its radius <paramref name="ground"/>'s; <paramref name="searches"/> of which run at once; and what stands on
    /// it, as the other's.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A side isn't 1 to <see cref="Map.MaxSide"/>, <paramref name="movements"/> or the route kinds 1 to <see cref="Map.MaxKinds"/>, a route kind's kind of movement none of them, the costs not one a tile and kind of movement, <paramref name="searches"/> not 1 to <see cref="Map.MaxSearches"/>, or as the other's.</exception>
    /// <exception cref="ArgumentException">A kind of movement no route kind moves by: an edit, given each route kind's costs, couldn't give its own.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="ground"/> is null.</exception>
    internal Mosaic2(
        int width,
        int height,
        int movements,
        ReadOnlySpan<byte> costs,
        ReadOnlySpan<int> kinds,
        int searches,
        MapGround ground,
        ReadOnlySpan<ulong> masks,
        ReadOnlySpan<MapObject> objects
    )
        : base(width, height, kinds.Length, searches, ground)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(movements, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(movements, Native.Mosaic2MaxMovements);
        Check(width, height, movements, costs, searches, ground, masks);
        ArgumentOutOfRangeException.ThrowIfLessThan(kinds.Length, 1, nameof(kinds));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(kinds.Length, MaxKinds, nameof(kinds));
        Movements = movements;
        _movements = kinds.ToArray();
        _firsts = FirstsOf(movements, _movements);
        _ownMovements = movements == kinds.Length && Array.TrueForAll(_firsts, kind => _movements[kind] == kind);
        var numbers = ground.Numbers(objects, 0, 0, width - 1, height - 1);
        LoumNative.EnsureCompatible();
        Status.Check(
            Native.Mosaic2New(
                width,
                height,
                movements,
                costs,
                _movements,
                ground.RadiiOf(kinds.Length),
                ground.SubTiles,
                masks,
                ground.Kinds.Count,
                ground.Stream,
                numbers,
                searches,
                out _handle
            ),
            "Making a mosaic of the Mosaic library"
        );
    }

    /// <inheritdoc/>
    public override Search Search => Search.Mosaic2;

    /// <summary>How many kinds of movement the map holds costs for: what <see cref="Costs"/> gives one a tile each.</summary>
    internal int Movements { get; }

    /// <inheritdoc/>
    public override int WayOn(int kind, MapPoint from, MapPoint goal, Span<MapPoint> turns)
    {
        Check(kind, from, goal);
        // Two numbers a turn (loum_mosaic2.h): a walker's few turns on the stack, a caller's many in an array.
        Span<int> numbers = turns.Length <= 64 ? stackalloc int[turns.Length * 2] : new int[turns.Length * 2];
        Status.Check(
            Native.Mosaic2WayOn(_handle, kind, from.X, from.Y, goal.X, goal.Y, numbers, out var count),
            "Asking a mosaic the way on"
        );
        Points(numbers, turns[..count]);
        return count;
    }

    /// <inheritdoc/>
    public override int Route(int kind, MapPoint from, MapPoint goal, Span<MapPoint> points, out long cost)
    {
        Check(kind, from, goal);
        Span<int> numbers = points.Length <= 64 ? stackalloc int[points.Length * 2] : new int[points.Length * 2];
        Status.Check(
            Native.Mosaic2Route(_handle, kind, from.X, from.Y, goal.X, goal.Y, numbers, out var count, out cost),
            "Searching a mosaic"
        );
        Points(numbers, points[..Math.Min(count, points.Length)]);
        return count;
    }

    /// <inheritdoc/>
    public override (int Left, int Top, int Right, int Bottom)? Box(int kind, MapPoint from, MapPoint goal)
    {
        Check(kind, from, goal);
        Status.Check(
            Native.loum_mosaic2_box(
                _handle,
                kind,
                from.X,
                from.Y,
                goal.X,
                goal.Y,
                out var left,
                out var top,
                out var right,
                out var bottom
            ),
            "Asking a mosaic for a route's box"
        );
        return right < left ? null : (left, top, right, bottom);
    }

    /// <inheritdoc/>
    public override bool Reaches(int kind, MapPoint from, MapPoint goal)
    {
        Check(kind, from, goal);
        Status.Check(
            Native.loum_mosaic2_reaches(_handle, kind, from.X, from.Y, goal.X, goal.Y, out var reaches),
            "Asking a mosaic what a unit reaches"
        );
        return reaches != 0;
    }

    /// <inheritdoc/>
    public override bool Clear(int kind, MapPoint from, MapPoint onto)
    {
        Check(kind, from, onto);
        Status.Check(
            Native.loum_mosaic2_clear(_handle, kind, from.X, from.Y, onto.X, onto.Y, out var clear),
            "Asking a mosaic whether a line is clear"
        );
        return clear != 0;
    }

    /// <inheritdoc/>
    public override ulong TablesHash(int kind)
    {
        Check(kind);
        Status.Check(Native.loum_mosaic2_tables_hash(_handle, kind, out var hash), "Hashing a mosaic's tables");
        return hash;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The route kinds of one kind of movement are given the same costs, as they cross every tile at its cost: the
    /// library takes each kind of movement's once, its first route kind's. An edit whose memory can't be had spoils
    /// the map (<c>loum_mosaic2.h</c>, mosaic#3's Q-B): every later call that reads its tables throws
    /// <see cref="InsufficientMemoryException"/>, where today's Mosaic answers no route.
    /// </remarks>
    /// <exception cref="ArgumentException">Two route kinds of one kind of movement are given different costs.</exception>
    internal override void Edit(
        int left,
        int top,
        int width,
        int height,
        ReadOnlySpan<byte> costs,
        ReadOnlySpan<ulong> masks,
        ReadOnlySpan<MapObject> objects
    )
    {
        Check(left, top, width, height, costs, masks);
        var byMovement = ByMovement(costs, width * height); // Check: a rectangle of the map, its costs a span's
        var numbers = objects.IsEmpty ? [] : Ground.Numbers(objects, left, top, left + width - 1, top + height - 1);
        Status.Check(
            Native.Mosaic2Edit(_handle, left, top, width, height, byMovement, masks, numbers),
            "Editing a mosaic"
        );
    }

    /// <inheritdoc/>
    public override (int Tiles, TimeSpan TilesTook, TimeSpan WholeTook) Rebuilt(int kind)
    {
        Check(kind);
        Status.Check(
            Native.loum_mosaic2_rebuilt(_handle, kind, out var tiles, out var tilesNs, out var wholeNs),
            "Reading what a mosaic's edit rebuilt"
        );
        return (tiles, TimeSpan.FromTicks(tilesNs / 100), TimeSpan.FromTicks(wholeNs / 100));
    }

    /// <inheritdoc/>
    public override ulong[] StorageHashes(int kind)
    {
        Check(kind);
        Status.Check(
            Native.Mosaic2StorageHashes(_handle, kind, [], out var count),
            "Counting a mosaic's storage tiles"
        );
        var hashes = new ulong[count];
        Status.Check(Native.Mosaic2StorageHashes(_handle, kind, hashes, out _), "Hashing a mosaic's storage tiles");
        return hashes;
    }

    /// <summary>
    /// The costs of every kind of movement, a kind of movement's tiles after another's, each row by row, as the mosaic
    /// was made from them and edited since: what a mosaic is made anew from, for a check (decision 430).
    /// </summary>
    public override byte[] Costs()
    {
        var tiles = Width * Height;
        var costs = new byte[(long)tiles * Movements];
        for (var movement = 0; movement < Movements; movement++)
        {
            Status.Check(
                Native.Mosaic2Costs(_handle, movement, costs.AsSpan(movement * tiles, tiles)),
                "Reading a mosaic's costs"
            );
        }
        return costs;
    }

    /// <inheritdoc/>
    public override (ulong[] Masks, MapObject[] Objects) Standing()
    {
        var masks = new ulong[(long)Width * Height];
        Status.Check(Native.Mosaic2Masks(_handle, masks), "Reading a mosaic's masks");
        Status.Check(Native.Mosaic2Objects(_handle, [], out var count), "Counting a mosaic's objects");
        var numbers = new int[count * 3];
        Status.Check(Native.Mosaic2Objects(_handle, numbers, out _), "Reading a mosaic's objects");
        return (masks, Objects(numbers));
    }

    /// <inheritdoc/>
    public override int LeafPieces(int kind, int x, int y, Span<int> pieces, Span<byte> costs)
    {
        CheckLeaves(kind, x, y, pieces, costs);
        Status.Check(
            Native.Mosaic2LeafPieces(_handle, kind, x, y, pieces, costs, out var count),
            "Reading a tile's leaves"
        );
        return count;
    }

    /// <inheritdoc/>
    public override void Pieces(int kind, Span<int> pieces, Span<byte> costs)
    {
        CheckPieces(kind, pieces, costs);
        Status.Check(Native.Mosaic2Pieces(_handle, kind, pieces, costs), "Reading a mosaic's pieces");
    }

    /// <inheritdoc/>
    private protected override long[] PortalLeaves(int kind)
    {
        Status.Check(Native.Mosaic2Portals(_handle, kind, [], out var count), "Counting a mosaic's portals");
        var leaves = new long[count * 2];
        Status.Check(Native.Mosaic2Portals(_handle, kind, leaves, out _), "Reading a mosaic's portals");
        return leaves;
    }

    /// <inheritdoc/>
    internal override MosaicMap Fresh(byte[] costs, ulong[] masks, MapObject[] objects) =>
        new Mosaic2(Width, Height, Movements, costs, _movements, 1, Ground, masks, objects);

    /// <inheritdoc/>
    public override void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, 0);
        if (handle != 0)
            Status.Check(Native.loum_mosaic2_free(handle), "Freeing a mosaic");
    }

    // Each of `kinds` route kinds its own kind of movement.
    private static int[] OwnMovements(int kinds)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(kinds, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(kinds, MaxKinds);
        var movements = new int[kinds];
        for (var kind = 0; kind < kinds; kind++)
            movements[kind] = kind;
        return movements;
    }

    /// <summary>
    /// Each of <paramref name="count"/> kinds of movement's first route kind among <paramref name="kinds"/>, each route
    /// kind's kind of movement: what an edit given each route kind's costs hands on as each kind of movement's.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A route kind's kind of movement is none of them.</exception>
    /// <exception cref="ArgumentException">One of them is no route kind's: an edit couldn't give its costs.</exception>
    internal static int[] FirstsOf(int count, ReadOnlySpan<int> kinds)
    {
        var firsts = new int[count];
        Array.Fill(firsts, -1);
        for (var kind = kinds.Length - 1; kind >= 0; kind--)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(kinds[kind], nameof(kinds));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(kinds[kind], count, nameof(kinds));
            firsts[kinds[kind]] = kind;
        }
        var unused = Array.IndexOf(firsts, -1);
        if (unused >= 0)
        {
            throw new ArgumentException(
                $"Kind of movement {unused} is no route kind's: give the routes only those some route kind moves by.",
                nameof(kinds)
            );
        }
        return firsts;
    }

    // An edit's costs, given a route kind's rectangle of `tiles` after another's, as the library takes them: a kind of
    // movement's after another's, its first route kind's, the others of it checked to be the same.
    private ReadOnlySpan<byte> ByMovement(ReadOnlySpan<byte> costs, int tiles)
    {
        if (_ownMovements)
            return costs;
        for (var kind = 0; kind < Kinds; kind++)
        {
            var first = _firsts[_movements[kind]];
            if (first != kind && !costs.Slice(kind * tiles, tiles).SequenceEqual(costs.Slice(first * tiles, tiles)))
            {
                throw new ArgumentException(
                    $"Route kinds {first} and {kind} move alike but are given different costs: a kind of movement crosses each tile at one cost.",
                    nameof(costs)
                );
            }
        }
        var length = tiles * Movements;
        if (_patch.Length < length)
            _patch = new byte[length]; // grown once to the largest edit, as a walk's own scratch is
        for (var movement = 0; movement < Movements; movement++)
            costs.Slice(_firsts[movement] * tiles, tiles).CopyTo(_patch.AsSpan(movement * tiles, tiles));
        return _patch.AsSpan(0, length);
    }
}
