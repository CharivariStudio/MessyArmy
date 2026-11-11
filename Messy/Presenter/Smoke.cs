using Godot;
using Loum.GodotKit;
using Loum.Presentation;
using Messy.Content;
using Messy.Game;

namespace Messy.Presenter;

/// <summary>
/// The headless smoke run (#104, #109, #116): with <c>-- --smoke</c> on Godot's command line, it checks the main
/// scene's chain from a click to the sim, through Godot's own input and camera, then quits, 0 when every check held, 1
/// when one didn't, printing what it saw. It checks that the map's <c>TileMapLayer</c> puts a few cells (the map's
/// corners and one inside) on the projection's tiles, a point near each corner of their diamonds in that cell; that a
/// left click on unit 0's disc, pushed to the viewport at one zoom and pan of the camera, selects it; and that a right
/// click at the centre of a milli-tile, at another zoom and pan, sends it to that milli-tile: the centre of the nearest
/// tile a walker crosses, at least 4 tiles away, whose straight line from it crosses water and that a route leads to.
/// The unit must then stand exactly on that point within a bound of ticks, on no tick on a tile a walker can't cross;
/// in a dev build its route, asked as the debug view asks it (#111), must end there over tiles a walker crosses. It
/// draws nothing (headless Godot renders nothing), so what the screen shows isn't checked. Without the argument it
/// does nothing.
/// </summary>
public sealed partial class Smoke : Node
{
    private const int MostTicks = 2_000;
    private const int MostTries = 50;

    // The most ticks an order's first waypoint takes to come (decision 415), and more: a unit that hasn't moved by
    // then was refused.
    private const int MostTicksToSetOff = 10;

    /// <summary>The host whose session it checks.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    /// <summary>The units view the clicks reach.</summary>
    [Export]
    public NodePath Units { get; set; } = new("../Units");

    /// <summary>The map view whose cells and projection it checks.</summary>
    [Export]
    public NodePath Map { get; set; } = new("../Map");

    /// <summary>The camera it zooms and pans before each click.</summary>
    [Export]
    public NodePath Camera { get; set; } = new("../Camera");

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
        var mapView = GetNode<MapView>(Map);
        var camera = GetNode<Camera2D>(Camera);
        host.Paused = true; // the smoke run steps by itself, not by the clock
        var snapshot = host.Session.Snapshot;
        var positions = host.Positions;
        var map = host.Map;
        GD.Print($"smoke: seed {host.Seed}, a {map.Size}×{map.Size} map, {snapshot.Count} units at {snapshot.Time}");
        if (snapshot.Count == 0 || !positions.Has(0) || !Laid(mapView))
            return false;
        var projection = mapView.Projection;
        var foot = units.At(0, host.Alpha);
        var onDisc = foot + (new Vector2(0.4f, -0.5f) * 0.35f * projection.TileHeight); // off its centre, on its disc
        if (!View(camera, foot, new Vector2(0.23f, -0.31f), 0.31f) || !Click(units, MouseButton.Left, onDisc))
            return false;
        if (units.Selected != 0)
        {
            GD.PrintErr($"smoke: a left click on unit 0's disc selected {units.Selected}");
            return false;
        }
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
            // The centre of the milli-tile, so the camera's float rounding can't reach its edges.
            var point = projection
                .TilesToScreen((to.X + 0.5) / Space.PerTile, (to.Y + 0.5) / Space.PerTile)
                .ToVector2();
            if (!View(camera, point, new Vector2(-0.27f, 0.19f), 0.47f) || !Click(units, MouseButton.Right, point))
                return false;
            if (!SetsOff(host, from))
            {
                GD.Print("smoke: refused, no route leads there: trying the next");
                continue;
            }
            return Routed(host, map, walk, to) && Arrives(host, map, walk, to);
        }
        GD.PrintErr($"smoke: no tile across water that a route leads to, in {tries} tries");
        return false;
    }

    // Steps until unit 0 has left `from`: true when it has. An order's first waypoint comes a few ticks after it
    // runs (decision 415), the unit standing until then; refused, it stands on.
    private static bool SetsOff(MessySimHost host, Position from)
    {
        for (var tick = 1; tick <= MostTicksToSetOff; tick++)
        {
            host.StepNow(1);
            if (host.Positions.Current(0) != from)
            {
                GD.Print($"smoke: set off {tick} ticks after its order was sent");
                return true;
            }
        }
        return false;
    }

    // The map's TileMapLayer lays its cells on the projection's tiles, one for one: a few cells' centres where the
    // projection puts them, and a point near each corner of their diamonds in that cell.
    private static bool Laid(MapView map)
    {
        var (projection, last) = (map.Projection, map.Size - 1);
        var half = new Vector2(projection.TileWidth / 2f, projection.TileHeight / 2f);
        foreach (var cell in new[] { new Vector2I(0, 0), new(last, 0), new(0, last), new(last, last), new(31, 17) })
        {
            var centre = projection.TileCentre(cell.X, cell.Y).ToVector2();
            var placed = map.ToGlobal(map.MapToLocal(cell));
            if (placed.DistanceTo(centre) > 0.01f)
            {
                GD.PrintErr($"smoke: the map's cell {cell} is at {placed}, its tile's centre at {centre}");
                return false;
            }
            foreach (var corner in new[] { new Vector2(0, -1), new(1, 0), new(0, 1), new(-1, 0) })
            {
                var near = centre + (corner * half * 0.95f);
                var found = map.LocalToMap(map.ToLocal(near));
                if (found != cell)
                {
                    GD.PrintErr($"smoke: the map's cell at {near}, near a corner of tile {cell}, is {found}");
                    return false;
                }
            }
        }
        GD.Print("smoke: the map's cells are the projection's tiles");
        return true;
    }

    // Zooms and pans the camera so the map's `point` shows `away` from the view's middle, in views (headless Godot's is
    // 64 pixels square), and checks the viewport draws through it: the zoom its scale, its centre the view's middle.
    private bool View(Camera2D camera, Vector2 point, Vector2 away, float zoom)
    {
        var size = GetViewport().GetVisibleRect().Size;
        var centre = point - (away * size / zoom);
        camera.Zoom = new Vector2(zoom, zoom);
        camera.Position = centre;
        camera.ForceUpdateScroll();
        var canvas = GetViewport().GetCanvasTransform();
        var middle = size / 2;
        if (!Mathf.IsEqualApprox(canvas.X.Length(), zoom) || (canvas * centre).DistanceTo(middle) > 0.01f)
        {
            GD.PrintErr($"smoke: the camera at {centre}, zoom {zoom}, but the viewport draws through {canvas}");
            return false;
        }
        return true;
    }

    // Pushes a click of `button` to the viewport where the map's `point` is on screen, as Godot's input would.
    private bool Click(UnitsView units, MouseButton button, Vector2 point)
    {
        var at = units.GetGlobalTransformWithCanvas() * point;
        var size = GetViewport().GetVisibleRect().Size;
        if (at.X < 0 || at.Y < 0 || at.X >= size.X || at.Y >= size.Y)
        {
            GD.PrintErr($"smoke: the map's {point} is off the screen, at {at}");
            return false;
        }
        GD.Print($"smoke: {button} click at {at} on the screen, the map's {point}");
        foreach (var pressed in new[] { true, false })
        {
            var click = new InputEventMouseButton
            {
                ButtonIndex = button,
                Pressed = pressed,
                Position = at,
                GlobalPosition = at,
            };
            GetViewport().PushInput(click);
        }
        return true;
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
