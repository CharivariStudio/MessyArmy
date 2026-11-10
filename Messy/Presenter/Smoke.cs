using Godot;
using Messy.Content;
using Messy.Game;

namespace Messy.Presenter;

/// <summary>
/// The headless smoke run (#104, #109): with <c>-- --smoke</c> on Godot's command line, it checks the main scene's
/// chain from the click to the sim and back to the display, and that a unit goes round what it can't cross: the first
/// unit sent through the units view's right-click path to a tile whose straight line from it crosses water, ticks run
/// until it stands there, on no tick standing on a tile a walker can't cross; in a dev build, its route asked first,
/// as the debug view asks it (#111), ending there over tiles a walker crosses. It prints what it saw and quits, 0 when
/// it held, 1 when it didn't. Without the argument it does nothing.
/// </summary>
public sealed partial class Smoke : Node
{
    private const int MostTicks = 2_000;
    private const int MostTries = 50;

    /// <summary>The host whose session it checks.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    /// <summary>The units view whose click path it sends through.</summary>
    [Export]
    public NodePath Units { get; set; } = new("../Units");

    /// <inheritdoc/>
    public override void _Ready()
    {
        if (!OS.GetCmdlineUserArgs().AsSpan().Contains("--smoke"))
            return;
        // After every node's _Ready: the views have their colors and channels.
        Callable.From(Run).CallDeferred();
    }

    private void Run()
    {
        var held = false;
        try
        {
            held = Check();
        }
        catch (Exception error) // whatever failed, the run ends, saying it: a smoke run that hangs checks nothing
        {
            GD.PrintErr($"smoke: {error.Message}");
        }
        GD.Print($"smoke: {(held ? "ok" : "FAILED")}");
        GetTree().Quit(held ? 0 : 1);
    }

    private bool Check()
    {
        var host = GetNode<MessySimHost>(Host);
        var units = GetNode<UnitsView>(Units);
        host.Paused = true; // the smoke run steps by itself, not by the clock
        var snapshot = host.Session.Snapshot;
        var positions = host.Positions;
        var map = host.Map;
        GD.Print($"smoke: seed {host.Seed}, a {map.Size}×{map.Size} map, {snapshot.Count} units at {snapshot.Time}");
        if (snapshot.Count == 0 || !positions.Has(0))
            return false;
        var walk = map.Terrains.Kind(MessyTerrains.Walk);
        var water = map.Terrains.Place(Terrains.Water);
        var from = positions.Current(0);
        var tries = 0;
        foreach (var (to, crossed) in Targets(map, from, walk, water))
        {
            if (tries == MostTries)
                break;
            tries++;
            GD.Print($"smoke: unit 0 at {from}, sent to {to}, across the water of tile {crossed}");
            units.Send(
                0,
                new Vector2(Loum.Presentation.Space.Tiles(to.X), Loum.Presentation.Space.Tiles(to.Y)) * units.TileSize
            );
            host.StepNow(1);
            if (positions.Current(0) == from)
            {
                GD.Print("smoke: refused, no route leads there: trying the next");
                continue;
            }
            return Routed(host, map, walk, to) && Arrives(host, map, walk, to);
        }
        GD.PrintErr($"smoke: no tile across water that a route leads to, in {tries} tries");
        return false;
    }

    // The debug view's route of unit 0 (#111), asked of the session between ticks: in a dev build, it leads over tiles
    // a walker crosses and ends on `to`, and asking it changes nothing the walk then does (Arrives checks the walk).
    // A release build has no such call: nothing to check.
    private static bool Routed(MessySimHost host, MessyMap map, int walk, Position to)
    {
#if LOUM_NAMES
        var route = new List<Position>();
        if (!host.Session.Route(host.Session.Snapshot.IdOf(0), route) || route.Count == 0)
        {
            GD.PrintErr("smoke: unit 0 walks, but has no route");
            return false;
        }
        foreach (var waypoint in route)
        {
            if (map.Cost(walk, waypoint.X / MessyMap.TileSize, waypoint.Y / MessyMap.TileSize) == 0)
            {
                GD.PrintErr($"smoke: its route's waypoint {waypoint} is on a tile a walker can't cross");
                return false;
            }
        }
        if (route[^1] != to)
        {
            GD.PrintErr($"smoke: its route ends at {route[^1]}, not at {to}");
            return false;
        }
        GD.Print($"smoke: its route, {route.Count} waypoints, ends at {to}");
#else
        _ = (host, map, walk, to);
#endif
        return true;
    }

    // Steps until unit 0 stands on `to`, checking each tick that it stands on a tile a walker crosses.
    private static bool Arrives(MessySimHost host, MessyMap map, int walk, Position to)
    {
        var positions = host.Positions;
        for (var tick = 1; tick <= MostTicks; tick++)
        {
            var at = positions.Current(0);
            if (map.Cost(walk, at.X / MessyMap.TileSize, at.Y / MessyMap.TileSize) == 0)
            {
                GD.PrintErr($"smoke: at {at} after {tick} ticks, on a tile a walker can't cross");
                return false;
            }
            if (at == to)
            {
                GD.Print($"smoke: arrived at {to} after {host.Session.Snapshot.Time}, {tick} ticks, round the water");
                return true;
            }
            host.StepNow(1);
        }
        GD.PrintErr($"smoke: still at {positions.Current(0)} after {MostTicks} ticks");
        return false;
    }

    // The centre of each tile a walker crosses, at least 4 tiles from the unit, whose straight line from it crosses
    // a water tile, with that tile: nearest first, looking along a growing square.
    private static IEnumerable<(Position To, (int X, int Y) Crossed)> Targets(
        MessyMap map,
        Position from,
        int walk,
        int water
    )
    {
        var (fx, fy) = (from.X / MessyMap.TileSize, from.Y / MessyMap.TileSize);
        for (var ring = 4; ring < map.Size; ring++)
        {
            for (var dy = -ring; dy <= ring; dy++)
            {
                for (var dx = -ring; dx <= ring; dx++)
                {
                    var (x, y) = (fx + dx, fy + dy);
                    if (
                        Math.Max(Math.Abs(dx), Math.Abs(dy)) != ring
                        || x < 0
                        || y < 0
                        || x >= map.Size
                        || y >= map.Size
                        || map.Cost(walk, x, y) == 0
                    )
                    {
                        continue;
                    }
                    var to = MessyMap.Centre(x, y);
                    if (Crossed(map, from, to, water) is { } crossed)
                        yield return (to, crossed);
                }
            }
        }
    }

    // The first water tile the straight line from `from` to `to` crosses, looked for every tenth of a tile.
    private static (int X, int Y)? Crossed(MessyMap map, Position from, Position to, int water)
    {
        const int Step = MessyMap.TileSize / 10;
        var steps = Math.Max(Math.Abs(to.X - from.X), Math.Abs(to.Y - from.Y)) / Step;
        for (var i = 1; i < steps; i++)
        {
            var x = (from.X + ((to.X - from.X) * i / steps)) / MessyMap.TileSize;
            var y = (from.Y + ((to.Y - from.Y) * i / steps)) / MessyMap.TileSize;
            if (map.At(x, y) == water)
                return (x, y);
        }
        return null;
    }
}
