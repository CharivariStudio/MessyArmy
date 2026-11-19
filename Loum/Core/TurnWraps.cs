namespace Loum.Core;

/// <summary>
/// A game's obstacles as a walk's turn bends round them (decision 470): the corners of what a unit can't cross, or
/// crosses dearer than the ground it walks, near a turn. Supplied beside the game's <see cref="ILineCost"/>, by the
/// same rule the game's line test and pricing keep, so a wrap round these corners is one the walk would find open. A
/// struct, so a wrap calls it with no delegate and allocates nothing.
/// </summary>
public interface IObstacleCorners
{
    /// <summary>
    /// The obstacle corners in or on the triangle of <paramref name="walker"/>, <paramref name="turn"/> and
    /// <paramref name="after"/>, a unit of the game walking from the first through the second on to the third: each
    /// point, in milli-tiles, where an obstacle's outline bends outward (a corner of a cell it can't cross, or crosses
    /// dearer than where it walks, whose other cells round the point are free, and a vertex of a map object's shape),
    /// in an order that is the same on every run. The chain is wrapped round those in or on the triangle alone; past
    /// radius 0 every corner given, in it or beside it, is held the radius off the wrap's lines (decision 474), so a
    /// game gives those near the triangle too where it can. Every corner given counts toward
    /// <see cref="TurnWraps.MostCorners"/>. Read until the next call.
    /// </summary>
    ReadOnlySpan<MapPoint> Corners(MapPoint walker, MapPoint turn, MapPoint after);
}

/// <summary>
/// How a walk wraps a turn round the obstacle corners it bends at (decision 470). On plain ground a route turns at a
/// cell's centre, and the pull only drops turns; so for the next turn between the walker and the turn after it, the
/// obstacle corners inside that triangle (<see cref="IObstacleCorners"/>) give the taut chain round them, the
/// shortest way from the walker to the turn after that keeps them all on the far side; each corner is rounded on an
/// arc of the unit's radius centred on it, met and left at tangents, with as many points between as decision 468
/// counts by angle, every point rounded away from the corner, and at radius 0 the bend stands a milli-tile off the
/// corner, away from the obstacle (touching counts as a cut). The wrap is kept when every new line is clear and its
/// effort no more than the sharp turn's two legs (decision 420's rule), as <see cref="ILineCost"/> says; otherwise the
/// turn is the game's to cut as decision 468 does. A walk takes the chain's first corners, as many whole as its next
/// point and its cut's fields hold (decision 471): a corner after them comes as the walk's next turn, when the way on is
/// asked from their last point. Whole numbers only, so the same on every machine; allocates nothing.
/// </summary>
public static class TurnWraps
{
    /// <summary>The most corners a chain wraps: a turn whose chain has more is left to the cut.</summary>
    public const int MostChain = 16;

    /// <summary>
    /// The most corners a wrap looks at, those a game gives for a turn's triangle, in it or not: what a game's scratch for
    /// them would hold. A turn given more is left to the cut.
    /// </summary>
    public const int MostCorners = 4_096;

    /// <summary>The largest radius a wrap takes, in milli-tiles: 16 tiles.</summary>
    public const int MostRadius = 16 * Map.PerTile;

    // cos(θ/2), the arc's weight, in parts of this, as TurnCuts weighs its own.
    private const long WeightScale = 1L << 16;

    // The least weight an arc is drawn with: a turn round one corner past about 175° is no wrap.
    private const long LeastWeight = WeightScale / 24;

    // The furthest a point of a map is from its corner along an axis, in milli-tiles: under 2^25.
    private const long MostMilli = (long)Map.MaxSide * Map.PerTile;

    // How many times a wrap's radius is grown to keep its chords clear of its corners before it's given up, and how many
    // halvings then look for the least that does.
    private const int Tries = 4,
        Halves = 8;

    /// <summary>
    /// The wrap of the turn at <paramref name="turn"/> of a walk from <paramref name="from"/> on to
    /// <paramref name="after"/>, round the obstacle corners <paramref name="corners"/> finds in that triangle, on arcs of
    /// <paramref name="radius"/>: the points of the chain's first corners into <paramref name="points"/>, as many
    /// corners whole as it holds (decision 471), none when the turn isn't wrapped. A corner's points at radius 0 are one,
    /// a milli-tile off the corner each way it faces out, so up to <see cref="TurnCuts.MostPoints"/> corners; past 0
    /// the tangent point the line in meets its arc at, the points on it, and the tangent point it leaves it at, 2 to
    /// <see cref="TurnCuts.MostPoints"/>, a point fewer while a piece would be shorter than <paramref name="pace"/>, as
    /// decision 468 counts them, on the circle of radius r / cos(α/2), α the angle a piece turns, so every chord keeps
    /// <paramref name="radius"/> off its corner (decision 471): the least radius whose chords do, found as they're
    /// worked out, since α turns with it. Kept when <paramref name="line"/> finds every line of the whole
    /// chain clear, from <paramref name="from"/> to <paramref name="after"/>, and the whole costs no more than the two
    /// sharp legs. None when no corner is in the triangle, or the chain has more than <see cref="MostChain"/>, a line of
    /// it isn't clear or it costs more, a point would be off a map, or a point is where the walker stands.
    /// </summary>
    /// <typeparam name="TLine">The game's rule for a line, a struct.</typeparam>
    /// <typeparam name="TCorners">The game's obstacle corners, a struct.</typeparam>
    /// <param name="line">What tests and prices each line.</param>
    /// <param name="corners">What finds the corners.</param>
    /// <param name="from">Where the walker asks its way on. Each point a map's, 0 to <see cref="Map.MaxSide"/> tiles each way.</param>
    /// <param name="turn">The turn.</param>
    /// <param name="after">The walk's next pulled turn after it.</param>
    /// <param name="radius">The unit's radius, in milli-tiles: 0 to <see cref="MostRadius"/>.</param>
    /// <param name="pace">About a tick's walk, in milli-tiles, more than 0: the shortest a piece of an arc may be when it has more than one.</param>
    /// <param name="points">Where the held corners' points go: room for <see cref="TurnCuts.MostPoints"/>.</param>
    /// <returns>How many points the held corners have, 1 to <see cref="TurnCuts.MostPoints"/>; 0 when the turn isn't wrapped.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pace"/> isn't more than 0, <paramref name="radius"/> is out of its range, or a point isn't a map's.</exception>
    /// <exception cref="ArgumentException"><paramref name="points"/> has less room than <see cref="TurnCuts.MostPoints"/>.</exception>
    public static int Wrap<TLine, TCorners>(
        ref TLine line,
        ref TCorners corners,
        MapPoint from,
        MapPoint turn,
        MapPoint after,
        int radius,
        int pace,
        Span<MapPoint> points
    )
        where TLine : struct, ILineCost
        where TCorners : struct, IObstacleCorners =>
        Wrapped(ref line, ref corners, from, turn, after, -1, radius, pace, points);

    /// <summary>
    /// As <see cref="Wrap{TLine, TCorners}(ref TLine, ref TCorners, MapPoint, MapPoint, MapPoint, int, int, Span{MapPoint})"/>,
    /// the two sharp legs' effort given, <paramref name="sharp"/>, where the walk priced them already as it pulled to
    /// <paramref name="turn"/> and on to <paramref name="after"/> by the same <paramref name="line"/>, both clear: the
    /// wrap tests neither again.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">As the other, or <paramref name="sharp"/> is below 0.</exception>
    /// <exception cref="ArgumentException">As the other.</exception>
    public static int Wrap<TLine, TCorners>(
        ref TLine line,
        ref TCorners corners,
        MapPoint from,
        MapPoint turn,
        MapPoint after,
        long sharp,
        int radius,
        int pace,
        Span<MapPoint> points
    )
        where TLine : struct, ILineCost
        where TCorners : struct, IObstacleCorners
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sharp);
        return Wrapped(ref line, ref corners, from, turn, after, sharp, radius, pace, points);
    }

    // The wrap, `sharp` the two legs' effort, or below 0 for them to be tested and priced here once a chain is found.
    private static int Wrapped<TLine, TCorners>(
        ref TLine line,
        ref TCorners corners,
        MapPoint from,
        MapPoint turn,
        MapPoint after,
        long sharp,
        int radius,
        int pace,
        Span<MapPoint> points
    )
        where TLine : struct, ILineCost
        where TCorners : struct, IObstacleCorners
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pace);
        ArgumentOutOfRangeException.ThrowIfNegative(radius);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(radius, MostRadius);
        if (points.Length < TurnCuts.MostPoints)
            throw new ArgumentException($"A wrap needs room for {TurnCuts.MostPoints} points.", nameof(points));
        points = points[..TurnCuts.MostPoints]; // a walk's next point and its cut's three fields, whatever room is given
        if (!OnAMap(from) || !OnAMap(turn) || !OnAMap(after))
        {
            throw new ArgumentOutOfRangeException(
                nameof(from),
                $"A wrap's points are a map's, 0 to {MostMilli} milli-tiles each way: {from}, {turn}, {after}."
            );
        }
        // The turn's side of the line from the walker to the turn after: none straight on or straight back.
        var side = Math.Sign(Cross(from, after, turn));
        if (side == 0)
            return 0;
        // Which of the corners are in or on the triangle, told once, a bit each: the chain is gift-wrapped round them
        // alone.
        var found = corners.Corners(from, turn, after);
        if (found.Length > MostCorners)
            return 0; // more than a wrap looks at: the game cuts it
        Span<ulong> inside = stackalloc ulong[(found.Length + 63) / 64];
        for (var i = 0; i < found.Length; i++)
        {
            if (Inside(from, turn, after, side, found[i]))
                inside[i >> 6] |= 1UL << i;
        }
        Span<MapPoint> chain = stackalloc MapPoint[MostChain];
        var count = Chain(found, inside, from, after, side, chain);
        if (count <= 0)
            return 0; // an open-field turn, or a chain too long to wrap: the game cuts it
        if (sharp < 0)
        {
            if (!line.Line(from, turn, out var into) || !line.Line(turn, after, out var onto))
                return 0; // the sharp legs aren't the walk's own: an answer of the map before an edit
            sharp = into + onto;
        }
        chain = chain[..count];
        if (radius == 0)
            return Sharp(ref line, chain, from, after, side, sharp, points);
        // Decision 474: past radius 0 the arcs keep the radius off every corner given, the chain's own and those beside
        // its lines, in the triangle or just past it (#186's review).
        return Rounded(ref line, chain, from, after, side, radius, pace, sharp, found, points);
    }

    // The taut chain round `corners`, those `inside` marks in the triangle with the turn (a bit each), from `from` to
    // `after`, on the turn's `side` of the line between, into `chain`: gift-wrapping, each corner the one furthest round
    // toward the turn as seen from the last, a nearer one first where two are in line, until none is left on that side
    // of the line on to `after`. How many, 0 for none; -1 when there'd be more than `chain` holds. The chain is convex,
    // each corner a vertex of the hull of `from`, `after` and the corners, so each step finds the next in one pass.
    private static int Chain(
        ReadOnlySpan<MapPoint> corners,
        ReadOnlySpan<ulong> inside,
        MapPoint from,
        MapPoint after,
        int side,
        Span<MapPoint> chain
    )
    {
        var count = 0;
        var at = from;
        while (true)
        {
            var best = after;
            for (var i = 0; i < corners.Length; i++)
            {
                var corner = corners[i];
                if ((inside[i >> 6] & (1UL << i)) == 0 || corner == at)
                    continue;
                var round = Math.Sign(Cross(at, best, corner)) * side; // past `best`, toward the turn
                if (round > 0 || (round == 0 && Dot(at, corner, best) > 0 && Squared(at, corner) < Squared(at, best)))
                    best = corner;
            }
            if (best == after)
                return count;
            if (count == chain.Length)
                return -1;
            chain[count++] = best;
            at = best;
        }
    }

    // True when `point` is in or on the triangle of `from`, `after` and `turn`, `turn` on `side` of the line from
    // `from` to `after`.
    private static bool Inside(MapPoint from, MapPoint turn, MapPoint after, int side, MapPoint point) =>
        Math.Sign(Cross(from, after, point)) * side >= 0
        && Math.Sign(Cross(after, turn, point)) * side >= 0
        && Math.Sign(Cross(turn, from, point)) * side >= 0;

    // At radius 0: each corner's bend a milli-tile off it each way it faces out, kept as `Kept` says; the first ones'
    // that `points` holds (`Held`), into it.
    private static int Sharp<TLine>(
        ref TLine line,
        ReadOnlySpan<MapPoint> chain,
        MapPoint from,
        MapPoint after,
        int side,
        long sharp,
        Span<MapPoint> points
    )
        where TLine : struct, ILineCost
    {
        Span<MapPoint> bends = stackalloc MapPoint[MostChain];
        for (var i = 0; i < chain.Length; i++)
        {
            var before = i == 0 ? from : chain[i - 1];
            var next = i == chain.Length - 1 ? after : chain[i + 1];
            bends[i] = Off(chain[i], before, next, side);
            if (!OnAMap(bends[i]))
                return 0;
        }
        if (bends[0] == from || !Kept(ref line, from, bends[..chain.Length], after, sharp))
            return 0;
        Span<int> starts = stackalloc int[MostChain + 1]; // a bend a corner
        for (var i = 0; i <= chain.Length; i++)
            starts[i] = i;
        return Held(bends, starts, chain.Length, points);
    }

    // The point a milli-tile off `corner` each way it faces out, between the line in from `before` and the line out to
    // `next`: away from both along the bisector of the angle between them, which holds the obstacle, each coordinate
    // rounded away from the corner, so a milli-tile and no less off a cell's corner where the bisector isn't along an
    // axis. Straight through, off it toward the turn, on `side` of the line.
    private static MapPoint Off(MapPoint corner, MapPoint before, MapPoint next, int side)
    {
        long ux = (long)before.X - corner.X,
            uy = (long)before.Y - corner.Y,
            vx = (long)next.X - corner.X,
            vy = (long)next.Y - corner.Y;
        long inward = (ux * ux) + (uy * uy),
            outward = (vx * vx) + (vy * vy);
        // The bisector out is -(u/|u| + v/|v|): its sign along each axis.
        int x = -SumSign(ux, inward, vx, outward),
            y = -SumSign(uy, inward, vy, outward);
        if (x == 0 && y == 0)
        {
            // Straight through: the line's normal on the turn's side, side × (-dy, dx).
            long dx = (long)next.X - before.X,
                dy = (long)next.Y - before.Y;
            (x, y) = (Math.Sign(-side * dy), Math.Sign(side * dx));
        }
        return new MapPoint(corner.X + x, corner.Y + y);
    }

    // The sign of a/√la + b/√lb, la and lb more than 0: exactly, by squares where a and b have opposite signs.
    private static int SumSign(long a, long la, long b, long lb)
    {
        if (a >= 0 && b >= 0)
            return a == 0 && b == 0 ? 0 : 1;
        if (a <= 0 && b <= 0)
            return -1;
        Int128 left = (Int128)a * a * lb,
            right = (Int128)b * b * la;
        return left > right ? Math.Sign(a)
            : left < right ? Math.Sign(b)
            : 0;
    }

    // Past radius 0: each corner rounded on an arc round it of the least radius found that keeps every piece of the wrap
    // `radius` off its corners, `radius` itself where the chords allow, kept as `Kept` says; the points of the first
    // corners `points` holds whole (`Held`), into it.
    private static int Rounded<TLine>(
        ref TLine line,
        ReadOnlySpan<MapPoint> chain,
        MapPoint from,
        MapPoint after,
        int side,
        int radius,
        int pace,
        long sharp,
        ReadOnlySpan<MapPoint> found,
        Span<MapPoint> points
    )
        where TLine : struct, ILineCost
    {
        Span<MapPoint> way = stackalloc MapPoint[MostChain * TurnCuts.MostPoints];
        Span<int> starts = stackalloc int[MostChain + 1]; // where each corner's points start in `way`, and the end
        // An arc too small leaves a chord inside the radius: grown from it by what the nearest chord lacks until it keeps
        // clear, then the least clear one between found by halves. Which arcs keep clear isn't monotonic once a piece
        // more or fewer fits the pace, so the least is the least of those tried, not the least there is.
        long low = radius - 1,
            high = -1,
            arc = radius;
        for (var tries = 0; tries < Tries && high < 0; tries++)
        {
            if (!Arcs(chain, from, after, side, arc, pace, way, starts))
                return 0;
            var nearest = Nearest(from, after, way[..starts[chain.Length]], found, radius);
            if (nearest >= (long)radius * radius)
            {
                high = arc;
                break;
            }
            low = arc;
            // A chord comes `√nearest` from a corner: the arc grown by `radius / √nearest`, at least a milli-tile more.
            var reach = Math.Max(1, Root(nearest));
            arc = Math.Max(arc + 1, (arc * radius + reach - 1) / reach);
            if (arc > MostRadius * 2L)
                return 0;
        }
        if (high < 0)
            return 0;
        for (var halves = 0; halves < Halves && high - low > 1; halves++)
        {
            var middle = low + ((high - low) / 2);
            if (
                Arcs(chain, from, after, side, middle, pace, way, starts)
                && Nearest(from, after, way[..starts[chain.Length]], found, radius) >= (long)radius * radius
            )
            {
                high = middle;
            }
            else
            {
                low = middle;
            }
        }
        if (!Arcs(chain, from, after, side, high, pace, way, starts))
            return 0; // never: it was clear
        var count = starts[chain.Length];
        if (way[0] == from || !Kept(ref line, from, way[..count], after, sharp))
            return 0;
        return Held(way, starts, chain.Length, points);
    }

    // Decision 471: the chain's first corners whose points all fit in `points`, a walk's next point and its cut's
    // fields, each corner's whole or none of it, a point equal to the one before it left out: how many points. The walk
    // asks its way on from the last, so a stand of trees is wrapped a few corners a search, not one.
    private static int Held(ReadOnlySpan<MapPoint> way, ReadOnlySpan<int> starts, int corners, Span<MapPoint> points)
    {
        var count = 0;
        for (var i = 0; i < corners; i++)
        {
            var whole = count;
            for (var p = starts[i]; p < starts[i + 1]; p++)
            {
                if (count > 0 && points[count - 1] == way[p])
                    continue;
                if (count == points.Length)
                    return whole; // this corner's points don't all fit: held from the next search
                points[count++] = way[p];
            }
        }
        return count;
    }

    // Each corner of `chain` rounded on an arc of `arc` round it, into `way`, the first's points at `starts[0]` = 0, the
    // next's at `starts[1]`, and so on, `starts[chain.Length]` their end: the tangent point the line in meets the arc at,
    // the arc's points, and the tangent point the line out leaves it at, the line in from `from` or the last corner's
    // arc, the line out to the next's arc or `after`. False when the walker or the turn after is on an arc or inside
    // it, or a point would be off a map.
    private static bool Arcs(
        ReadOnlySpan<MapPoint> chain,
        MapPoint from,
        MapPoint after,
        int side,
        long arc,
        int pace,
        Span<MapPoint> way,
        Span<int> starts
    )
    {
        var at = 0;
        for (var i = 0; i < chain.Length; i++)
        {
            starts[i] = at;
            var corner = chain[i];
            // The chain turns away from the turn's side at each corner: its arcs on the other side of each line.
            MapPoint into,
                onto;
            if (i == 0)
            {
                if (Tangent(from, corner, arc, side) is not { } meets)
                    return false;
                into = meets;
            }
            else
            {
                into = Across(chain[i - 1], corner, arc, side, atEnd: true);
            }
            if (i == chain.Length - 1)
            {
                if (Tangent(after, corner, arc, -side) is not { } leaves)
                    return false;
                onto = leaves;
            }
            else
            {
                onto = Across(corner, chain[i + 1], arc, side, atEnd: false);
            }
            if (!OnAMap(into) || !OnAMap(onto))
                return false;
            at += Around(corner, into, onto, pace, way[at..]);
        }
        starts[chain.Length] = at;
        return true;
    }

    // Where the line from `point` touches the circle of `arc` round `corner`, the circle on the far side of the line from
    // `side`, its point rounded away from the corner; null when `point` is on the circle or inside it. For the line out
    // to `point`, `side` the other way: the same tangent seen from its far end.
    private static MapPoint? Tangent(MapPoint point, MapPoint corner, long arc, int side)
    {
        long ex = (long)point.X - corner.X,
            ey = (long)point.Y - corner.Y;
        var squared = (ex * ex) + (ey * ey);
        var within = arc * arc;
        if (squared <= within)
            return null;
        // From the corner, (arc / |e|²) × (arc × e + side × √(|e|² - arc²) × (ey, -ex)): the far side's normal is
        // (ey, -ex) for side 1, the turn's side being the left of the line, (-ey, ex).
        var reach = Root(squared - within);
        Int128 x = ((Int128)arc * ((arc * ex) + (side * reach * ey))),
            y = ((Int128)arc * ((arc * ey) - (side * reach * ex)));
        return new MapPoint(corner.X + (int)Away(x, squared), corner.Y + (int)Away(y, squared));
    }

    // Where the line between the arcs of `arc` round `start` and round `end`, on the turn's `side` of the line between
    // them, touches the one round `end` (`atEnd`) or the one round `start`: arc along the normal from the line between
    // the corners, rounded away from the corner.
    private static MapPoint Across(MapPoint start, MapPoint end, long arc, int side, bool atEnd)
    {
        long dx = (long)end.X - start.X,
            dy = (long)end.Y - start.Y;
        var length = (dx * dx) + (dy * dy);
        var corner = atEnd ? end : start;
        // side × (-dy, dx) / |d| × arc, |d| by its root.
        var reach = Math.Max(1, Root(length));
        return new MapPoint(
            corner.X + (int)Away((Int128)arc * side * -dy, reach),
            corner.Y + (int)Away((Int128)arc * side * dx, reach)
        );
    }

    // The arc round `corner` from `into` to `onto`, both on it, into `way`: `into`, a point between for a turn past
    // 45° and two past 90°, a point fewer while a piece would be shorter than `pace`, and `onto`, each rounded away from
    // the corner; points that round onto the one before left out. How many, 1 to TurnCuts.MostPoints.
    private static int Around(MapPoint corner, MapPoint into, MapPoint onto, int pace, Span<MapPoint> way)
    {
        long ax = (long)into.X - corner.X,
            ay = (long)into.Y - corner.Y,
            bx = (long)onto.X - corner.X,
            by = (long)onto.Y - corner.Y;
        long inward = (ax * ax) + (ay * ay),
            outward = (bx * bx) + (by * by),
            dot = (ax * bx) + (ay * by);
        var pieces =
            dot < 0 ? 3
            : 2 * (Int128)dot * dot >= (Int128)inward * outward ? 1
            : 2;
        // cos(θ/2) = √((1 + cos θ) / 2), θ the angle between the two radii: the turn round the corner.
        long into1 = Root(inward),
            onto1 = Root(outward);
        var halfCosine = WeightScale * WeightScale * (((Int128)into1 * onto1) + dot) / (2 * (Int128)into1 * onto1);
        var weight = Root((long)Int128.Max(0, halfCosine));
        if (pieces > 1 && weight < LeastWeight)
            pieces = 1; // nearly straight back round a spike: one chord, which the clearance check refuses
        var count = Arc(corner, ax, ay, bx, by, weight, pieces, into, onto, way);
        while (pieces > 1 && Shortest(way[..count]) < pace)
        {
            pieces--;
            count = Arc(corner, ax, ay, bx, by, weight, pieces, into, onto, way);
        }
        return Distinct(way[..count]);
    }

    // The arc's points for `pieces` pieces, from `into` to `onto`, a and b the radii to them from `corner`, `weight`
    // cos(θ/2) of WeightScale: the circle's arc as a rational quadratic with the tangents' meeting point as its control,
    // written round the corner as ((1-t)² a + t² b + t(1-t)(a + b)/w) / ((1-t)² + 2t(1-t)w + t²), which stays finite as
    // the control goes far. At t = 1/2 for two pieces, 3/8 and 5/8 for three, as TurnCuts' are, in 64ths.
    private static int Arc(
        MapPoint corner,
        long ax,
        long ay,
        long bx,
        long by,
        long weight,
        int pieces,
        MapPoint into,
        MapPoint onto,
        Span<MapPoint> way
    )
    {
        way[0] = into;
        for (var step = 1; step < pieces; step++)
        {
            var (start, middle, end) =
                pieces == 2 ? (16, 16, 16)
                : step == 1 ? (25, 15, 9)
                : (9, 15, 25);
            // × w × 64 above and below: (start × w a + end × w b + middle × S (a + b)) / S over
            // ((start + end) w + 2 middle w² / S).
            var w = Math.Max(1, weight);
            Int128 x = (start * w * ax) + (end * w * bx) + (middle * WeightScale * (ax + bx)),
                y = (start * w * ay) + (end * w * by) + (middle * WeightScale * (ay + by));
            var below = ((Int128)(start + end) * w * WeightScale) + (2 * (Int128)middle * w * w);
            way[step] = new MapPoint(
                corner.X + (int)Away(x * WeightScale, below),
                corner.Y + (int)Away(y * WeightScale, below)
            );
        }
        way[pieces] = onto;
        return pieces + 1;
    }

    // The points of `way` with any equal to the one before it left out, in place: how many are left.
    private static int Distinct(Span<MapPoint> way)
    {
        var count = 1;
        for (var i = 1; i < way.Length; i++)
        {
            if (way[i] != way[count - 1])
                way[count++] = way[i];
        }
        return count;
    }

    // The least squared distance, in milli-tiles, from a corner of `found` to a line of the wrap, from `from` through
    // `way` to `after`, up to `radius` squared: the chain's own corners and those beside its lines, in the triangle or
    // just past it (decision 474, #186's review), so an arc is grown off a corner a line passes as well as off its own.
    // A wrap whose every line keeps `radius` off them has this `radius`²; the game's line test holds the lines off
    // whatever it gave none of, a wrap refused where one comes nearer. Only corners in a line's box grown by the radius
    // are measured, and only those in the whole wrap's box looked at more. The first line leaves a corner `from` is
    // already nearer than the radius to, off it, where it moves no nearer to it (`Leaves`, decision 474's way out, as
    // the game's line test has it): that corner isn't measured on it.
    private static long Nearest(
        MapPoint from,
        MapPoint after,
        ReadOnlySpan<MapPoint> way,
        ReadOnlySpan<MapPoint> found,
        int radius
    )
    {
        var enough = (long)radius * radius;
        long left = Math.Min(from.X, after.X),
            top = Math.Min(from.Y, after.Y),
            right = Math.Max(from.X, after.X),
            bottom = Math.Max(from.Y, after.Y);
        foreach (var point in way)
        {
            (left, top) = (Math.Min(left, point.X), Math.Min(top, point.Y));
            (right, bottom) = (Math.Max(right, point.X), Math.Max(bottom, point.Y));
        }
        var nearest = enough;
        foreach (var corner in found)
        {
            if (
                corner.X < left - radius
                || corner.X > right + radius
                || corner.Y < top - radius
                || corner.Y > bottom + radius
            )
            {
                continue;
            }
            var at = from;
            for (var p = 0; p <= way.Length; p++)
            {
                var to = p == way.Length ? after : way[p];
                if (
                    corner.X >= Math.Min(at.X, to.X) - radius
                    && corner.X <= Math.Max(at.X, to.X) + radius
                    && corner.Y >= Math.Min(at.Y, to.Y) - radius
                    && corner.Y <= Math.Max(at.Y, to.Y) + radius
                    && !(p == 0 && Leaves(corner, at, to, enough))
                )
                {
                    nearest = Math.Min(nearest, ToSegment(corner, at, to, enough));
                }
                at = to;
            }
        }
        return nearest;
    }

    /// <summary>
    /// Decision 474's way out (PR #198's review): true when the line from <paramref name="from"/> to
    /// <paramref name="to"/>, apart, starts off <paramref name="corner"/> but within √<paramref name="enough"/> of it,
    /// and moves no nearer to it: (from − corner) · (to − from) ≥ 0, the distance to a point being convex along a line.
    /// A walker's points are rounded off the lines it walks, a few milli-tiles inside its radius at most, and a line out
    /// of one is let leave what it stands too near, as the game's line test lets it.
    /// </summary>
    internal static bool Leaves(MapPoint corner, MapPoint from, MapPoint to, long enough)
    {
        long offX = (long)from.X - corner.X,
            offY = (long)from.Y - corner.Y;
        var square = (offX * offX) + (offY * offY);
        if (from == to || square == 0 || square >= enough)
            return false;
        return (offX * ((long)to.X - from.X)) + (offY * ((long)to.Y - from.Y)) >= 0;
    }

    // The squared distance from `point` to the segment from `a` to `b`, in milli-tiles, as a whole number no more than
    // it; or `enough` when it's at least that, which is all a caller needs to know then.
    private static long ToSegment(MapPoint point, MapPoint a, MapPoint b, long enough)
    {
        long dx = (long)b.X - a.X,
            dy = (long)b.Y - a.Y,
            px = (long)point.X - a.X,
            py = (long)point.Y - a.Y;
        var length = (dx * dx) + (dy * dy);
        var along = (px * dx) + (py * dy);
        if (length == 0 || along <= 0)
            return Math.Min(enough, (px * px) + (py * py));
        if (along >= length)
        {
            long qx = (long)point.X - b.X,
                qy = (long)point.Y - b.Y;
            return Math.Min(enough, (qx * qx) + (qy * qy));
        }
        var cross = ((Int128)px * dy) - ((Int128)py * dx);
        var squared = cross * cross;
        return squared >= (Int128)enough * length ? enough : (long)(squared / length);
    }

    // Decision 420's rule for the whole chain: every line from `from` through `way` to `after` clear, and its effort no
    // more than `sharp`, the two sharp legs'.
    private static bool Kept<TLine>(
        ref TLine line,
        MapPoint from,
        ReadOnlySpan<MapPoint> way,
        MapPoint after,
        long sharp
    )
        where TLine : struct, ILineCost
    {
        long walked = 0;
        var at = from;
        foreach (var point in way)
        {
            if (!line.Line(at, point, out var piece))
                return false;
            walked += piece;
            if (walked > sharp)
                return false;
            at = point;
        }
        return line.Line(at, after, out var rest) && walked + rest <= sharp;
    }

    // True when `point` is one of a map's: 0 to MostMilli each way.
    private static bool OnAMap(MapPoint point) => (uint)point.X <= MostMilli && (uint)point.Y <= MostMilli;

    // (b - a) × (c - a): which side of the line from `a` to `b` `c` is on, positive to its left.
    private static long Cross(MapPoint a, MapPoint b, MapPoint c) =>
        (((long)b.X - a.X) * ((long)c.Y - a.Y)) - (((long)b.Y - a.Y) * ((long)c.X - a.X));

    // (b - a) · (c - a).
    private static long Dot(MapPoint a, MapPoint b, MapPoint c) =>
        (((long)b.X - a.X) * ((long)c.X - a.X)) + (((long)b.Y - a.Y) * ((long)c.Y - a.Y));

    // The squared distance between two points.
    private static long Squared(MapPoint a, MapPoint b)
    {
        long dx = (long)a.X - b.X,
            dy = (long)a.Y - b.Y;
        return (dx * dx) + (dy * dy);
    }

    // `value / by` rounded away from zero, `by` more than 0: a point off a corner never nearer it for rounding.
    private static long Away(Int128 value, Int128 by) =>
        (long)(value >= 0 ? (value + by - 1) / by : -((-value + by - 1) / by));

    // The square root of `squared`, 0 or more, floored. D1: no floating point in the sim.
    private static long Root(long squared)
    {
        if (squared < 2)
            return squared;
        var root = 1L << ((System.Numerics.BitOperations.Log2((ulong)squared) / 2) + 1);
        while (true)
        {
            var better = (root + (squared / root)) / 2;
            if (better >= root)
                return root;
            root = better;
        }
    }

    // The length of the shortest of the pieces between `points`, in milli-tiles, floored.
    private static long Shortest(ReadOnlySpan<MapPoint> points)
    {
        var shortest = long.MaxValue;
        for (var i = 1; i < points.Length; i++)
            shortest = Math.Min(shortest, Root(Squared(points[i], points[i - 1])));
        return shortest;
    }
}
