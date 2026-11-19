namespace Loum.Core;

/// <summary>
/// A game's rule for a walked line (decision 468): whether a unit walks the straight line between two points clear,
/// and what walking it costs, in the game's own effort. What
/// <see cref="TurnCuts.Cut{TLine}(ref TLine, MapPoint, MapPoint, MapPoint, int, Span{MapPoint})"/>
/// tests and prices a turn's cut by, the same rule the game's walk pulls its route straight by (decision 420's note),
/// so a cut is open and no dearer exactly when the walk would find it so. A struct, so a cut calls it with no delegate and allocates nothing.
/// </summary>
public interface ILineCost
{
    /// <summary>
    /// True when a unit walks the straight line from <paramref name="from"/> to <paramref name="onto"/> clear, with
    /// what walking it costs, <paramref name="effort"/>, in the game's units; false when it can't.
    /// </summary>
    bool Line(MapPoint from, MapPoint onto, out long effort);
}

/// <summary>
/// How a walk cuts its turns (decision 468): each sharp turn of a pulled route replaced by a few short straight pieces
/// across its corner, so a walker's path is a curve sampled at about a tick or two of walking, each piece still a
/// straight segment the game's exact line test and pricing take as they are. The cut goes back along each of the
/// turn's two legs <see cref="Share"/> of the shorter, at most <see cref="Most"/>, and is kept only when every piece
/// is clear and the effort doesn't rise. The game's data sets both (Messy's <c>map:</c>, decision 469).
/// </summary>
public readonly record struct TurnCuts
{
    /// <summary>The most points a cut has: its first and last on the turn's two legs, and two at most between them.</summary>
    public const int MostPoints = 4;

    /// <summary>A whole leg, in the basis points <see cref="Share"/> is in.</summary>
    public const int WholeLeg = 10_000;

    /// <summary>
    /// The most <see cref="Share"/> can be, half a leg: two turns at the ends of one leg each cut back at most half of
    /// it, so their cuts never cross.
    /// </summary>
    public const int MostShare = WholeLeg / 2;

    /// <summary>A quarter of the shorter leg (decision 468), in basis points.</summary>
    public const int DefaultShare = 2_500;

    /// <summary>At most 400 milli-tiles back along a leg (decision 468).</summary>
    public const int DefaultMost = 400;

    // cos(θ/2), what the arc's weight is, in parts of this: 16 bits, so a point's sum of products stays well inside
    // 64 bits for any point of a map (decision 429's 2^25 milli-tiles a side).
    private const long WeightScale = 1L << 16;

    // The furthest a point of a map is from its corner along an axis, in milli-tiles: under 2^25.
    private const long MostMilli = (long)Map.MaxSide * Map.PerTile;

    /// <summary>The settings a game's data says: <paramref name="share"/> and <paramref name="most"/>.</summary>
    /// <param name="share">How far back along each leg a cut starts, in basis points of the shorter leg: 0 to <see cref="MostShare"/>, 0 for no cut.</param>
    /// <param name="most">The most it starts back along a leg, in milli-tiles: 0 or more, 0 for no cut.</param>
    /// <exception cref="ArgumentOutOfRangeException">A value is out of its range.</exception>
    public TurnCuts(int share, int most)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(share);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(share, MostShare);
        ArgumentOutOfRangeException.ThrowIfNegative(most);
        Share = share;
        Most = most;
    }

    /// <summary>Decision 468's: a quarter of the shorter leg, at most 400 milli-tiles.</summary>
    public static TurnCuts Default => new(DefaultShare, DefaultMost);

    /// <summary>False when no turn is cut: no share of a leg, or none at most.</summary>
    public bool Cuts => Share > 0 && Most > 0;

    /// <summary>No cut: every turn sharp, as before decision 468.</summary>
    public static TurnCuts None => default;

    /// <summary>How far back along each of a turn's legs its cut starts, in basis points of the shorter leg.</summary>
    public int Share { get; }

    /// <summary>The most a cut starts back along a leg, in milli-tiles.</summary>
    public int Most { get; }

    /// <summary>
    /// The cut of the turn at <paramref name="corner"/> of a walk from <paramref name="from"/> on to
    /// <paramref name="after"/>, into <paramref name="points"/>, as many as it has: none when the turn stays sharp.
    /// Its first point is on the leg into the corner and its last on the leg out of it, each <c>d</c> from the
    /// corner, <c>d</c> being <see cref="Share"/> of the shorter leg, at most <see cref="Most"/>; between them, for a
    /// turn past 45°, a point on the arc they approximate, and for one past 90° two: points of the circle's arc
    /// tangent to both legs at the first and the last, a rational quadratic with the corner as its control point
    /// (weight cos(θ/2)), at about even steps of its angle, so no turn between pieces is past the turn over their
    /// number. A point fewer while a piece would be shorter than <paramref name="pace"/>, a tick's walk. The pieces stay in the
    /// triangle of the first, the corner and the last, so the path is never further than <c>d</c> from the sharp one.
    /// Kept only when <paramref name="line"/> finds every new segment clear, from <paramref name="from"/> to the first
    /// and from the last to <paramref name="after"/> among them, and the whole costs no more than the two sharp legs
    /// (decision 420's rule for the pull); a straight on, a turn straight back, legs too short to cut a milli-tile off,
    /// or no cut set, stay sharp too, as does one whose points round to one, a turn nearly straight back. Whole numbers
    /// only, rounded to the milli-tile, so the same on every machine; allocates nothing.
    /// </summary>
    /// <typeparam name="TLine">The game's rule for a line, a struct.</typeparam>
    /// <param name="line">What tests and prices each line.</param>
    /// <param name="from">Where the leg into the corner starts: where the walker asks its way on. Each point a map's, 0 to <see cref="Map.MaxSide"/> tiles each way.</param>
    /// <param name="corner">The turn.</param>
    /// <param name="after">Where the leg out of it ends: the walk's next pulled turn.</param>
    /// <param name="pace">About a tick's walk, in milli-tiles, more than 0: the shortest a piece may be when more than one.</param>
    /// <param name="points">Where the cut's points go: room for <see cref="MostPoints"/>.</param>
    /// <returns>How many points the cut has, 2 to <see cref="MostPoints"/>; 0 when the turn stays sharp.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pace"/> isn't more than 0, or a point isn't a map's.</exception>
    /// <exception cref="ArgumentException"><paramref name="points"/> has less room than <see cref="MostPoints"/>.</exception>
    public int Cut<TLine>(
        ref TLine line,
        MapPoint from,
        MapPoint corner,
        MapPoint after,
        int pace,
        Span<MapPoint> points
    )
        where TLine : struct, ILineCost => Cutting(ref line, from, corner, after, -1, pace, points);

    /// <summary>
    /// As <see cref="Cut{TLine}(ref TLine, MapPoint, MapPoint, MapPoint, int, Span{MapPoint})"/>, the two sharp legs'
    /// effort given, <paramref name="sharp"/>, where the walk priced them already as it pulled to
    /// <paramref name="corner"/> and on to <paramref name="after"/> by the same <paramref name="line"/>, both clear: the
    /// cut tests neither again.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">As the other, or <paramref name="sharp"/> is below 0.</exception>
    /// <exception cref="ArgumentException">As the other.</exception>
    public int Cut<TLine>(
        ref TLine line,
        MapPoint from,
        MapPoint corner,
        MapPoint after,
        long sharp,
        int pace,
        Span<MapPoint> points
    )
        where TLine : struct, ILineCost
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sharp);
        return Cutting(ref line, from, corner, after, sharp, pace, points);
    }

    // The cut, `sharp` the two legs' effort, or below 0 for them to be tested and priced here.
    private int Cutting<TLine>(
        ref TLine line,
        MapPoint from,
        MapPoint corner,
        MapPoint after,
        long sharp,
        int pace,
        Span<MapPoint> points
    )
        where TLine : struct, ILineCost
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pace);
        if (points.Length < MostPoints)
            throw new ArgumentException($"A cut needs room for {MostPoints} points.", nameof(points));
        if (!OnAMap(from) || !OnAMap(corner) || !OnAMap(after))
        {
            throw new ArgumentOutOfRangeException(
                nameof(from),
                $"A cut's points are a map's, 0 to {MostMilli} milli-tiles each way: {from}, {corner}, {after}."
            );
        }
        if (Share == 0 || Most == 0)
            return 0;
        // Map points are under 2^25 milli-tiles a side (decision 429): a squared length fits 64 bits, a product of two
        // takes 128.
        long ux = (long)corner.X - from.X,
            uy = (long)corner.Y - from.Y,
            vx = (long)after.X - corner.X,
            vy = (long)after.Y - corner.Y;
        long inward = (ux * ux) + (uy * uy),
            outward = (vx * vx) + (vy * vy);
        if (inward == 0 || outward == 0 || (ux * vy) - (uy * vx) == 0)
            return 0; // no leg, or no corner: straight on or straight back
        long into = Root(inward),
            onto = Root(outward);
        var back = Math.Min(Math.Min(into, onto) * Share / WholeLeg, Most);
        if (back < 1)
            return 0;
        var first = new MapPoint(corner.X - (int)Nearest(back * ux, into), corner.Y - (int)Nearest(back * uy, into));
        var last = new MapPoint(corner.X + (int)Nearest(back * vx, onto), corner.Y + (int)Nearest(back * vy, onto));
        // A cut whose chord's middle is within a milli-tile of the corner changes nothing a walker could see.
        long sx = (long)first.X + last.X - (2L * corner.X),
            sy = (long)first.Y + last.Y - (2L * corner.Y);
        if ((sx * sx) + (sy * sy) < 4)
            return 0;
        // How sharp: past 90° when the legs point apart, past 45° when cos²θ < 1/2, so three, two or one piece.
        var dot = (ux * vx) + (uy * vy);
        var pieces =
            dot < 0 ? 3
            : 2 * (Int128)dot * dot >= (Int128)inward * outward ? 1
            : 2;
        // cos(θ/2) = √((1 + cos θ) / 2), θ the turn: the weight that puts the curve's points on a circle. The legs'
        // rounded lengths can put 1 + cos θ a hair below 0 near a turn straight back: 0 then.
        var halfCosine = WeightScale * WeightScale * (((Int128)into * onto) + dot) / (2 * (Int128)into * onto);
        var weight = Root((long)Int128.Max(0, halfCosine));
        var count = Arc(first, corner, last, weight, pieces, points);
        while (pieces > 1 && Shortest(points[..count]) < pace)
        {
            pieces--;
            count = Arc(first, corner, last, weight, pieces, points);
        }
        // A turn nearly straight back, its ends rounded onto one point: a piece of no length, no cut.
        if (Shortest(points[..count]) == 0)
            return 0;
        return Kept(ref line, from, corner, after, sharp, points[..count]) ? count : 0;
    }

    // True when `point` is one of a map's: 0 to MostMilli each way.
    private static bool OnAMap(MapPoint point) => (uint)point.X <= MostMilli && (uint)point.Y <= MostMilli;

    // The cut's points for `pieces` pieces on the rational quadratic from `first` to `last` with `corner` as its control
    // point and `weight` (of WeightScale) its weight, a circle's arc, into `points`: how many, `pieces` + 1. Its points
    // at even steps of the arc's angle, near enough: the middle, t = 1/2, for two pieces, and t = 3/8 and 5/8 for
    // three, where thirds of t would bunch a sharp turn into the middle piece (59.7° of a 179° turn there, 63° at
    // thirds). Each as (1 - t)², 2t(1 - t) and t² in 4ths or 64ths.
    private static int Arc(
        MapPoint first,
        MapPoint corner,
        MapPoint last,
        long weight,
        int pieces,
        Span<MapPoint> points
    )
    {
        points[0] = first;
        for (var step = 1; step < pieces; step++)
        {
            var (start, control, end) =
                pieces == 2 ? (1, 2, 1)
                : step == 1 ? (25, 30, 9)
                : (9, 30, 25);
            long before = start * WeightScale,
                middle = control * weight,
                beyond = end * WeightScale;
            var whole = before + middle + beyond;
            points[step] = new MapPoint(
                (int)Nearest((before * first.X) + (middle * corner.X) + (beyond * last.X), whole),
                (int)Nearest((before * first.Y) + (middle * corner.Y) + (beyond * last.Y), whole)
            );
        }
        points[pieces] = last;
        return pieces + 1;
    }

    // The length of the shortest of the pieces between `points`, in milli-tiles, rounded.
    private static long Shortest(ReadOnlySpan<MapPoint> points)
    {
        var shortest = long.MaxValue;
        for (var i = 1; i < points.Length; i++)
        {
            long dx = (long)points[i].X - points[i - 1].X,
                dy = (long)points[i].Y - points[i - 1].Y;
            shortest = Math.Min(shortest, Root((dx * dx) + (dy * dy)));
        }
        return shortest;
    }

    // Decision 468's rule: every line of the cut clear, and its effort no more than the two sharp legs', `sharp`, or
    // where that's below 0, as they're tested and priced here.
    private static bool Kept<TLine>(
        ref TLine line,
        MapPoint from,
        MapPoint corner,
        MapPoint after,
        long sharp,
        ReadOnlySpan<MapPoint> points
    )
        where TLine : struct, ILineCost
    {
        if (sharp < 0)
        {
            if (!line.Line(from, corner, out var into) || !line.Line(corner, after, out var onto))
                return false;
            sharp = into + onto;
        }
        if (!line.Line(from, points[0], out var cut) || cut > sharp)
            return false;
        for (var i = 1; i < points.Length; i++)
        {
            if (!line.Line(points[i - 1], points[i], out var piece))
                return false;
            cut += piece;
            if (cut > sharp)
                return false;
        }
        return line.Line(points[^1], after, out var rest) && cut + rest <= sharp;
    }

    // `value / by` rounded to the nearest, halves away from zero, `by` more than 0.
    private static long Nearest(long value, long by) =>
        value >= 0 ? (value + (by / 2)) / by : -((-value + (by / 2)) / by);

    // The square root of `squared`, 0 or more, rounded to the nearest: past r + 0.5 when it's past r² + r. D1: no
    // floating point in the sim.
    private static long Root(long squared)
    {
        if (squared < 2)
            return squared;
        var root = 1L << ((System.Numerics.BitOperations.Log2((ulong)squared) / 2) + 1);
        while (true)
        {
            var better = (root + (squared / root)) / 2;
            if (better >= root)
                break;
            root = better;
        }
        return squared - (root * root) > root ? root + 1 : root;
    }
}
