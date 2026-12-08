using Godot;
using Loum.Values;
using Messy.Content;
using Messy.Game;

namespace Messy.Presenter;

/// <summary>The smoke run's check of units with a body (decision 474): see <see cref="Bodied"/>.</summary>
public sealed partial class Smoke
{
    // How far from the gap's middle a unit is sent each way across it, in milli-tiles, and how many gaps are tried.
    private const int AcrossGap = 1_800,
        MostGaps = 8;

    // Decision 474, when the data has units of two bodies, one larger than the other, as it will once the designer
    // writes them; skipped, saying so, while it has none. On the generated map, a gap between two map objects' shapes
    // the smaller body fits through with room to spare and the larger doesn't, nothing else near it, the ground round it
    // made grass: the smaller-bodied unit, sent from one side of the gap to the other, threads it, crossing the segment
    // between the shapes' nearest points; the larger one, sent the same way, goes round, crossing it never, and both
    // arrive, every tick each its radius off every shape, a milli-tile's rounding aside. A gap they don't come through
    // as said (a cluster of trees round it) is let go for the next, a few at most.
    private static bool Bodied(MessySimHost host)
    {
        var map = host.SimMap;
        var snapshot = host.Session.Snapshot;
        int small = -1,
            large = -1;
        for (var slot = 0; slot < snapshot.Count; slot++)
        {
            var radius = host.Mobiles.Has(slot) ? map.Terrains.Radius(host.KindOf(slot)) : 0;
            if (radius > 0 && (small < 0 || radius < map.Terrains.Radius(host.KindOf(small))))
                small = slot;
        }
        for (var slot = 0; slot < snapshot.Count && small >= 0; slot++)
        {
            var radius = host.Mobiles.Has(slot) ? map.Terrains.Radius(host.KindOf(slot)) : 0;
            if (radius > map.Terrains.Radius(host.KindOf(small)) && (large < 0 || radius > Body(host, large)))
                large = slot;
        }
        if (large < 0)
        {
            GD.Print("smoke: the data has no units of two bodies, so none threads a gap another goes round: skipped");
            return true;
        }
        var (smallRadius, largeRadius) = (Body(host, small), Body(host, large));
        GD.Print($"smoke: unit {small} of radius {smallRadius} and unit {large} of radius {largeRadius}");
        var tries = 0;
        foreach (var (near, far) in Gaps(map, smallRadius, largeRadius))
        {
            if (tries++ == MostGaps)
                break;
            var middle = ((near.X + far.X) / 2, (near.Y + far.Y) / 2);
            var length = Math.Sqrt(Math.Pow(far.X - near.X, 2) + Math.Pow(far.Y - near.Y, 2));
            var (alongX, alongY) = (-(far.Y - near.Y) / length, (far.X - near.X) / length);
            Position start =
                    new((int)(middle.Item1 - (alongX * AcrossGap)), (int)(middle.Item2 - (alongY * AcrossGap))),
                goal = new((int)(middle.Item1 + (alongX * AcrossGap)), (int)(middle.Item2 + (alongY * AcrossGap)));
            int left = (int)(middle.Item1 / MessyMap.TileSize) - 3,
                top = (int)(middle.Item2 / MessyMap.TileSize) - 3;
            host.Session.Send(SetTerrain.Of(BakedContent.Data, Terrains.Grass, left, top, 7, 7));
            host.StepNow(1);
            Position one = new((int)near.X, (int)near.Y),
                other = new((int)far.X, (int)far.Y);
            GD.Print($"smoke: a gap from {one} to {other}, the units sent from {start} to {goal}");
            var smallWalked = new List<Position>();
            if (Across(host, small, start, goal, one, other, smallWalked) is not { } threads)
                continue;
            if (!threads)
            {
                GD.Print("smoke: the smaller body went round: trying the next gap");
                continue;
            }
            var largeWalked = new List<Position>();
            if (Across(host, large, start, goal, one, other, largeWalked) is not { } through)
                continue;
            if (through)
            {
                GD.PrintErr($"smoke: unit {large}, of radius {largeRadius}, came through a gap its body doesn't fit");
                return false;
            }
            GD.Print($"smoke: unit {small} threaded the gap, unit {large} went round");
            return Clear(map, host, small, smallWalked) && Clear(map, host, large, largeWalked);
        }
        GD.PrintErr($"smoke: no gap the smaller body threads and the larger can go round, in {tries} tries");
        return false;
    }

    // The radius of the body of the unit in `slot`, milli-tiles.
    private static int Body(MessySimHost host, int slot) => host.SimMap.Terrains.Radius(host.KindOf(slot));

    // The unit in `slot` sent to `start`, standing there, then to `goal`: whether its way there crossed the segment from
    // `one` to `other`, each tick's position on it into `walked`; null when it never stood on either.
    private static bool? Across(
        MessySimHost host,
        int slot,
        Position start,
        Position goal,
        Position one,
        Position other,
        List<Position> walked
    )
    {
        var unit = host.Session.Snapshot.IdOf(slot);
        host.Session.Send(new MoveUnit(unit, start));
        if (!StandsAt(host, slot, start, null))
            return null;
        host.Session.Send(new MoveUnit(unit, goal));
        walked.Add(host.Positions.Current(slot));
        if (!StandsAt(host, slot, goal, walked))
            return null;
        var crossed = false;
        for (var i = 1; i < walked.Count; i++)
            crossed |= Cross(walked[i - 1], walked[i], one, other);
        return crossed;
    }

    // Steps until the unit in `slot` stands on `to`, each tick's position into `walked` when there's one: false, saying
    // so, when it doesn't within the bound.
    private static bool StandsAt(MessySimHost host, int slot, Position to, List<Position>? walked)
    {
        for (var tick = 1; tick <= MostTicks; tick++)
        {
            if (host.Positions.Current(slot) == to)
                return true;
            host.StepNow(1);
            walked?.Add(host.Positions.Current(slot));
        }
        GD.Print(
            $"smoke: unit {slot} still at {host.Positions.Current(slot)}, {MostTicks} ticks after it was sent to {to}"
        );
        return false;
    }

    // True when every position of `walked`, the unit in `slot`'s, keeps its radius off every map object's shape, within
    // two milli-tiles of the walk's rounding.
    private static bool Clear(MessyMap map, MessySimHost host, int slot, List<Position> walked)
    {
        var radius = Math.Max(0, Body(host, slot) - 2);
        foreach (var at in walked)
        {
            foreach (var placed in map.Placed)
            {
                if (Math.Abs(placed.At.X - at.X) > 3_000 || Math.Abs(placed.At.Y - at.Y) > 3_000)
                    continue;
                if (map.Objects.Shapes(placed.Entry) is not { } shapes)
                    continue;
                if (Loum.Values.Footprints.Near(shapes, (placed.At.X, placed.At.Y), (at.X, at.Y), radius))
                {
                    GD.PrintErr($"smoke: unit {slot} at {at}, within its radius of the map object at {placed.At}");
                    return false;
                }
            }
        }
        return true;
    }

    // The gaps between two map objects' shapes, row by row of the first: their nearest points, the gap wider than the
    // smaller body by a quarter tile and narrower than the larger, three tiles or more in from the map's edge, the way
    // across it clear (`Alone`).
    private static IEnumerable<((double X, double Y) Near, (double X, double Y) Far)> Gaps(
        MessyMap map,
        int smaller,
        int larger
    )
    {
        var placed = map.Placed.ToArray();
        for (var i = 0; i < placed.Length; i++)
        {
            if (map.Objects.Shapes(placed[i].Entry) is not { } one)
                continue;
            for (var j = i + 1; j < placed.Length; j++)
            {
                if (
                    Math.Abs(placed[j].At.Y - placed[i].At.Y) > 2_000
                    || Math.Abs(placed[j].At.X - placed[i].At.X) > 2_000
                )
                {
                    continue;
                }
                if (map.Objects.Shapes(placed[j].Entry) is not { } other)
                    continue;
                var (gap, near, far) = Apart(one, placed[i].At, other, placed[j].At);
                if (gap <= (2 * smaller) + 250 || gap >= (2 * larger) - 20)
                    continue;
                var middle = ((near.X + far.X) / 2, (near.Y + far.Y) / 2);
                const int Edge = 3 * MessyMap.TileSize;
                if (
                    middle.Item1 < Edge
                    || middle.Item2 < Edge
                    || middle.Item1 > (map.Size * MessyMap.TileSize) - Edge
                    || middle.Item2 > (map.Size * MessyMap.TileSize) - Edge
                )
                {
                    continue;
                }
                var along = (-(far.Y - near.Y) / gap, (far.X - near.X) / gap);
                if (Alone(map, placed, (i, j), middle, along, (smaller, larger)))
                    yield return (near, far);
            }
        }
    }

    // True when the way across the gap at `middle`, `AcrossGap` each way along `along`, keeps the smaller radius and a
    // little more off every shape but those of the placed objects at `i` and `j`, and its two ends the larger radius and
    // a little more off every shape: what the smaller body walks straight through, and both stand on.
    private static bool Alone(
        MessyMap map,
        PlacedObject[] placed,
        (int I, int J) pair,
        (double X, double Y) middle,
        (double X, double Y) along,
        (int Smaller, int Larger) radii
    )
    {
        const int Every = 20; // milli-tiles between the points the way is sampled at
        for (var step = -AcrossGap; step <= AcrossGap; step += Every)
        {
            var at = ((int)(middle.X + (along.X * step)), (int)(middle.Y + (along.Y * step)));
            var end = Math.Abs(step) == AcrossGap;
            for (var k = 0; k < placed.Length; k++)
            {
                if (Math.Abs(placed[k].At.X - at.Item1) > 3_000 || Math.Abs(placed[k].At.Y - at.Item2) > 3_000)
                    continue;
                if (map.Objects.Shapes(placed[k].Entry) is not { } shapes)
                    continue;
                var mine = k == pair.I || k == pair.J;
                if (mine && !end)
                    continue;
                var room = (end ? radii.Larger : radii.Smaller) + 50;
                if (Loum.Values.Footprints.Near(shapes, (placed[k].At.X, placed[k].At.Y), at, room))
                    return false;
            }
        }
        return true;
    }

    // How far apart two placed objects' shapes are, in doubles, with their nearest points: 0 where they overlap or touch.
    private static (double Gap, (double X, double Y) Near, (double X, double Y) Far) Apart(
        Shapes one,
        Position oneAt,
        Shapes other,
        Position otherAt
    )
    {
        var best = (Gap: double.MaxValue, Near: (0.0, 0.0), Far: (0.0, 0.0));
        foreach (var (a, b) in Edges(one, oneAt))
        {
            foreach (var (c, d) in Edges(other, otherAt))
            {
                foreach (
                    var (point, from, to, flip) in new[]
                    {
                        (a, c, d, false),
                        (b, c, d, false),
                        (c, a, b, true),
                        (d, a, b, true),
                    }
                )
                {
                    var foot = Foot(point, from, to);
                    var gap = Math.Sqrt(Math.Pow(point.X - foot.X, 2) + Math.Pow(point.Y - foot.Y, 2));
                    if (gap < best.Gap)
                        best = flip ? (gap, foot, point) : (gap, point, foot);
                }
            }
        }
        return best;
    }

    // Each edge of `shapes` standing at `at`, in milli-tiles.
    private static IEnumerable<((double X, double Y) A, (double X, double Y) B)> Edges(Shapes shapes, Position at)
    {
        for (var s = 0; s < shapes.Count; s++)
        {
            foreach (var ring in shapes[s])
            {
                for (var i = 0; i < ring.Count; i++)
                {
                    var next = ring[(i + 1) % ring.Count];
                    yield return ((at.X + ring[i].X, at.Y + ring[i].Y), (at.X + next.X, at.Y + next.Y));
                }
            }
        }
    }

    // The point of the segment from `from` to `to` nearest `point`.
    private static (double X, double Y) Foot(
        (double X, double Y) point,
        (double X, double Y) from,
        (double X, double Y) to
    )
    {
        double dx = to.X - from.X,
            dy = to.Y - from.Y,
            length = (dx * dx) + (dy * dy);
        var along =
            length == 0 ? 0 : Math.Clamp((((point.X - from.X) * dx) + ((point.Y - from.Y) * dy)) / length, 0, 1);
        return (from.X + (along * dx), from.Y + (along * dy));
    }
}
