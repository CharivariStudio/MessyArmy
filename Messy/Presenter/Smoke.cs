using Godot;
using Messy.Game;

namespace Messy.Presenter;

/// <summary>
/// The headless smoke run (#104): with <c>-- --smoke</c> on Godot's command line, it checks the main scene's chain from
/// the click to the sim and back to the display: the first unit sent through the units view's right-click path to a
/// walkable tile a few tiles away, ticks run until it stands there. It prints what it saw and quits, 0 when it held,
/// 1 when it didn't. Without the argument it does nothing.
/// </summary>
public sealed partial class Smoke : Node
{
    private const int MostTicks = 2_000;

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
        GD.Print(
            $"smoke: seed {host.Seed}, a {host.Map.Size}×{host.Map.Size} map, {snapshot.Count} units at {snapshot.Time}"
        );
        if (snapshot.Count == 0 || !positions.Has(0))
            return false;
        var from = positions.Current(0);
        var to = Target(host.Map, from);
        GD.Print($"smoke: unit 0 at {from}, sent to {to}");
        units.Send(
            0,
            new Vector2(Loum.Presentation.Space.Tiles(to.X), Loum.Presentation.Space.Tiles(to.Y)) * units.TileSize
        );
        for (var tick = 0; tick < MostTicks; tick++)
        {
            host.StepNow(1);
            if (positions.Current(0) == to)
            {
                GD.Print($"smoke: arrived at {to} after {snapshot.Time}, {tick + 1} ticks");
                return true;
            }
        }
        GD.PrintErr($"smoke: still at {positions.Current(0)} after {MostTicks} ticks");
        return false;
    }

    // The centre of the first walkable tile at least 4 tiles from the unit, looking along a growing square.
    private static Position Target(MessyMap map, Position from)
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
                        Math.Max(Math.Abs(dx), Math.Abs(dy)) == ring
                        && x >= 0
                        && y >= 0
                        && x < map.Size
                        && y < map.Size
                        && MessyMap.IsWalkable(map.At(x, y))
                    )
                    {
                        return MessyMap.Centre(x, y);
                    }
                }
            }
        }
        throw new InvalidOperationException("No walkable tile 4 tiles or more from unit 0.");
    }
}
