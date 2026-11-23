using System.Diagnostics;
using System.Globalization;
using Loum.Core;

namespace Loum.Benchmarks;

/// <summary>
/// What an edit of the map costs (decision 432), as a table: <c>dotnet run -c Release --project
/// Loum/Tools/Loum.Benchmarks -- edits mosaic 512</c>, then <c>2048</c>, and <c>-- edits jpsw 512</c> for what the
/// switch pays (decision 433), each in its own process under <c>systemd-run --user --scope -q -p
/// MemoryMax=...</c>. On <see cref="RouteMap"/>, 512 tiles a side or the same generator's map of another side, the
/// lab's two edits (hierarchy-lab, RESULTS.md): a wall of 20 tiles sealing a corridor, then pulled down; and one
/// tile in the middle of a piece shut, a trunk standing, then opened, the trunk felled. Each made 21 times, a wall
/// and its pulling down in turn, and timed from outside the call: the median, with what the kernel says it
/// rebuilt, how many storage tiles' tables and how long they took, and how long what's rebuilt whole took, the
/// numbering, the regions' tree and the reach (<see cref="Mosaic.Rebuilt"/>). Under JPSW an edit makes a new grid,
/// so there's one time, the call's. Before the table, what building the whole map takes, to set an edit against.
/// </summary>
internal static class EditsReport
{
    private const int Runs = 21;
    private const int Wall = 20;

    public static int Run(Search search, int side, TextWriter output)
    {
        var routes = RouteMap.Of(RouteDraws.Seed, side, routes: false);
        var clock = Stopwatch.StartNew();
        using var map = RoutesReport.Made(search, routes, searches: 1);
        var build = clock.Elapsed.TotalMilliseconds;
        var costs = (byte[])routes.Costs.Clone();
        if (Corridor(map, costs, side) is not { } corridor)
        {
            output.WriteLine("The map has no corridor a wall of 20 tiles seals.");
            return 1;
        }
        if (MidPiece(costs, side) is not { } trunk)
        {
            output.WriteLine("The map has no tile in the middle of a piece.");
            return 1;
        }
        var open = costs.AsSpan((corridor.Y * side) + corridor.X, Wall).ToArray();
        var shut = new byte[Wall];
        byte[] felled = [costs[(trunk.Y * side) + trunk.X]];
        byte[] standing = [0];
        var pieces = search == Search.Mosaic ? Pieces((Mosaic)map, side) : 0;
        var portals = search == Search.Mosaic ? ((Mosaic)map).Portals(0).Length : 0;
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{search} on {side} by {side}: built in {build:F0} ms, {pieces} pieces, {portals} portals; the wall at ({corridor.X}, {corridor.Y}), the trunk at ({trunk.X}, {trunk.Y})."
            )
        );
        output.WriteLine(
            "| search | side | edit | storage tiles rebuilt | their tables µs | rebuilt whole µs | the call µs median | max |"
        );
        output.WriteLine("| --- | ---: | --- | ---: | ---: | ---: | ---: | ---: |");
        Row(
            output,
            search,
            side,
            "a wall of 20 seals a corridor",
            map,
            corridor.X,
            corridor.Y,
            Wall,
            shut,
            open,
            first: true
        );
        Row(output, search, side, "the wall pulled down", map, corridor.X, corridor.Y, Wall, shut, open, first: false);
        Row(output, search, side, "a trunk stands mid-piece", map, trunk.X, trunk.Y, 1, standing, felled, first: true);
        Row(output, search, side, "the trunk felled", map, trunk.X, trunk.Y, 1, standing, felled, first: false);
        return 0;
    }

    // One row: the edit `there` and its undoing `back`, in turn, `Runs` times each, the one asked for (`first` for
    // `there`) timed.
    private static void Row(
        TextWriter output,
        Search search,
        int side,
        string name,
        Map map,
        int x,
        int y,
        int width,
        byte[] there,
        byte[] back,
        bool first
    )
    {
        var calls = new double[Runs];
        var tiles = new double[Runs];
        var whole = new double[Runs];
        var rebuilt = 0;
        for (var run = 0; run < Runs; run++)
        {
            if (!first)
                map.Edit(x, y, width, 1, there);
            var started = Stopwatch.GetTimestamp();
            map.Edit(x, y, width, 1, first ? there : back);
            calls[run] = Stopwatch.GetElapsedTime(started).TotalMicroseconds;
            if (map is Mosaic mosaic)
            {
                var (count, tilesTook, wholeTook) = mosaic.Rebuilt(0);
                rebuilt = count;
                tiles[run] = tilesTook.TotalMicroseconds;
                whole[run] = wholeTook.TotalMicroseconds;
            }
            if (first)
                map.Edit(x, y, width, 1, back);
        }
        Array.Sort(calls);
        Array.Sort(tiles);
        Array.Sort(whole);
        var parts =
            map is Mosaic
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"{rebuilt} | {tiles[Runs / 2]:F0} | {whole[Runs / 2]:F0}"
                )
                : "the grid | | ";
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"| {search} | {side} | {name} | {parts} | {calls[Runs / 2]:F0} | {calls[^1]:F0} |"
            )
        );
    }

    // A stretch of a row, 20 tiles at the most between two tiles nothing crosses, whose walling parts the tile above
    // its middle from the tile below: found by walling each such stretch in turn, from the map's middle row down,
    // and asking the map. The first tile of the 20 walled, which run on into what nothing crosses already.
    private static (int X, int Y)? Corridor(Map map, byte[] costs, int side)
    {
        var shut = new byte[Wall];
        for (var y = side / 2; y + 1 < side; y++)
        {
            for (var x = 1; x + Wall < side; x++)
            {
                if (costs[(y * side) + x - 1] != 0 || costs[(y * side) + x] == 0)
                    continue;
                var length = 0;
                while (x + length < side && costs[(y * side) + x + length] != 0)
                    length++;
                var middle = x + (length / 2);
                if (
                    length < 3
                    || length > Wall
                    || costs[((y - 1) * side) + middle] == 0
                    || costs[((y + 1) * side) + middle] == 0
                )
                {
                    continue;
                }
                MapPoint above = RouteMap.Centre(((y - 1) * side) + middle, side),
                    below = RouteMap.Centre(((y + 1) * side) + middle, side);
                if (!map.Reaches(0, above, below))
                    continue;
                var open = costs.AsSpan((y * side) + x, Wall).ToArray();
                map.Edit(x, y, Wall, 1, shut);
                var parted = !map.Reaches(0, above, below);
                map.Edit(x, y, Wall, 1, open);
                if (parted)
                    return (x, y);
            }
        }
        return null;
    }

    // A tile it and every tile two or fewer from it cost the same, 8 tiles at least inside its storage tile: from the
    // map's middle on.
    private static (int X, int Y)? MidPiece(byte[] costs, int side)
    {
        const int Margin = 8;
        for (var y = side / 2; y + Margin < side; y++)
        {
            for (var x = side / 2; x + Margin < side; x++)
            {
                if (
                    x % Mosaic.StorageSide < Margin
                    || x % Mosaic.StorageSide >= Mosaic.StorageSide - Margin
                    || y % Mosaic.StorageSide < Margin
                    || y % Mosaic.StorageSide >= Mosaic.StorageSide - Margin
                    || costs[(y * side) + x] == 0
                )
                {
                    continue;
                }
                var level = true;
                for (var dy = -2; dy <= 2 && level; dy++)
                {
                    for (var dx = -2; dx <= 2 && level; dx++)
                        level = costs[((y + dy) * side) + x + dx] == costs[(y * side) + x];
                }
                if (level)
                    return (x, y);
            }
        }
        return null;
    }

    // How many pieces the mosaic's one kind has.
    private static int Pieces(Mosaic map, int side)
    {
        var pieces = new int[side * side];
        map.Pieces(0, pieces, new byte[side * side]);
        return pieces.AsValueEnumerable().Max() + 1;
    }
}
