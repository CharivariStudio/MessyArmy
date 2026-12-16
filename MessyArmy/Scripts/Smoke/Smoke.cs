using System.Collections;
using System.Globalization;
using System.Reflection;
using Godot;
using Loum;
using Loum.GodotKit;
using Loum.GodotKit.Console;
using Loum.Presentation;
using Loum.Presentation.Scenes;
using Loum.Values;
using Messy.Content;
using Messy.Game;
#if TOOLS
using Loum.GodotKit.Editor;
#endif

namespace MessyArmy;

/// <summary>
/// The headless smoke run (#104, #109, #116): with <c>-- --smoke</c> on Godot's command line, it checks the main
/// scene's chain from a click to the sim, through Godot's own input and camera, then quits, 0 when every check held, 1
/// when one didn't, printing what it saw. It starts on its own seed, <see cref="Seed"/>, unless the command line gives
/// one (<c>-- --smoke --seed 7</c>). It checks that the map's <c>TileMapLayer</c> puts a few cells (the map's
/// corners and one inside) on the projection's tiles, a point near each corner of their diamonds in that cell; that a
/// left click on unit 0's disc, pushed to the viewport at one zoom and pan of the camera, selects it; and that a right
/// click at the centre of a milli-tile, at another zoom and pan, sends it to that milli-tile: the centre of the nearest
/// tile a walker crosses, at least 4 tiles away, whose straight line from it crosses water and that a route leads to.
/// Its move flag must be drawn there the frame after the click, before any tick runs the order (#407), and gone once
/// the order has run, the unit set off or the order refused; a move off the map, sent and run within one frame, must
/// leave a cross saying OffMap.
/// The unit must then stand exactly on that point within a bound of ticks, on no tick on a tile a walker can't cross;
/// in a dev build its route, asked as the debug view asks it (#111), must end there over tiles a walker crosses. In a
/// dev build too, the debug views must draw under the search the run was started with (decisions 433 and 434,
/// <c>-- --smoke --search jpsw</c> for the other): F3, pressed as a key pushed to the viewport, the Mosaic's pieces,
/// outlines, storage borders and portals, then the walking unit's chain, its short route the box's, outlined (decision
/// 447), or under JPSW the tile grid and none of
/// them; F1 the walker's route. The map objects must stand on the map, one scene each it places (#131), and in a dev
/// build F2 must hatch every sub-tile their footprints block; in an editor's build each one's footprint in the data
/// must be what its scene's collision shapes block, read as the editor tool reads them (#143), unless its box is
/// unticked, and saving a scene must write its footprint as decision 443 says, on a copy of the data (#149), two
/// saves in turn written in the background, the last one's shape kept. Headless
/// Godot renders nothing, so what the screen shows isn't checked: "draws" is what each view counts in its <c>_Draw</c>, which Godot calls headless too, the frame after the key.
/// Then m5b's walk between two trunks (#132, decisions 454 and 460): on a tile two map objects' footprints cut, the
/// unit, sent along the line between them, threads through under the Mosaic, its walk sampled against every shape and
/// touching none, and goes round the tile under JPSW, which closes it whole (decision 433).
/// Then a right angle round a wall's corner, wrapped (decision 470): on a block of grass no footprint masks, round a
/// wall of rock, the unit's walk bends a milli-tile off the wall's corner, keeping off the tile's centre the route turned
/// at, and in a dev build its route is that bend, under either search. Then the second of decision 470's agreed cases:
/// on such a block, water in the middle of a 3 by 3 grid, the unit walked from its top tile to its bottom one hugs the
/// water's side a milli-tile off it, bending a milli-tile off its two corners, under either search.
/// Then, once the data has units of two bodies (decision 474), a gap between two map objects the smaller body threads
/// and the larger goes round, each keeping its radius off every shape; skipped, saying so, while it has none.
/// Then a walker turned round (#181): on such a block, sent back behind itself as it walks, a tick a frame, it's
/// drawn easing onto the corner the sim turns at with no stand, slowing near it, and setting off again.
/// Then a walker round a cut turn (#187), ten frames a tick: its drawn path turns by little from a frame to the next,
/// drawn along a curve through the sim's positions where their polyline turns at each joint at once.
/// Then the map edited in play (decision 432): a band of grass across the map through the unit's row and a wall of
/// rock top to bottom but for that row, by <see cref="SetTerrain"/>, so the gap is the one way across; the unit,
/// sent through it, sets off; the gap is walled while it walks, and it must stop before the wall, on no tick on a
/// tile a walker can't cross nor past the wall; sent across again, it must stand on, its order refused (decision
/// 425). The map view must show the edited cells' new tiles, and in a dev build F3 must follow: every tile a walker
/// crosses tinted, as the map now is, and the pieces beyond the wall hatched, or under JPSW still the grid alone.
/// Then the console (#227), its <c>step</c> run on the next frame before the views (#351), which must read its
/// rejections and its edit of the map; the game ends with it, a step still waiting answered as failed.
/// With <c>-- --smoke --delay-answers</c>, in a dev build, every answer to a query comes a step late (decision 517): a
/// query asked as a view asks it must wait for the next step, and every check runs on with the views' answers late.
/// With <c>-- --smoke --worker</c> the sim runs on a thread of its own (decision 517, mode B, #404): the same checks,
/// each of the run's steps settled, every answer a step late, the console's lines waited for, and the sim's own map,
/// read while the worker may tick, refused. Without <c>--smoke</c> it does nothing.
/// </summary>
public sealed partial class Smoke : Node
{
    private const int MostTicks = 2_000;
    private const int MostTries = 50;

    // The most ticks an order's first waypoint takes to come (decision 415), and more: a unit that hasn't moved by
    // then was refused.
    private const int MostTicksToSetOff = 10;

    // The most milliseconds two saves' writes in turn take, each bound by the program's 5 s, and more.
    private const ulong MostSavingTime = 15_000;

    // The most milliseconds the run waits for what a later frame brings: an answer, a console's line, a new game made
    // on the sim's worker. Time, not frames: headless frames run uncapped.
    private const ulong MostWaiting = 30_000;

    /// <summary>
    /// The seed a smoke run starts on when its command line gives none, <c>-- --seed N</c> winning over it: one whose
    /// map has a tile two map objects cut with room for a body to thread between them, which the walk between two
    /// trunks needs. A system's random stream is seeded by its full type name (decision 62), so whatever reseeds the
    /// maps, a system renamed or moved to another namespace, must re-pick it: 11 since the systems' rename (#354), seed
    /// 1's map having no such tile.
    /// </summary>
    internal const ulong Seed = 11;

    /// <summary>The argument after Godot's own that starts a smoke run, which the host reads too, for its seed.</summary>
    internal const string Argument = "--smoke";

    // What the frames' snapshots hold while the console's check listens, one entry a frame with rejections or map
    // changes: read in this node's _Process, after the host's, as every view reads them. Null while it doesn't listen.
    private List<(string[] Refusals, MapChange[] Changes)>? _heard;

    /// <summary>The host whose session it checks.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    /// <summary>The units view the clicks reach.</summary>
    [Export]
    public NodePath Units { get; set; } = new("../Units");

    /// <summary>The map view whose cells and projection it checks.</summary>
    [Export]
    public NodePath Map { get; set; } = new("../Map");

    /// <summary>The Mosaic's debug view, which F3 shows.</summary>
    [Export]
    public NodePath Mosaic { get; set; } = new("../Mosaic");

    /// <summary>The routes' debug view, which F1 widens to every walker.</summary>
    [Export]
    public NodePath Routes { get; set; } = new("../Routes");

    /// <summary>The map objects' view, whose scenes it counts.</summary>
    [Export]
    public NodePath Objects { get; set; } = new("../Units/Objects");

    /// <summary>The costs' debug view, which F2 shows.</summary>
    [Export]
    public NodePath Costs { get; set; } = new("../Costs");

    /// <summary>The move flags, drawn from the session's pending orders (#407).</summary>
    [Export]
    public NodePath Flags { get; set; } = new("../Flags");

    /// <summary>The scenes, through which it loads the console as the Bootstrap does (#227).</summary>
    [Inject]
    internal ISceneService SceneService { get; set; } = null!; // !: filled by the composition, in the constructor

    /// <summary>The looks, every building's of which it loads with its prefab (decision 504).</summary>
    [Inject]
    internal ILooks Looks { get; set; } = null!; // !: filled by the composition, in the constructor

    /// <summary>The camera it zooms and pans before each click.</summary>
    [Export]
    public NodePath Camera { get; set; } = new("../Camera");

    /// <inheritdoc/>
    public override void _Ready()
    {
        if (!OS.GetCmdlineUserArgs().AsSpan().Contains(Argument))
            return;
        // After every node's _Ready: the views have their colors and channels.
        Callable
            .From(() =>
            {
                _ = Run();
            })
            .CallDeferred();
    }

    // Never faulted: whatever fails inside is caught and said.
    private async Task Run()
    {
        var held = false;
        try
        {
            held = await Check();
        }
        catch (Exception error) // whatever failed, the run ends, saying it: a smoke run that hangs checks nothing
        {
            GD.PrintErr($"smoke: {error.Message}");
        }
        GD.Print($"smoke: {(held ? "ok" : "FAILED")}");
        GetTree().Quit(held ? 0 : 1);
    }

    private async Task<bool> Check()
    {
        var host = GetNode<MessySimHost>(Host);
        var units = GetNode<UnitsView>(Units);
        var mapView = GetNode<MapView>(Map);
        var camera = GetNode<Camera2D>(Camera);
        host.Paused = true; // the smoke run steps by itself, not by the clock
        host.StepNow(0); // a worker's pause taken, and the worker idle: the sim's map read beside it
        if (!Warmed())
            return false;
        var snapshot = host.Session.Snapshot;
        var positions = host.Positions;
        var map = host.SimMap;
        GD.Print($"smoke: seed {host.Seed}, a {map.Size}×{map.Size} map, {snapshot.Count} units at {snapshot.Time}");
        if (snapshot.Count == 0 || !positions.Has(0) || !Laid(mapView) || !Answers(host))
            return false;
        var projection = mapView.Projection;
        var foot = units.At(0);
        var (radius, squash) = units.Disc(0);
        var onDisc = foot + new Vector2(0.4f * radius, -0.5f * radius * squash); // off its centre, on its disc
        if (!View(camera, foot, new Vector2(0.23f, -0.31f), 0.31f) || !Click(units, MouseButton.Left, onDisc))
            return false;
        if (units.Selected != 0)
        {
            GD.PrintErr($"smoke: a left click on unit 0's disc selected {units.Selected}");
            return false;
        }
        if (
            !await Looked()
#if TOOLS
            || !Inspected()
            || !WroteLooks()
#endif
            || !await Structured()
            || !await Footprinted()
            || !Current(map.Objects)
            || !SavedFootprint()
#if TOOLS
            || !await SavedInTurn()
#endif
            || !StoppedAtLimit()
        )
        {
            return false;
        }
        var walk = host.KindOf(0); // unit 0's route kind, its body's among them (decision 474)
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
            if (
                !View(camera, point, new Vector2(-0.27f, 0.19f), 0.47f)
                || !Click(units, MouseButton.Right, point)
                || !await Flagged(host, to)
            )
            {
                return false;
            }
            var setOff = SetsOff(host, from);
            if (!await Unflagged(host))
                return false;
            if (!setOff)
            {
                GD.Print("smoke: refused, no route leads there: trying the next");
                continue;
            }
            return Routed(host, map, walk, to)
                && await Chained(host, to)
                && await Arrives(host, map, walk, to)
                && await DrawnAtRest(host, units, projection, to)
                && Threaded(host)
                && Turned(host)
                && Hugged(host)
                && Bodied(host)
                && await TurnedRound(host, units, projection)
                && await Curved(host, units)
                && await Sealed(host, units, mapView, camera, walk)
                && await Crossed(host, units)
                && await Consoled();
        }
        GD.PrintErr($"smoke: no tile across water that a route leads to, in {tries} tries");
        return false;
    }

    // F3 shows the Mosaic's view, and it draws the structure of the search the run was started with (decisions 433
    // and 434), unit 0 selected and standing: under the Mosaic tinted tiles, the sub-tiles of those footprints cut
    // among them (m5b), outlines, storage borders and portals, no grid; under `--search jpsw` the tile grid alone. A release build has no such view: nothing to check.
    private async Task<bool> Structured()
    {
#if LOUM_NAMES
        var jpsw = Search() == "jpsw";
        var host = GetNode<MessySimHost>(Host);
        if (host.Search != (jpsw ? "jpsw" : "mosaic"))
        {
            GD.PrintErr($"smoke: started with `--search {Search()}`, but the host searches by {host.Search}");
            return false;
        }
        var mosaic = GetNode<MosaicView>(Mosaic);
        Press(Key.F3);
        await Drawn();
        var drawn = mosaic.Drawn;
        GD.Print($"smoke: F3 under {host.Search} drew {drawn}");
        var pieces = drawn is { Tinted: > 0, SubTiles: > 0, Outlines: > 0, Borders: > 0, Bars: > 0, GridLines: 0 };
        var grid =
            drawn is { Tinted: 0, SubTiles: 0, Outlines: 0, Borders: 0, Bars: 0, HatchedPieces: 0, GridLines: > 0 };
        if (!mosaic.Visible || drawn.ChainPoints != 0 || !(jpsw ? grid : pieces))
        {
            GD.PrintErr(
                jpsw
                    ? "smoke: F3 under jpsw should draw the tile grid alone"
                    : "smoke: F3 under mosaic should draw tinted pieces, the sub-tiles of the tiles footprints cut "
                        + "among them, outlines, storage borders and portals, no chain for a unit standing and no grid"
            );
            return false;
        }
#else
        await Drawn();
#endif
        return true;
    }

    // Unit 0 walking: F3's view, still shown, draws its chain under the Mosaic, the leg it walks now from where it
    // stands, and still the grid alone under JPSW; then F1 draws its route, a walker's, under either search. Sent a
    // few tiles off, well inside the box round its goal (decision 447), its route is the box's: F3 outlines the box
    // and rings no portal. It's the box's and not the portals': the trip, a few tiles across water, has its cheapest
    // route within a few tiles of the goal, inside the box, so the box's search finds it and the portals' can't cost
    // less; and the chain of a box's route crosses no portal (the `ChainOf` query), so the view must ring none. Then
    // both again with answers delayed (`Delayed`). A release build has neither view: nothing to check.
    private async Task<bool> Chained(MessySimHost host, Position to)
    {
#if LOUM_NAMES
        var jpsw = Search() == "jpsw";
        var mosaic = GetNode<MosaicView>(Mosaic);
        var routes = GetNode<RoutesView>(Routes);
        await Drawn(); // the unit moved since the view asked its chain: it asks again, and draws
        var drawn = mosaic.Drawn;
        GD.Print($"smoke: F3 with unit 0 walking drew {drawn}");
        var at = host.Positions.Current(0);
        var apart = Math.Max(Math.Abs(at.X - to.X), Math.Abs(at.Y - to.Y)) / Space.PerTile;
        if (!jpsw && apart < MapStructure.BoxHalf - 2 && drawn is not { Boxes: 1, Crossings: 0 })
        {
            GD.PrintErr($"smoke: F3 should outline the box of a route {apart} tiles long, and ring no portal");
            return false;
        }
        var chained = drawn is { Tinted: > 0, Bars: > 0, ChainPoints: >= 2, LegPoints: >= 1 };
        var grid = drawn is { Tinted: 0, Bars: 0, ChainPoints: 0, Crossings: 0, Boxes: 0, GridLines: > 0 };
        if (drawn.LegPoints > drawn.ChainPoints || !(jpsw ? grid : chained))
        {
            GD.PrintErr(
                jpsw
                    ? "smoke: F3 under jpsw should still draw the tile grid alone"
                    : "smoke: F3 under mosaic should draw the walking unit's chain, the leg it walks now among it"
            );
            return false;
        }
        // Unit 0 is the selected unit and the only walker, so its route is drawn before the key too: what the key
        // itself changes is `All`, checked from off to on, and the count is of the draw after it.
        var before = routes.All;
        Press(Key.F1);
        await Drawn();
        var (walkers, waypoints) = routes.Drawn;
        GD.Print($"smoke: F1 drew {walkers} routes through {waypoints} waypoints");
        if (before || !routes.All || walkers < 1 || waypoints < walkers)
        {
            GD.PrintErr("smoke: F1 should draw every walker's route, unit 0's among them");
            return false;
        }
        return await Delayed(host, mosaic, routes, jpsw);
#else
        await Drawn();
        return true;
#endif
    }

#if LOUM_NAMES
    // Answers a frame late, as a sim on a worker thread gives them (decision 517's dev delay): unit 0 walking a tick a
    // frame, F1's view and F3's ask again each frame, and each draws what it last had while its answer waits, then the
    // answer: never nothing, and new answers taken. Ticked by the console's step, which the next frame runs before the
    // views, so no step between two frames lets an answer go before they read it.
    private async Task<bool> Delayed(MessySimHost host, MosaicView mosaic, RoutesView routes, bool jpsw)
    {
        const int Frames = 4;
        var (chains, routesTaken) = (mosaic.Taken, routes.Taken);
        var delayed = host.Session.DelayAnswers; // the run's own, `--delay-answers`
        host.Session.DelayAnswers = true;
        try
        {
            for (var frame = 0; frame < Frames; frame++)
            {
                _ = await host.StepCommand(1); // answered in the frame it runs, after its tick
                _ = await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                var drawn = mosaic.Drawn;
                var shown = jpsw ? drawn.GridLines > 0 : drawn is { Tinted: > 0, ChainPoints: >= 2 };
                if (!shown || routes.Drawn.Routes < 1)
                {
                    GD.PrintErr(
                        $"smoke: with answers delayed, F3 ({drawn}) and F1 ({routes.Drawn}) should keep drawing while they wait"
                    );
                    return false;
                }
            }
        }
        finally
        {
            host.Session.DelayAnswers = delayed;
        }
        GD.Print(
            $"smoke: with answers delayed, F3 took {mosaic.Taken - chains} chains and F1 {routes.Taken - routesTaken} routes in {Frames} frames"
        );
        if ((!jpsw && mosaic.Taken == chains) || routes.Taken == routesTaken)
        {
            GD.PrintErr("smoke: with answers delayed, F3 and F1 should still take their answers, a frame late");
            return false;
        }
        await Drawn(); // the last asks answered as they now come, at once
        return true;
    }
#endif

    // m5b's walk between two trunks (#132): a tile two map objects' footprints cut, the sub-tiles of its middle column
    // (or row) open between them, and the line along it clear of every shape two tiles either way (`Between`). Its
    // block painted grass, the cheapest, the straight line is the cheapest route; unit 0, sent to one end of it, is
    // sent on to the other. Under the Mosaic it threads between the trunks (decisions 454 and 460): its walk crosses
    // the segment between their points, through the cut tile, and comes within none of the shapes of the map's
    // objects, sampled every milli-tile along the route the session gives (#111), as the hierarchy lab samples its
    // routes, and where it stands each tick. Under `--search jpsw` (decision 433), which closes the cut tile whole, the
    // same order goes round it: it never stands on the tile, nor does its route cross the segment. A release build
    // has no route to ask: its ticks alone are sampled.
    private static bool Threaded(MessySimHost host)
    {
        var (map, positions) = (host.SimMap, host.Positions);
        if (Between(map, Body(host, 0)) is not { } found)
        {
            GD.PrintErr(
                "smoke: no tile two map objects cut with a clear line between them, to thread a unit through, on seed "
                    + $"{host.Seed}: if the maps were reseeded (a system renamed or moved, decision 62), re-pick "
                    + $"Smoke.Seed ({Seed}) for a seed whose map has one"
            );
            return false;
        }
        var (tile, upright, first, second) = found;
        var (start, goal) = Ends(tile, upright);
        var (one, other) = (map.Placed[first].At, map.Placed[second].At);
        GD.Print(
            $"smoke: tile {tile} cut by the map objects at {one} and {other}; unit 0 sent to {start}, then on to {goal}"
        );
        // Its block grass: two tiles either side of the line, three past each end.
        var (across, along) = upright ? (tile.X, tile.Y) : (tile.Y, tile.X);
        int low = Math.Max(0, across - 2),
            high = Math.Min(map.Size - 1, across + 2),
            before = Math.Max(0, along - 3),
            after = Math.Min(map.Size - 1, along + 3);
        host.Session.Send(
            upright
                ? SetTerrain.Of(BakedContent.Data, Terrains.Grass, low, before, high - low + 1, after - before + 1)
                : SetTerrain.Of(BakedContent.Data, Terrains.Grass, before, low, after - before + 1, high - low + 1)
        );
        host.StepNow(1);
        var unit = host.Session.Snapshot.IdOf(0);
        host.Session.Send(new MoveUnit(unit, start));
        if (!Stands(host, start, null))
            return false;
        host.Session.Send(new MoveUnit(unit, goal));
        if (!SetsOff(host, start))
        {
            GD.PrintErr($"smoke: the order on from {start} to {goal} was refused");
            return false;
        }
        var walked = new List<Position> { start };
#if LOUM_NAMES
        walked.AddRange(Route(host, 0)); // unit 0's, its next waypoint first
#endif
        var stood = new List<Position> { positions.Current(0) };
        if (!Stands(host, goal, stood))
            return false;
        var mosaic = host.Search == "mosaic";
        var through = stood
            .AsValueEnumerable()
            .Any(at => at.X / MessyMap.TileSize == tile.X && at.Y / MessyMap.TileSize == tile.Y);
        var crossed = false;
        for (var i = 1; i < walked.Count; i++)
            crossed |= Cross(walked[i - 1], walked[i], one, other);
        GD.Print(
            $"smoke: arrived at {goal} through {walked.Count - 1} stretches, {(through ? "through" : "round")} tile {tile}"
        );
        if (mosaic && (!through || (walked.Count > 1 && !crossed)))
        {
            GD.PrintErr($"smoke: under mosaic the unit should thread between the trunks, through tile {tile}");
            return false;
        }
        if (!mosaic && (through || crossed))
        {
            GD.PrintErr($"smoke: under jpsw the unit should go round tile {tile}, which it closes whole");
            return false;
        }
        return !mosaic || (Clear(map, walked, sampled: true) && Clear(map, stood, sampled: false));
    }

    // A right angle round a wall's corner, wrapped (decision 470). A block of grass 6 tiles wide and 7 tall that no map
    // object's footprint masks, its column 2 rock from row 0 to row 4: unit 0, sent from tile (1, 2) of the block to
    // (5, 5), walks down column 1 and along row 5 as its route goes, the wall between, which turns once, on tile
    // (1, 5)'s centre. Wrapped round the wall's last tile's corner, it bends a milli-tile off that corner each way
    // instead, on no tick on rock: no tick within 100 of the tile's centre the route turned at, and one within 70 of
    // the wall's corner, half a goblin's tick's walk and the milli-tile, where the turn at the centre kept every tick
    // about 500 off it; and in a dev build its route, as the debug view asks it, is that one bend, then the goal. A
    // block whose start no route reaches is let go for the next nearest the unit, a few at most.
    private static bool Turned(MessySimHost host)
    {
        var map = host.SimMap;
        var unit = host.Session.Snapshot.IdOf(0);
        var rock = map.Terrains.Place(Terrains.Rock);
        var tries = 0;
        foreach (var (left, top) in Blocks(map, host.Positions.Current(0)))
        {
            if (tries++ == 5)
                break;
            host.Session.Send(SetTerrain.Of(BakedContent.Data, Terrains.Grass, left, top, 6, 7));
            host.Session.Send(SetTerrain.Of(BakedContent.Data, Terrains.Rock, left + 2, top, 1, 5));
            host.StepNow(1);
            var start = MessyMap.Centre(left + 1, top + 2);
            var centre = MessyMap.Centre(left + 1, top + 5);
            var corner = new Position((left + 2) * MessyMap.TileSize, (top + 5) * MessyMap.TileSize);
            var goal = MessyMap.Centre(left + 5, top + 5);
            host.Session.Send(new MoveUnit(unit, start));
            if (host.Positions.Current(0) != start && !SetsOff(host, host.Positions.Current(0)))
                continue; // no route there from where it stands
            if (!Stands(host, start, null))
                return false;
            host.Session.Send(new MoveUnit(unit, goal));
            if (!SetsOff(host, start))
            {
                GD.PrintErr($"smoke: the order on from {start} to {goal}, round the wall, was refused");
                return false;
            }
            var radius = Body(host, 0);
#if LOUM_NAMES
            var route = Route(host, 0); // unit 0's waypoints from its next on
            Position[] wrapped = [corner with { X = corner.X - 1, Y = corner.Y + 1 }, goal];
            GD.Print($"smoke: round the wall through {string.Join(", ", route)}");
            if (radius == 0 ? !route.AsValueEnumerable().SequenceEqual(wrapped) : !Arced(route, goal, corner, radius))
            {
                GD.PrintErr(
                    $"smoke: the route round the wall should bend once a milli-tile off its corner {corner}, or for a body round an arc of its radius, {radius}"
                );
                return false;
            }
#endif
            var stood = new List<Position>();
            if (!Stands(host, goal, stood))
                return false;
            if (stood.AsValueEnumerable().Any(at => map.At(at.X / MessyMap.TileSize, at.Y / MessyMap.TileSize) == rock))
            {
                GD.PrintErr("smoke: the walk round the wall stood on its rock");
                return false;
            }
            var fromCentre = stood.AsValueEnumerable().Min(at => Apart(at, centre));
            var fromCorner = stood.AsValueEnumerable().Min(at => Apart(at, corner));
            var fromWall = stood.AsValueEnumerable().Min(at => OffTerrain(map, at, rock));
            GD.Print(
                $"smoke: arrived at {goal} round the wall, {fromCorner:F0} milli-tiles off its corner at the nearest, {fromCentre:F0} off the tile's centre the route turned at"
            );
            if (fromCentre < 100 || fromCorner > (radius * 1.25) + 70 || fromWall < radius - 1)
            {
                GD.PrintErr(
                    $"smoke: the walk should hug the wall's corner {corner}, its radius {radius} off it, not turn at {centre}"
                );
                return false;
            }
            return true;
        }
        GD.PrintErr($"smoke: no block of grass round a wall that a route leads to, in {tries} tries");
        return false;
    }

    // The second of decision 470's agreed cases: water in the middle of a 3 by 3 grid, walked round from its top tile to
    // its bottom one. A block of grass 6 tiles wide and 7 tall that no map object's footprint masks, water on tile
    // (2, 3): unit 0, sent from tile (2, 2) to (2, 4), hugs the water's side, the left or the right as the search's own
    // tie picks, bending a milli-tile off its two corners there, on no tick on water, and walking down its side a
    // milli-tile off it, where the route went out to the corner tiles' centres, half a tile off; in a dev build its
    // route, as the debug view asks it, is those two bends, then the goal. A block whose start no route reaches is let
    // go for the next nearest the unit, a few at most.
    private static bool Hugged(MessySimHost host)
    {
        var map = host.SimMap;
        var unit = host.Session.Snapshot.IdOf(0);
        var water = map.Terrains.Place(Terrains.Water);
        var tries = 0;
        foreach (var (left, top) in Blocks(map, host.Positions.Current(0)))
        {
            if (tries++ == 5)
                break;
            host.Session.Send(SetTerrain.Of(BakedContent.Data, Terrains.Grass, left, top, 6, 7));
            host.Session.Send(SetTerrain.Of(BakedContent.Data, Terrains.Water, left + 2, top + 3, 1, 1));
            host.StepNow(1);
            var start = MessyMap.Centre(left + 2, top + 2);
            var goal = MessyMap.Centre(left + 2, top + 4);
            int westX = ((left + 2) * MessyMap.TileSize) - 1,
                eastX = ((left + 3) * MessyMap.TileSize) + 1,
                topY = ((top + 3) * MessyMap.TileSize) - 1,
                bottomY = ((top + 4) * MessyMap.TileSize) + 1;
            host.Session.Send(new MoveUnit(unit, start));
            if (host.Positions.Current(0) != start && !SetsOff(host, host.Positions.Current(0)))
                continue; // no route there from where it stands
            if (!Stands(host, start, null))
                return false;
            host.Session.Send(new MoveUnit(unit, goal));
            if (!SetsOff(host, start))
            {
                GD.PrintErr($"smoke: the order on from {start} to {goal}, round the water, was refused");
                return false;
            }
            var radius = Body(host, 0);
#if LOUM_NAMES
            var route = Route(host, 0); // unit 0's waypoints from its next on
            GD.Print($"smoke: round the water through {string.Join(", ", route)}");
            var side = route.Count > 0 && route[0].X > goal.X ? eastX : westX;
            Position[] hugging = [new(side, topY), new(side, bottomY), goal];
            var east = side == eastX;
            Position topCorner = new(east ? eastX - 1 : westX + 1, topY + 1),
                bottomCorner = new(east ? eastX - 1 : westX + 1, bottomY - 1);
            var hugged =
                radius == 0
                    ? route.AsValueEnumerable().SequenceEqual(hugging)
                    : route.Count > 2
                        && route[^1] == goal
                        && route[..^1]
                            .AsValueEnumerable()
                            .All(at => Near(at, topCorner, radius) || Near(at, bottomCorner, radius));
            if (!hugged)
            {
                GD.PrintErr(
                    $"smoke: the route round the water should bend a milli-tile off its two corners on one side, or for a body round arcs of its radius, {radius}"
                );
                return false;
            }
#endif
            var stood = new List<Position>();
            if (!Stands(host, goal, stood))
                return false;
            if (
                stood.AsValueEnumerable().Any(at => map.At(at.X / MessyMap.TileSize, at.Y / MessyMap.TileSize) == water)
            )
            {
                GD.PrintErr("smoke: the walk round the water stood on it");
                return false;
            }
            // Its side, a milli-tile off: ticks there along x = westX or eastX, within the water's rows; for a body, its
            // radius off and a little more (decision 474), every tick the radius off.
            var alongside = stood
                .AsValueEnumerable()
                .Count(at => Alongside(at.X, westX, eastX, radius) && at.Y > topY && at.Y < bottomY);
            var fromWater = stood.AsValueEnumerable().Min(at => OffTerrain(map, at, water));
            GD.Print($"smoke: arrived at {goal} round the water, {alongside} ticks hugging its side");
            if (alongside == 0 || fromWater < radius - 1)
            {
                GD.PrintErr(
                    $"smoke: the walk round the water should hug its side, a milli-tile off it, or its radius, {radius}"
                );
                return false;
            }
            return true;
        }
        GD.PrintErr($"smoke: no block of grass round water that a route leads to, in {tries} tries");
        return false;
    }

    // How far apart two points are, in milli-tiles.
    private static double Apart(Position a, Position b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    // True when `route`, to `goal`, rounds `corner` on an arc of `radius` (decisions 470 and 474): it ends on the goal,
    // and every point before it lies the radius off the corner, and less than a quarter more.
    private static bool Arced(List<Position> route, Position goal, Position corner, int radius) =>
        route.Count > 1 && route[^1] == goal && route[..^1].AsValueEnumerable().All(at => Near(at, corner, radius));

    // True when `at` lies `radius` off `corner`, and less than a quarter more, a milli-tile's rounding aside.
    private static bool Near(Position at, Position corner, int radius) =>
        Apart(at, corner) >= radius - 1 && Apart(at, corner) <= (radius * 1.25) + 2;

    // True when `x` is a milli-tile off a side at `westX` or `eastX`, those a milli-tile past the water's edges; for a
    // body, its radius off the edge and less than a quarter more.
    private static bool Alongside(int x, int westX, int eastX, int radius) =>
        radius == 0
            ? x == westX || x == eastX
            : (x <= westX + 1 - radius && x >= westX + 1 - (radius * 1.25) - 2)
                || (x >= eastX - 1 + radius && x <= eastX - 1 + (radius * 1.25) + 2);

    // How far `at` lies from the nearest tile of `terrain` among the three by three round its own, in milli-tiles.
    private static double OffTerrain(MessyMap map, Position at, int terrain)
    {
        var nearest = double.MaxValue;
        int column = at.X / MessyMap.TileSize,
            row = at.Y / MessyMap.TileSize;
        for (var y = Math.Max(0, row - 1); y <= Math.Min(map.Size - 1, row + 1); y++)
        {
            for (var x = Math.Max(0, column - 1); x <= Math.Min(map.Size - 1, column + 1); x++)
            {
                if (map.At(x, y) != terrain)
                    continue;
                double across = Math.Max(
                        Math.Max((x * MessyMap.TileSize) - at.X, 0),
                        at.X - ((x + 1) * MessyMap.TileSize)
                    ),
                    down = Math.Max(Math.Max((y * MessyMap.TileSize) - at.Y, 0), at.Y - ((y + 1) * MessyMap.TileSize));
                nearest = Math.Min(nearest, Math.Sqrt((across * across) + (down * down)));
            }
        }
        return nearest;
    }

    // A walker the sim turns round with no stand, eased onto the corner (#181). A block of grass 6 tiles wide and 7
    // tall that no map object's footprint masks: unit 0 sent from tile (0, 3) of the block toward (5, 3), a tick a
    // frame, then, once it walks at the sim's pace well past its ease in, back to (0, 3), behind it. The sim walks its
    // step out and turns at once, no tick standing; the drawn unit's distance to that corner, in the sim's tiles, falls
    // to within a quarter of the sim's step of it and rises again, never the other way, and the two frames either
    // side of its nearest move it less than one and a half of the sim's steps together, where a unit walked through
    // the corner at the sim's pace would move two. A frame a tick, where the frames fall against the corner is the
    // paused clock's, so the bounds hold at any phase: at the ease of 2, 0.1 steps off at most, and 1.3 steps.
    // A block whose start no route reaches is let go for the next nearest, a few at most.
    private async Task<bool> TurnedRound(MessySimHost host, UnitsView units, Isometric projection)
    {
        if (units.Ease != UnitsView.DefaultEase)
        {
            GD.PrintErr(
                $"smoke: the turnaround's bounds are the default ease's, {UnitsView.DefaultEase} ticks, not {units.Ease}"
            );
            return false;
        }
        var map = host.SimMap;
        var unit = host.Session.Snapshot.IdOf(0);
        var tries = 0;
        foreach (var (left, top) in Blocks(map, host.Positions.Current(0)))
        {
            if (tries == 5)
                break;
            tries++;
            host.Session.Send(SetTerrain.Of(BakedContent.Data, Terrains.Grass, left, top, 6, 7));
            host.StepNow(1);
            var (start, goal) = (MessyMap.Centre(left, top + 3), MessyMap.Centre(left + 5, top + 3));
            host.Session.Send(new MoveUnit(unit, start));
            if (host.Positions.Current(0) != start && !SetsOff(host, host.Positions.Current(0)))
                continue; // no route there from where it stands
            if (!Stands(host, start, null))
                return false;
            host.Session.Send(new MoveUnit(unit, goal));
            if (!SetsOff(host, start))
            {
                GD.PrintErr($"smoke: the order on from {start} to {goal}, across grass, was refused");
                return false;
            }
            var walked = 0; // ticks since it set off: its ease in is over in a few
            for (
                var tick = 0;
                tick < MostTicks && (walked < 12 || host.Positions.Current(0).X - start.X < 1_500);
                tick++
            )
            {
                host.StepNow(1);
                _ = await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                walked += host.Positions.Current(0) != start ? 1 : 0;
            }
            if (host.Positions.Current(0).X - start.X < 1_500)
            {
                GD.PrintErr($"smoke: sent from {start} to {goal}, unit 0 stays short at {host.Positions.Current(0)}");
                return false;
            }
            host.Session.Send(new MoveUnit(unit, start));
            var (sim, drawn) = (new List<Position> { host.Positions.Current(0) }, new List<(double X, double Y)>());
            for (var tick = 0; tick < 40; tick++)
            {
                host.StepNow(1);
                _ = await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                sim.Add(host.Positions.Current(0));
                var at = units.At(0);
                drawn.Add(projection.ScreenToTiles(at.X, at.Y));
            }
            return EasedRound(sim, drawn);
        }
        GD.PrintErr($"smoke: no block of grass that a route leads to, in {tries} tries");
        return false;
    }

    // TurnedRound's verdict on a walker's positions from its order behind it on, `sim`, a tick each, and where it was
    // drawn each frame after, `drawn`, a tick a frame.
    private static bool EasedRound(List<Position> sim, List<(double X, double Y)> drawn)
    {
        const double Noise = 1e-4; // tiles: above a float pixel's rounding far from the origin, below a frame's step
        var corner = -1;
        for (var i = 1; i < sim.Count - 1 && corner < 0; i++)
        {
            var (inX, inY) = ((long)sim[i].X - sim[i - 1].X, (long)sim[i].Y - sim[i - 1].Y);
            var (outX, outY) = ((long)sim[i + 1].X - sim[i].X, (long)sim[i + 1].Y - sim[i].Y);
            if ((inX, inY) != (0, 0) && (outX, outY) != (0, 0) && (inX * outX) + (inY * outY) <= 0)
                corner = i;
        }
        if (corner < 0)
        {
            GD.PrintErr(
                $"smoke: the walk sent back behind itself never turned with no stand: {sim.AsValueEnumerable().JoinToString(", ")}"
            );
            return false;
        }
        var (cx, cy) = (Space.Tiles(sim[corner].X), Space.Tiles(sim[corner].Y));
        var step = Distance((Space.Tiles(sim[corner - 1].X), Space.Tiles(sim[corner - 1].Y)), (cx, cy));
        var away = new double[drawn.Count];
        for (var frame = 0; frame < drawn.Count; frame++)
            away[frame] = Distance(drawn[frame], (cx, cy));
        var nearest = Array.IndexOf(away, away.AsValueEnumerable().Min());
        for (var frame = 1; frame < drawn.Count; frame++)
        {
            if (frame <= nearest ? away[frame] > away[frame - 1] + Noise : away[frame] < away[frame - 1] - Noise)
            {
                GD.PrintErr(
                    $"smoke: drawn {away[frame - 1]:F4} then {away[frame]:F4} tiles off the corner at {sim[corner]}, its nearest at frame {nearest}"
                );
                return false;
            }
        }
        var around =
            nearest > 0 && nearest + 1 < drawn.Count
                ? Distance(drawn[nearest - 1], drawn[nearest]) + Distance(drawn[nearest], drawn[nearest + 1])
                : double.PositiveInfinity;
        GD.Print(
            $"smoke: turned round at {sim[corner]} with no stand, drawn {away[nearest]:F4} tiles off it at the nearest, moving {around:F4} in the frames either side, the sim's step {step:F4}"
        );
        // 1.5 steps holds at the default ease, 2, at any phase (1.3 at most); a shorter ease turns quicker, up to 1.8
        // steps at an ease of 1, so TurnedRound runs only at the default.
        if (away[nearest] > step / 4 || around > 1.5 * step)
        {
            GD.PrintErr(
                "smoke: the walker turned round should be drawn easing onto the corner and off it, slowing there"
            );
            return false;
        }
        return true;
    }

    // A walker round a cut turn, drawn along a curve (#187). Turned's block and wall: unit 0 sent from tile (1, 2) of
    // the block round the wall to (5, 5), its cut turn bending 45° at most at each joint, ten frames a tick from its
    // order on until it's drawn at rest on its goal. Its drawn path, on screen, turns by at most 20° from one frame's
    // move to the next, and by a third at most of the most the sim's positions turn from a tick to the next (frames
    // that move it under a tenth of a pixel, easing at rest, left out): drawn linearly, a joint's whole bend came in
    // one frame, the sim's own. The projection widens a turn: the cut's 45° turn some 60° on screen, which the curve
    // spreads over the frames of its tick or so, 12° at most (measured). A block whose start no route reaches is let
    // go for the next nearest, a few at most.
    private async Task<bool> Curved(MessySimHost host, UnitsView units)
    {
        const int FramesPerTick = 10;
        const double MostTurn = 20; // degrees
        var map = host.SimMap;
        var unit = host.Session.Snapshot.IdOf(0);
        var tries = 0;
        foreach (var (left, top) in Blocks(map, host.Positions.Current(0)))
        {
            if (tries++ == 5)
                break;
            host.Session.Send(SetTerrain.Of(BakedContent.Data, Terrains.Grass, left, top, 6, 7));
            host.Session.Send(SetTerrain.Of(BakedContent.Data, Terrains.Rock, left + 2, top, 1, 5));
            host.StepNow(1);
            var (start, goal) = (MessyMap.Centre(left + 1, top + 2), MessyMap.Centre(left + 5, top + 5));
            host.Session.Send(new MoveUnit(unit, start));
            if (host.Positions.Current(0) != start && !SetsOff(host, host.Positions.Current(0)))
                continue; // no route there from where it stands
            if (!Stands(host, start, null))
                return false;
            host.StepNow(1 + (int)UnitsView.MostEase); // its drawn unit at rest on the start
            _ = await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            host.Session.Send(new MoveUnit(unit, goal));
            var (sim, drawn) = (new List<Vector2>(), new List<Vector2>());
            try
            {
                var rested = 0; // ticks the sim has stood on the goal, its drawn unit easing onto it
                for (var tick = 0; tick < MostTicks && rested <= UnitsView.MostEase + 1; tick++)
                {
                    host.StepNow(1);
                    var at = host.Positions.Current(0);
                    rested = at == goal ? rested + 1 : 0;
                    sim.Add(new Vector2(at.X - at.Y, (at.X + at.Y) / 2f)); // on screen, to scale
                    for (var frame = 0; frame < FramesPerTick; frame++)
                    {
                        units.Phase = (double)frame / FramesPerTick;
                        _ = await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                        drawn.Add(units.At(0));
                    }
                }
            }
            finally
            {
                units.Phase = null;
            }
            if (host.Positions.Current(0) != goal)
            {
                GD.PrintErr($"smoke: sent round the wall to {goal}, unit 0 stays at {host.Positions.Current(0)}");
                return false;
            }
            var (curve, polyline) = (MostTurned(drawn, 0.1f), MostTurned(sim, 1));
            GD.Print(
                $"smoke: round the wall to {goal}, {FramesPerTick} frames a tick: drawn turning {curve:F2}° at most from a frame to the next, the sim's positions {polyline:F2}° from a tick to the next"
            );
            if (curve > MostTurn || curve > polyline / 3)
            {
                GD.PrintErr(
                    $"smoke: the walk round a cut turn should be drawn along a curve, turning {MostTurn}° at most a frame, a third of the sim's turn"
                );
                return false;
            }
            return true;
        }
        GD.PrintErr($"smoke: no block of grass round a wall that a route leads to, in {tries} tries");
        return false;
    }

    // The most a path through `points` turns from one move to the next, in degrees, moves shorter than `least` left
    // out, and the turn across them with them.
    private static double MostTurned(List<Vector2> points, float least)
    {
        var (most, before) = (0.0, (Vector2?)null);
        for (var i = 1; i < points.Count; i++)
        {
            var move = points[i] - points[i - 1];
            if (move.Length() < least)
            {
                before = null;
                continue;
            }
            if (before is { } previous)
                most = Math.Max(most, Mathf.RadToDeg(Math.Abs(previous.AngleTo(move))));
            before = move;
        }
        return most;
    }

    // How far apart two points are, in tiles.
    private static double Distance((double X, double Y) a, (double X, double Y) b) =>
        Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    // The first tiles of the blocks of 6 by 7 tiles no map object's footprint masks, a tile in from the map's edge,
    // nearest `near` first: plain tiles under either search, each turn of a route through them a tile's centre.
    private static (int Left, int Top)[] Blocks(MessyMap map, Position near)
    {
        var size = map.Size;
        var blocks = new List<(int Left, int Top, long Apart)>();
        for (var top = 1; top + 8 < size; top++)
        {
            for (var left = 1; left + 7 < size; left++)
            {
                var free = true;
                for (var ty = top; ty < top + 7 && free; ty++)
                {
                    for (var tx = left; tx < left + 6 && free; tx++)
                        free = map.Mask(tx, ty) == 0;
                }
                if (!free)
                    continue;
                long dx = ((left + 1) * MessyMap.TileSize) - near.X,
                    dy = ((top + 2) * MessyMap.TileSize) - near.Y;
                blocks.Add((left, top, (dx * dx) + (dy * dy)));
            }
        }
        return blocks
            .AsValueEnumerable()
            .OrderBy(static b => b.Apart)
            .ThenBy(static b => b.Top)
            .ThenBy(static b => b.Left)
            .Select(static b => (b.Left, b.Top))
            .ToArray();
    }

    // Steps until unit 0 stands on `to`, each tick's position into `stood` when there's one: false, saying so, when
    // it doesn't within the bound.
    private static bool Stands(MessySimHost host, Position to, List<Position>? stood)
    {
        for (var tick = 1; tick <= MostTicks; tick++)
        {
            if (host.Positions.Current(0) == to)
                return true;
            host.StepNow(1);
            stood?.Add(host.Positions.Current(0));
        }
        GD.PrintErr($"smoke: still at {host.Positions.Current(0)}, {MostTicks} ticks after it was sent to {to}");
        return false;
    }

    // True when no map object's shape covers a point of `points`: each point, or with `sampled` every milli-tile of
    // the line through them, one point a milli-tile along the longer axis of each stretch.
    private static bool Clear(MessyMap map, List<Position> points, bool sampled)
    {
        for (var i = sampled ? 1 : 0; i < points.Count; i++)
        {
            var (from, to) = sampled ? (points[i - 1], points[i]) : (points[i], points[i]);
            long dx = to.X - from.X,
                dy = to.Y - from.Y;
            var steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
            for (var step = 0L; step <= steps; step++)
            {
                var at =
                    steps == 0
                        ? from
                        : new Position((int)(from.X + (dx * step / steps)), (int)(from.Y + (dy * step / steps)));
                if (CoveredBy(map, at) is { } placed)
                {
                    GD.PrintErr($"smoke: the walk comes to {at}, which the map object at {placed} covers");
                    return false;
                }
            }
        }
        return true;
    }

    // The point of the map object whose shapes cover `at`, or come within `radius` of it, a body's (decision 474), of
    // those standing within two tiles of it; null for none.
    private static Position? CoveredBy(MessyMap map, Position at, int radius = 0)
    {
        const int Near = 2 * MessyMap.TileSize;
        foreach (var placed in map.Placed)
        {
            if (Math.Abs(placed.At.X - at.X) > Near || Math.Abs(placed.At.Y - at.Y) > Near)
                continue;
            if (map.Objects.Shapes(placed.Entry) is not { } shapes)
                continue;
            if (Loum.Values.Footprints.Near(shapes, (placed.At.X, placed.At.Y), (at.X, at.Y), radius))
                return placed.At;
        }
        return null;
    }

    // True when the stretch from `a` to `b` crosses the segment from `c` to `d`, each strictly between its ends.
    private static bool Cross(Position a, Position b, Position c, Position d)
    {
        static long Side(Position p, Position q, Position r) =>
            ((long)(q.X - p.X) * (r.Y - p.Y)) - ((long)(q.Y - p.Y) * (r.X - p.X));
        return Math.Sign(Side(a, b, c)) * Math.Sign(Side(a, b, d)) < 0
            && Math.Sign(Side(c, d, a)) * Math.Sign(Side(c, d, b)) < 0;
    }

    // The line between two trunks the unit threads along, `Threaded`'s: the first tile, row by row, a map object's
    // footprint cuts, with a way along y (`upright`) or else along x through its centre such that the sub-tiles of
    // its middle column (row), the one or two the line runs through, are open; two map objects cut the tile, one on
    // each side of the line, the segment between their points crossing the line on the tile; the tiles two before it
    // and two after along the line, where the walk starts and ends, are on the map, cut by none; and no shape covers
    // a point of the line from one end to the other, nor of the lines two milli-tiles either side, nor comes within
    // `radius` of one, unit 0's body's (decision 474). The two objects are by their place in the map's placed objects.
    // Null when there's none.
    private static ((int X, int Y) Tile, bool Upright, int First, int Second)? Between(MessyMap map, int radius)
    {
        for (var y = 0; y < map.Size; y++)
        {
            for (var x = 0; x < map.Size; x++)
            {
                if (map.Mask(x, y) == 0)
                    continue;
                foreach (var upright in (ReadOnlySpan<bool>)[true, false])
                {
                    if (Pair(map, (x, y), upright, radius) is { } pair)
                        return ((x, y), upright, pair.First, pair.Second);
                }
            }
        }
        return null;
    }

    // The two objects of `Between` for `tile` and the way along y or x; null when the tile isn't one.
    private static (int First, int Second)? Pair(MessyMap map, (int X, int Y) tile, bool upright, int radius)
    {
        var n = map.SubTiles;
        var mask = map.Mask(tile.X, tile.Y);
        for (var middle = (n - 1) / 2; middle <= n / 2; middle++)
        {
            for (var sub = 0; sub < n; sub++)
            {
                var (sx, sy) = upright ? (middle, sub) : (sub, middle);
                if ((mask & TileMasks.Bit(n, sx, sy)) != 0)
                    return null;
            }
        }
        var (across, along) = upright ? (tile.X, tile.Y) : (tile.Y, tile.X);
        if (along < 2 || along + 2 >= map.Size)
            return null;
        var (start, goal) = Ends(tile, upright);
        foreach (var end in (ReadOnlySpan<Position>)[start, goal])
        {
            if (map.Mask(end.X / MessyMap.TileSize, end.Y / MessyMap.TileSize) != 0)
                return null;
        }
        var line = (across * MessyMap.TileSize) + (MessyMap.TileSize / 2);
        int first = -1,
            second = -1;
        for (var i = 0; i < map.Placed.Length && (first < 0 || second < 0); i++)
        {
            var (at, entry) = map.Placed[i];
            if (
                map.Objects.Shapes(entry) is not { } shapes
                || !Cuts(Loum.Values.Footprints.Of(n, shapes, (at.X, at.Y)), tile)
            )
            {
                continue;
            }
            var side = upright ? at.X : at.Y;
            if (side < line && first < 0)
                first = i;
            else if (side > line && second < 0)
                second = i;
        }
        if (first < 0 || second < 0)
            return null;
        var (one, other) = (map.Placed[first].At, map.Placed[second].At);
        var (oneAcross, oneAlong, otherAcross, otherAlong) = upright
            ? (one.X, one.Y, other.X, other.Y)
            : (one.Y, one.X, other.Y, other.X);
        // Where the segment between them meets the line, along it: on the tile.
        var met = oneAlong + ((long)(line - oneAcross) * (otherAlong - oneAlong) / (otherAcross - oneAcross));
        if (met < along * MessyMap.TileSize || met >= (along + 1) * MessyMap.TileSize)
            return null;
        for (var offset = -2; offset <= 2; offset += 2)
        {
            var points = new List<Position>
            {
                upright ? start with { X = start.X + offset } : start with { Y = start.Y + offset },
                upright ? goal with { X = goal.X + offset } : goal with { Y = goal.Y + offset },
            };
            for (var step = 0; step <= 4 * MessyMap.TileSize; step++)
            {
                var at = upright
                    ? new Position(points[0].X, points[0].Y + step)
                    : new Position(points[0].X + step, points[0].Y);
                if (CoveredBy(map, at, radius) is not null)
                    return null;
            }
        }
        return (first, second);
    }

    // True when `footprint` blocks a sub-tile of `tile`.
    private static bool Cuts(Footprint? footprint, (int X, int Y) tile) =>
        footprint is not null && footprint.Masks[tile.X - footprint.From.X, tile.Y - footprint.From.Y] != 0;

    // The ends of the line through `tile`'s centre along y (`upright`) or x: the centres of the tiles two before it
    // and two after.
    private static (Position Start, Position Goal) Ends((int X, int Y) tile, bool upright) =>
        upright
            ? (MessyMap.Centre(tile.X, tile.Y - 2), MessyMap.Centre(tile.X, tile.Y + 2))
            : (MessyMap.Centre(tile.X - 2, tile.Y), MessyMap.Centre(tile.X + 2, tile.Y));

    // The map edited in play (decision 432), unit 0 standing where it arrived. A band of grass across the map through
    // its row joins both sides, but for the tiles under a footprint, which stay closed whatever their terrain
    // (decision 437); a wall of rock top to bottom, 8 tiles or so from it, but for one tile of the band no footprint
    // stands on or beside, leaves one way across. Sent to a tile of the band 4 columns past the wall, it sets off
    // through the gap; the gap walled while it walks, it stops before the wall, and an order across is then
    // refused: it stands on. The map view shows the wall, and F3 follows the edit.
    private async Task<bool> Sealed(MessySimHost host, UnitsView units, MapView mapView, Camera2D camera, int walk)
    {
        const int Still = 20;
        var (map, positions, data) = (host.SimMap, host.Positions, BakedContent.Data);
        var from = positions.Current(0);
        var (ux, uy) = (from.X / MessyMap.TileSize, from.Y / MessyMap.TileSize);
        int top = Math.Max(0, uy - 2),
            bottom = Math.Min(map.Size, uy + 3);
        host.Session.Send(SetTerrain.Of(data, Terrains.Grass, 0, top, map.Size, bottom - top));
        host.StepNow(1);
        if (Gap(map, walk, ux, top, bottom) is not var (wall, gap, beyond, row))
        {
            GD.PrintErr($"smoke: no column near tile ({ux}, {uy}) for a wall with a gap no footprint closes");
            return false;
        }
        var east = wall > ux;
        if (gap > 0)
            host.Session.Send(SetTerrain.Of(data, Terrains.Rock, wall, 0, 1, gap));
        if (gap + 1 < map.Size)
            host.Session.Send(SetTerrain.Of(data, Terrains.Rock, wall, gap + 1, 1, map.Size - gap - 1));
        host.StepNow(1);
        await Settled();
        var walled = true;
        for (var y = 0; y < map.Size; y++)
            walled &= map.Cost(walk, wall, y) != 0 == (y == gap);
        if (!walled)
        {
            GD.PrintErr($"smoke: the wall at column {wall} isn't closed but for its gap on row {gap}");
            return false;
        }
        if (
            !mapView.Shows(wall, gap, map.At(wall, gap))
            || !mapView.Shows(wall, 0, map.At(wall, 0))
            || !mapView.Shows(wall, map.Size - 1, map.At(wall, map.Size - 1))
            || !mapView.Shows(0, uy, map.At(0, uy))
        )
        {
            GD.PrintErr("smoke: the map view doesn't show the edited tiles' terrains");
            return false;
        }
        if (!Asked(host, mapView, GetNode<ObjectsView>(Objects)))
            return false;
        GD.Print(
            $"smoke: a wall at column {wall}, its gap on row {gap}; unit 0 sent through it to tile ({beyond}, {row})"
        );
        var to = MessyMap.Centre(beyond, row);
        var point = mapView
            .Projection.TilesToScreen((to.X + 0.5) / Space.PerTile, (to.Y + 0.5) / Space.PerTile)
            .ToVector2();
        if (!View(camera, point, new Vector2(-0.27f, 0.19f), 0.47f) || !Click(units, MouseButton.Right, point))
            return false;
        if (!SetsOff(host, from))
        {
            GD.PrintErr("smoke: an order through the gap wasn't taken");
            return false;
        }
        host.Session.Send(SetTerrain.Of(data, Terrains.Rock, wall, gap, 1, 1));
        var (last, stood) = (positions.Current(0), 0);
        for (var tick = 1; tick <= MostTicks && stood < Still; tick++)
        {
            host.StepNow(1);
            var at = positions.Current(0);
            var x = at.X / MessyMap.TileSize;
            if (map.Cost(walk, x, at.Y / MessyMap.TileSize) == 0 || (east ? x >= wall : x <= wall))
            {
                GD.PrintErr($"smoke: at {at} after the gap was walled, on a closed tile or past the wall");
                return false;
            }
            stood = at == last ? stood + 1 : 0;
            last = at;
        }
        if (stood < Still)
        {
            GD.PrintErr($"smoke: still walking at {last}, {MostTicks} ticks after the gap was walled");
            return false;
        }
        GD.Print($"smoke: the gap walled, it stopped at {last}");
        if (!View(camera, point, new Vector2(-0.27f, 0.19f), 0.47f) || !Click(units, MouseButton.Right, point))
            return false;
        if (SetsOff(host, last))
        {
            GD.PrintErr("smoke: an order across the wall was taken, though no route leads there");
            return false;
        }
        GD.Print("smoke: an order across the wall is refused");
        await Drawn();
        return Followed(map, walk, GetNode<MosaicView>(Mosaic));
    }

    // Where the wall goes: a column 8 to 14 tiles from column `ux`, on the side with room for it and 4 columns more,
    // with a row of the band, `top` to before `bottom`, where its tile and the two beside it are crossed, no
    // footprint closing the gap or its mouths; and a tile of the band 4 columns past it that's crossed, to send the
    // unit to. Null when there's none.
    private static (int Wall, int Gap, int Beyond, int Row)? Gap(MessyMap map, int walk, int ux, int top, int bottom)
    {
        const int Reach = 8;
        const int Further = 6;
        const int Past = 4;
        var side = ux + Reach + Further + Past < map.Size ? 1 : -1;
        for (var away = Reach; away <= Reach + Further; away++)
        {
            int wall = ux + (side * away),
                beyond = wall + (side * Past);
            if (wall < 1 || beyond < 0 || wall + 1 >= map.Size || beyond >= map.Size)
                return null;
            for (var gap = top; gap < bottom; gap++)
            {
                var open =
                    map.Cost(walk, wall - 1, gap) != 0
                    && map.Cost(walk, wall, gap) != 0
                    && map.Cost(walk, wall + 1, gap) != 0;
                for (var row = top; open && row < bottom; row++)
                {
                    if (map.Cost(walk, beyond, row) != 0)
                        return (wall, gap, beyond, row);
                }
            }
        }
        return null;
    }

    // F3's view, still shown, follows the edits (decisions 432 and 434): under the Mosaic it tints every tile a walker
    // crosses on the map as it now is, the wall's none of them, and hatches the pieces the selected unit can't
    // reach, those beyond the wall among them; under JPSW it still draws the grid alone. A release build has no
    // such view: nothing to check.
    private static bool Followed(MessyMap map, int walk, MosaicView mosaic)
    {
#if LOUM_NAMES
        var crossed = 0;
        for (var y = 0; y < map.Size; y++)
        {
            for (var x = 0; x < map.Size; x++)
                crossed += map.Cost(walk, x, y) != 0 ? 1 : 0;
        }
        var drawn = mosaic.Drawn;
        GD.Print($"smoke: F3 after the edits drew {drawn}, {crossed} tiles a walker crosses");
        var followed =
            Search() == "jpsw"
                ? drawn is { Tinted: 0, Bars: 0, HatchedPieces: 0, GridLines: > 0 }
                : drawn is { Bars: > 0, HatchedPieces: > 0, GridLines: 0 } && drawn.Tinted == crossed;
        if (!followed)
        {
            GD.PrintErr("smoke: F3 should show the map as the edits left it, the pieces beyond the wall hatched");
            return false;
        }
#else
        _ = (map, walk, mosaic);
#endif
        return true;
    }

#if LOUM_NAMES
    // The word after `--search` on the command line, the Mosaic's when there's none: what the run was started with,
    // read here too so the host's own reading is checked.
    private static string Search()
    {
        var args = OS.GetCmdlineUserArgs();
        var at = args.AsSpan().IndexOf("--search");
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : "mosaic";
    }

    // Pushes a press of `key` and its release to the viewport, as Godot's input would.
    private void Press(Key key)
    {
        foreach (var pressed in new[] { true, false })
            GetViewport().PushInput(new InputEventKey { Keycode = key, Pressed = pressed });
    }
#endif

    // Decision 517, amended (#383): the map's queries answer the sim's own map, and what the views drew is what they
    // answer: every tile's terrain on the map view, every object's scene, and each tile's mask the facts' footprints of
    // the objects give, as the sim masks its map. Asked as a view asks, answered at once or by a step of no tick.
    private static bool Asked(MessySimHost host, MapView view, ObjectsView objects)
    {
        var (tilesAsked, placedAsked) = (host.Session.TilesOf(), host.Session.PlacedOf());
        if (!tilesAsked.Ready || !placedAsked.Ready)
            host.StepNow(0); // `--delay-answers`: the step answers them, as the next frame's would
        if (!tilesAsked.TryGet(out var tiles) || !placedAsked.TryGet(out var placed))
        {
            GD.PrintErr("smoke: TilesOf and PlacedOf weren't answered by the step after they were asked");
            return false;
        }
        var (facts, map) = (host.Map, host.SimMap);
        if (facts.Width != map.Size || facts.Height != map.Size || tiles.Length != map.Size * map.Size)
        {
            GD.PrintErr(
                $"smoke: the map's facts say {facts.Width}×{facts.Height} and TilesOf {tiles.Length} tiles, the sim's map is {map.Size}×{map.Size}"
            );
            return false;
        }
        var masks = new Dictionary<int, ulong>();
        foreach (var each in placed)
        {
            if (facts.Footprint(each) is not { } footprint)
                continue;
            for (var y = 0; y < footprint.Masks.Height; y++)
            {
                for (var x = 0; x < footprint.Masks.Width; x++)
                {
                    int tileX = footprint.From.X + x,
                        tileY = footprint.From.Y + y;
                    if (
                        footprint.Cuts(tileX, tileY)
                        && tileX >= 0
                        && tileY >= 0
                        && tileX < map.Size
                        && tileY < map.Size
                    )
                    {
                        var tile = (tileY * map.Size) + tileX;
                        masks[tile] = masks.GetValueOrDefault(tile) | footprint.Masks[x, y];
                    }
                }
            }
        }
        for (var y = 0; y < map.Size; y++)
        {
            for (var x = 0; x < map.Size; x++)
            {
                var at = (y * map.Size) + x;
                if (tiles[at] != map.At(x, y) || masks.GetValueOrDefault(at) != map.Mask(x, y))
                {
                    GD.PrintErr($"smoke: TilesOf or the facts' footprints aren't the sim's map at tile ({x}, {y})");
                    return false;
                }
            }
        }
        if (placed.Length != map.Placed.Length)
        {
            GD.PrintErr($"smoke: PlacedOf answers {placed.Length} objects, the sim's map places {map.Placed.Length}");
            return false;
        }
        for (var i = 0; i < placed.Length; i++)
        {
            var own = new MapPlacement(map.Placed[i].At.X, map.Placed[i].At.Y, map.Placed[i].Entry);
            if (placed[i] != own)
            {
                GD.PrintErr($"smoke: PlacedOf answers {placed[i]} where the sim's map has {own}");
                return false;
            }
        }
        if (view.Unlike(tiles.Items) is { } cell)
        {
            GD.PrintErr($"smoke: the map view doesn't draw TilesOf's terrain at tile {cell}");
            return false;
        }
        if (!objects.Shows(placed.Items))
        {
            GD.PrintErr("smoke: the objects view doesn't draw PlacedOf's objects, a scene each in its order");
            return false;
        }
        return true;
    }

    // The map's objects (#131, decisions 437 and 444): a scene each, at least one on the seed's map, each drawn where it
    // stands; and in a dev build, F2 hatching each sub-tile their shapes block there, N a tile, then hidden again.
    private async Task<bool> Footprinted()
    {
        await Settled(); // the edits of the checks before asked again
        if (!Asked(GetNode<MessySimHost>(Host), GetNode<MapView>(Map), GetNode<ObjectsView>(Objects)))
            return false;
        var map = GetNode<MessySimHost>(Host).SimMap;
        var objects = GetNode<ObjectsView>(Objects);
        var placed = objects.Placed;
        GD.Print(
            $"smoke: {placed} map objects drawn of the map's {map.Placed.Length}, {map.SubTiles} sub-tiles a tile"
        );
        if (placed == 0 || placed != map.Placed.Length)
        {
            GD.PrintErr($"smoke: {placed} map objects drawn where the map places {map.Placed.Length}");
            return false;
        }
        // Each drawn at its exact point, through the projection: the n-th child the n-th placed.
        var projection = GetNode<MapView>(Map).Projection;
        for (var i = 0; i < map.Placed.Length; i++)
        {
            var at = map.Placed[i].At;
            var drawn = objects.GetChild<MapObjectMarker>(i).Position;
            if (drawn != projection.MilliTilesToScreen(at.X, at.Y).ToVector2())
            {
                GD.PrintErr($"smoke: the map object standing at {at} is drawn at {drawn}, not at its point");
                return false;
            }
        }
#if LOUM_NAMES
        var blocked = 0;
        for (var y = 0; y < map.Size; y++)
        {
            for (var x = 0; x < map.Size; x++)
                blocked += System.Numerics.BitOperations.PopCount(map.Mask(x, y));
        }
        var costs = GetNode<CostsView>(Costs);
        Press(Key.F2);
        await Drawn();
        var hatched = costs.Masks;
        Press(Key.F2);
        GD.Print($"smoke: F2 hatched {hatched} blocked sub-tiles of the map's {blocked}");
        if (hatched != blocked)
        {
            GD.PrintErr($"smoke: F2 hatched {hatched} blocked sub-tiles where the map has {blocked}");
            return false;
        }
#endif
        return true;
    }

    // Each map object's shapes in the data against its scene's collision shapes, read as Loum's editor tool reads them
    // (#143, decision 444): a shape moved since the tool last wrote leaves the data stale, which fails naming the
    // element; a scene ticked without a collider must have no footprint (decision 443), and an unticked one's is the
    // data's, unchecked. Only an editor's build (TOOLS) has the tool; CI, without Godot, checks through `check` that
    // the rows are what the data's shapes give.
    private static bool Current(MessyObjects objects)
    {
#if TOOLS
        var projection = EditorGame.Load().Projection;
        var current = true;
        foreach (var (entry, scene) in ObjectScenes.All)
        {
            var element = MapRules.Element(entry);
            var root = FootprintTool.Scene(scene).Instantiate(); // not in the tree: no script of it runs
            bool ticked;
            (int X, int Y)[][][] shapes;
            try
            {
                ticked = root is not FootprintNode { FootprintFromColliders: false };
                shapes = ticked ? FootprintShapes.Read(root, projection) : [];
            }
            finally
            {
                root.Free();
            }
            var place = objects.Place(entry);
            if (!ticked)
            {
                // As the tool: an unticked scene leaves the data as it is, so there's nothing to compare.
                GD.Print(
                    $"smoke: {element}'s Footprint From Colliders is unticked in {scene}: its footprint is the data's, unchecked"
                );
                continue;
            }
            if (shapes.Length == 0)
            {
                if (objects.Shapes(place) is null)
                {
                    GD.Print($"smoke: {element} has no collider in {scene}, and no footprint");
                    continue;
                }
                GD.PrintErr(
                    $"smoke: {element} has no collider in {scene}, but a footprint in the data, blocking {Rows(objects.Footprint(place))}: save the scene, or press Write footprints (Project > Tools > Loum, or the Loum dock), and commit the data"
                );
                current = false;
                continue;
            }
            var drawn = new Shapes(shapes);
            if (drawn.Equals(objects.Shapes(place)))
            {
                GD.Print(
                    $"smoke: {element}'s shapes are its scene's, blocking {Rows(objects.Footprint(place))} at a tile's centre"
                );
                continue;
            }
            var made = Loum.Values.Footprints.Of(objects.SubTiles, drawn, Loum.Values.Footprints.TileCentre); // Messy.Content has its handles of the same name
            GD.PrintErr(
                $"smoke: {element}'s shapes in the data, blocking {Rows(objects.Footprint(place))} at a tile's centre, aren't its shapes in {scene}, blocking {Rows(made)}: save the scene, or press Write footprints (Project > Tools > Loum, or the Loum dock), and commit the data"
            );
            current = false;
        }
        return current;

        static string Rows(Footprint? footprint) =>
            footprint is null
                ? "none"
                : $"from [{footprint.From.X}, {footprint.From.Y}] {string.Join(' ', footprint.Masks.ToRows())}";
#else
        _ = objects;
        return true;
#endif
    }

    // The footprint on save (#149, decision 443), on a copy of the data, the tree's scene as the editor would save it:
    // ticked, its trunk moved a tile along x, its footprint written from the moved shape; unticked and moved back,
    // nothing written; ticked with its one collider disabled, its node warning of no collider and its footprint removed.
    // Each through the same door as the editor's save (FootprintSave.Write) and the game's program, which the build
    // published. Only an editor's build (TOOLS) has the editor's side.
    private static bool SavedFootprint()
    {
#if TOOLS
        var game = EditorGame.Load();
        var projection = game.Projection;
        var element = MapRules.Element(MapObjects.Tree);
        var path = "";
        foreach (var (entry, scene) in ObjectScenes.All)
            path = MapRules.Element(entry) == element ? scene : path;
        var data = Directory.CreateTempSubdirectory("messy-footprint-save-").FullName;
        MapObjectMarker? tree = null;
        try
        {
            tree = FootprintTool.Scene(path).Instantiate<MapObjectMarker>(); // not in the tree: no script of it runs
            Copy(ProjectSettings.GlobalizePath(game.DataFolder), data);
            var generated = Path.Combine(data, FootprintCommand.GeneratedFile);
            var trunk = tree.GetNode<CollisionShape2D>("Footprint/Trunk");
            var was = trunk.Position;

            trunk.Position = was + projection.TilesToScreen(1, 0).ToVector2();
            var moved = FootprintShapes.Read(tree, projection)[0][0][0];
            var before = File.ReadAllText(generated);
            if (!OutOfDate(tree, before))
            {
                GD.PrintErr("smoke: the tree's trunk moved doesn't warn of its footprint out of date");
                return false;
            }
            if (
                !Saved(game, path, tree, data, $"{element}: ", "written")
                || File.ReadAllText(generated) is var after && after == before
                || !after.Contains($"[[{moved.X}, {moved.Y}]", StringComparison.Ordinal)
            )
            {
                GD.PrintErr(
                    $"smoke: saving the tree with its trunk moved didn't write its shape, [{moved.X}, {moved.Y}] first"
                );
                return false;
            }
            if (OutOfDate(tree, after))
            {
                GD.PrintErr("smoke: the tree's footprint, saved, still warns of being out of date");
                return false;
            }

            tree.FootprintFromColliders = false;
            trunk.Position = was;
            if (!Saved(game, path, tree, data, "unticked", "left as it is") || File.ReadAllText(generated) != after)
            {
                GD.PrintErr("smoke: saving the tree unticked changed the data");
                return false;
            }

            tree.FootprintFromColliders = true;
            trunk.Disabled = true;
            var (blocked, warnings) = FootprintPreview.Look(tree, game, projection, game.SubTiles, path, after);
            if (
                blocked is not null
                || !warnings
                    .AsValueEnumerable()
                    .Any(static w =>
                        w.StartsWith("No collider", StringComparison.Ordinal)
                        && w.Contains("the build fails", StringComparison.Ordinal)
                    )
                || !OutOfDate(tree, after)
            )
            {
                GD.PrintErr($"smoke: the tree without a collider doesn't warn of it: {string.Join(" | ", warnings)}");
                return false;
            }
            if (
                !Saved(
                    game,
                    path,
                    tree,
                    data,
                    $"{element}: no shape, its footprint removed",
                    FootprintTool.NoCollider,
                    "the build fails"
                )
                || File.ReadAllText(generated) is var removed
                    && removed.Contains("    tree:\n", StringComparison.Ordinal)
                || OutOfDate(tree, removed)
            )
            {
                GD.PrintErr("smoke: saving the tree without a collider didn't remove its footprint");
                return false;
            }
            // Every scene the editor saves is told apart by its root's script alone: the unticked Unknown is an object's.
            if (
                !FootprintSave.Footprinted(FootprintTool.Scene(ObjectScenes.Unknown))
                || FootprintSave.Footprinted(FootprintTool.Scene("res://Scenes/Main.tscn"))
            )
            {
                GD.PrintErr("smoke: a map object's scene isn't told from the main scene by its root's script");
                return false;
            }
            GD.Print(
                "smoke: the tree's footprint followed its saves: moved, out of date then written; unticked, kept; no collider, warned and removed"
            );
            return true;
        }
        finally
        {
            tree?.Free();
            Directory.Delete(data, recursive: true);
        }

        // Whether the tree's node warns its footprint is out of date against `text`, the generated file's.
        bool OutOfDate(MapObjectMarker tree, string text) =>
            FootprintPreview
                .Look(tree, game, projection, game.SubTiles, path, text)
                .Warnings.AsValueEnumerable()
                .Any(static w => w.StartsWith("Footprint out of date", StringComparison.Ordinal));

        // The tree saved as it is now: true when the save did it, saying each of `said`.
        static bool Saved(EditorGame game, string path, MapObjectMarker tree, string data, params string[] said)
        {
            var scene = new PackedScene();
            if (scene.Pack(tree) != Error.Ok)
                throw new InvalidOperationException("The tree's scene couldn't be packed.");
            var (done, lines) =
                FootprintSave.Write(game, path, scene, data)
                ?? throw new InvalidOperationException("The tree's scene isn't a FootprintNode's.");
            var text = string.Join('\n', lines);
            GD.Print($"smoke: saved: {text.Replace("\n", " | ", StringComparison.Ordinal)}");
            return done && said.AsValueEnumerable().All(s => text.Contains(s, StringComparison.Ordinal));
        }

#else
        return true;
#endif
    }

    // The saves' writes in turn (#149, decision 443), as the editor's plugin runs them, on a copy of the data: two
    // saves of the tree, its trunk moved one tile then two, each read at its save and written in the background, the
    // second after the first: neither done when the saves return, both said in their order, the file keeping the
    // second's shape, the bake's lock held from the first save until the last write (decision 448), and the file
    // gone then; then a third, moved back, waited for as Write footprints waits.
#if TOOLS
    private async Task<bool> SavedInTurn()
    {
        var game = EditorGame.Load();
        var projection = game.Projection;
        var element = MapRules.Element(MapObjects.Tree);
        var path = "";
        foreach (var (entry, scene) in ObjectScenes.All)
            path = MapRules.Element(entry) == element ? scene : path;
        var data = Directory.CreateTempSubdirectory("messy-footprint-turn-").FullName;
        var held = Path.Combine(data, "writes.lock");
        var writes = new DataWrites(held);
        MapObjectMarker? tree = null;
        try
        {
            tree = FootprintTool.Scene(path).Instantiate<MapObjectMarker>(); // not in the tree: no script of it runs
            Copy(ProjectSettings.GlobalizePath(game.DataFolder), data);
            var generated = Path.Combine(data, FootprintCommand.GeneratedFile);
            var trunk = tree.GetNode<CollisionShape2D>("Footprint/Trunk");
            var was = trunk.Position;
            var before = File.ReadAllText(generated);

            writes.Add(Saved(1).Finish);
            // Read as Add returns: a write on the editor's thread would have changed it already.
            if (File.ReadAllText(generated) != before)
            {
                GD.PrintErr("smoke: a save's footprint was written before the save returned, not in the background");
                return false;
            }
            if (WriteLock.Wait(held, TimeSpan.Zero).Free)
            {
                GD.PrintErr("smoke: a save's write queued doesn't hold the bake's lock");
                return false;
            }
            var first = FootprintShapes.Read(tree, projection)[0][0][0];
            writes.Add(Saved(2).Finish);
            var second = FootprintShapes.Read(tree, projection)[0][0][0];
            var said = new List<(bool Done, IReadOnlyList<string> Lines)>();
            var until = Time.GetTicksMsec() + MostSavingTime;
            while (writes.Busy && Time.GetTicksMsec() < until)
            {
                said.AddRange(writes.Finished());
                _ = await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            var after = File.ReadAllText(generated);
            if (
                writes.Busy
                || said.Count != 2
                || !said.AsValueEnumerable().All(static s => s.Done)
                || !after.Contains($"[[{second.X}, {second.Y}]", StringComparison.Ordinal)
                || after.Contains($"[[{first.X}, {first.Y}]", StringComparison.Ordinal)
                || !WriteLock.Wait(held, TimeSpan.Zero).Free
                || File.Exists(held)
            )
            {
                var state = writes.Busy ? "still writing" : "done";
                GD.PrintErr(
                    $"smoke: two saves in turn didn't leave the second's shape, [{second.X}, {second.Y}] first, nor let go of the lock: {said.Count} said, {state}"
                );
                return false;
            }

            writes.Add(Saved(0).Finish);
            if (writes.Drain() is not [{ Done: true }] || writes.Busy || File.ReadAllText(generated) != before)
            {
                GD.PrintErr("smoke: a save's write waited for didn't put the tree's shape back");
                return false;
            }
            GD.Print("smoke: the tree's saves wrote in turn, in the background: the last one's shape kept");
            return true;

            // The tree saved with its trunk moved `tiles` along x, read now as the editor's save reads it.
            FootprintSave.Pending Saved(int tiles)
            {
                trunk.Position = was + projection.TilesToScreen(tiles, 0).ToVector2();
                var scene = new PackedScene();
                if (scene.Pack(tree) != Error.Ok)
                    throw new InvalidOperationException("The tree's scene couldn't be packed.");
                return FootprintSave.Prepare(game, path, scene, data)
                    ?? throw new InvalidOperationException("The tree's scene isn't a FootprintNode's.");
            }
        }
        finally
        {
            _ = writes.Drain(); // never the folder deleted under a write still running
            tree?.Free();
            Directory.Delete(data, recursive: true);
        }
    }
#endif

    // A program stopped at its limit (decision 448): a save's has 5 s, Write footprints' a minute; one that hangs,
    // having begun its file beside the generated one and never reading what it's given, is stopped and that file
    // deleted. A shell script stands for the program, so only where there's a shell.
    private static bool StoppedAtLimit()
    {
#if TOOLS
        var game = EditorGame.Load();
        if (
            FootprintTool.PrepareAll(game).Run?.Limit != TimeSpan.FromMinutes(1)
            || FootprintTool.SaveTime != TimeSpan.FromSeconds(5)
        )
        {
            GD.PrintErr("smoke: Write footprints' program hasn't a minute, or a save's 5 s");
            return false;
        }
        if (OperatingSystem.IsWindows())
            return true;
        var data = Directory.CreateTempSubdirectory("messy-footprint-stop-").FullName;
        try
        {
            var hangs = Path.Combine(data, "hangs.sh");
            var leftover = $".{Path.GetFileName(FootprintCommand.GeneratedFile)}.0.writing";
            // As the program is called: footprints <data folder> -
            File.WriteAllText(
                hangs,
                $"#!/bin/sh\nmkdir -p \"$2/Generated\"\ntouch \"$2/Generated/{leftover}\"\nexec sleep 30\n"
            );
            File.SetUnixFileMode(hangs, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var (exit, lines) = ToolProgram.Run(
                // More than a pipe holds, never read.
                FootprintTool.Prepare(hangs, data, new byte[1 << 20], TimeSpan.FromSeconds(1))
            );
            var left = Directory.GetFiles(Path.Combine(data, "Generated"));
            if (
                exit == 0
                || lines is not [var said]
                || !said.Contains("was stopped", StringComparison.Ordinal)
                || left.Length != 0
            )
            {
                GD.PrintErr(
                    $"smoke: a program stopped at its limit left {left.Length} file(s) beside the generated one: {string.Join(" | ", lines)}"
                );
                return false;
            }
            GD.Print("smoke: a program stopped at its limit left no file beside the generated one");
            return true;
        }
        finally
        {
            Directory.Delete(data, recursive: true);
        }
#else
        return true;
#endif
    }

#if TOOLS
    // A folder copied whole: the data, the looks.
    private static void Copy(string from, string to)
    {
        foreach (var folder in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            _ = Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
    }
#endif

    // The console (#227): loaded as the Bootstrap loads it, opened by its key, a command typed by keys (Tab completing
    // it, Enter running it, Up bringing it back), then sim commands that run and that the sim refuses, Position read
    // for one, each answered under its line once a step has run their tick; closed by Esc, then unloaded by its key.
    // Its steps run on the next frame, before the views (#351): two typed in one frame run together, each answered with
    // the tick they reach, and a node processed after the host reads their rejections and their edit of the map, the
    // map view showing the edit. Then a step waiting when the game ends fails, saying so: the game is gone after it.
    private async Task<bool> Consoled()
    {
        if (
            !await SceneService.Load(KitScenes.Console, SceneLayer.Overlay)
            || !SceneService.TryGet<CanvasLayer>(KitScenes.Console, out var layer)
            || layer.GetNodeOrNull<ConsoleView>(nameof(ConsoleView)) is not { } view // the root is its canvas layer
        )
        {
            GD.PrintErr("smoke: the console didn't load");
            return false;
        }

        Input.ParseInputEvent(new InputEventAction { Action = ConsoleView.ToggleAction, Pressed = true });
        await Drawn();
        if (!view.IsOpen || !ConsoleView.Typing(view))
        {
            GD.PrintErr("smoke: the console's key didn't open it, its line taking the keyboard");
            return false;
        }

#if LOUM_NAMES
        // A key the line doesn't take stops at the console: F1 doesn't reach the routes' view.
        var routes = GetNode<RoutesView>(Routes);
        var all = routes.All;
        Typed(Key.F1);
        await Drawn();
        if (routes.All != all)
        {
            GD.PrintErr("smoke: F1 reached the game while the console was open");
            return false;
        }
#endif

        view.Line.Text = "pau";
        view.Line.CaretColumn = 3;
        Typed(Key.Tab);
        if (view.Line.Text != "pause ")
        {
            GD.PrintErr($"smoke: Tab completed 'pau' to '{view.Line.Text}'");
            return false;
        }

        Typed(Key.Enter);
        await Drawn();
        Typed(Key.Up);
        if (view.Line.Text != "pause ")
        {
            GD.PrintErr($"smoke: Up brought back '{view.Line.Text}', not the line run");
            return false;
        }

        // Tile (0, 0) given a terrain it hasn't, so the edit is a change of the map's (an edit to the same is none).
        var host = GetNode<MessySimHost>(Host);
        var grass = host.Map.TerrainOf(Terrains.Grass);
        var (key, terrain) =
            host.SimMap.At(0, 0) == grass ? ("dirt", host.Map.TerrainOf(Terrains.Dirt)) : ("grass", grass);
        var edit = $"set_terrain 0 0 1 1 {key}";
        var tick = host.Session.Tick;
        view.Line.Clear();
        _heard = [];
        view.Run(edit);
        view.Run("set_terrain -5 0 1 1 rock");
        view.Run("move_unit 999999 3,4.5");
        view.Run("can_place warehouse -5 0"); // the sim's answer, a tile a line (#383)
        view.Run("step");
        view.Run("step 1"); // two steps in one frame run in one step of the session (#351)
        if (!await AllAnswered(view, edit, "can_place warehouse -5 0", "step", "step 1"))
            return false;
        await Drawn();
        var heard = _heard;
        _heard = null;
        var stepped = string.Create(CultureInfo.InvariantCulture, $"tick {tick + 2}");
        if (
            !Answered(view, "pause ", "paused")
            || !Answered(view, edit, "ran")
            || !Answered(view, "set_terrain -5 0 1 1 rock", "rejected: OffMap")
            || !Answered(view, "move_unit 999999 3,4.5", "rejected: NoSuchUnit")
            || !Answered(view, "can_place warehouse -5 0", OffMapTiles, "the warehouse's tiles, each off the map")
            || !Answered(view, "step", stepped)
            || !Answered(view, "step 1", stepped)
            || !HeardStep(heard, new MapChange(MapChangeKind.Terrain, 0, 0, 1, 1, terrain))
        )
        {
            return false;
        }

        await Settled(); // the map view's tiles asked again after the edit
        if (!GetNode<MapView>(Map).Shows(0, 0, terrain))
        {
            GD.PrintErr($"smoke: the map view doesn't show tile (0, 0) as {key} after the console's step");
            return false;
        }

        if (!await Raced(view, host) || !await Restarted(view, host) || !await RestartedUnderStep(view, host))
            return false;

        // Last of the game's checks: a step still waiting when the game ends is answered as failed, saying why. The
        // host leaves the tree before the frame that would run it.
        view.Run("step 3");
        host.GetParent().RemoveChild(host);
        await Drawn();
        host.QueueFree();
        if (!Answered(view, "step 3", "the game ended"))
            return false;

        Typed(Key.Escape);
        await Drawn();
        if (view.IsOpen || ConsoleView.Typing(view))
        {
            GD.PrintErr("smoke: Esc didn't close the console, nor give the keyboard back");
            return false;
        }

        if (
            !await SceneService.Unload(KitScenes.Console)
            || SceneService.TryGet<Node>(KitScenes.Console, out _)
            || (GodotObject.IsInstanceValid(view) && view.IsInsideTree())
        )
        {
            GD.PrintErr("smoke: unloading the console left it there");
            return false;
        }

        GD.Print(
            "smoke: the console completed, ran and brought back pause, ran a set_terrain and said two rejections; its two"
                + " steps ran in one frame, before the views, which read their changes; its restart drew the new game;"
                + " a step waiting failed as the game ended"
        );
        return true;
    }

    // With the sim on a worker (#404), the sim's own map, read while the worker may tick, is refused rather than read
    // half-edited: a step typed in the console, its tick asked by the next frame and run by the worker on its own, then
    // the map read before a settle; once the step answered and settled, read again. Nothing to check with the sim on
    // this thread, which ticks only inside the host's steps.
    private async Task<bool> Raced(ConsoleView view, MessySimHost host)
    {
        if (host.Session.Thread != SimThread.Worker)
            return true;
        view.Run("step 2");
        _ = await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); // the host asked the worker for them
        var refused = false;
        try
        {
            _ = host.SimMap;
        }
        catch (InvalidOperationException)
        {
            refused = true;
        }
        if (!await AllAnswered(view, "step 2"))
            return false;
        host.StepNow(0);
        if (!refused || host.SimMap.Size != host.Map.Width)
        {
            GD.PrintErr("smoke: the sim's map read while its worker may tick should be refused, and read once settled");
            return false;
        }
        GD.Print("smoke: the sim's map, read while its worker may tick, refused; read again once settled");
        return true;
    }

    // The console's `restart 11` (#403): a new game from seed 11 in the same session, carried out by the next frame's
    // step. The line says so; the units of the game before are gone from the channels, their slots kept, the selection
    // dropped; and the map drawn is the new game's, against the queries and the sim's map, as after the edits.
    private async Task<bool> Restarted(ConsoleView view, MessySimHost host)
    {
        var snapshot = host.Session.Snapshot;
        var before = snapshot.Count;
        view.Run("restart 11");
        if (!await AllAnswered(view, "restart 11") || !Answered(view, "restart 11", "restarted, seed 11"))
            return false;
        await Settled(); // the map's views asked the new map
        var units = GetNode<UnitsView>(Units);
        var placed = false; // a unit of the new game stands on its map, in a slot after the old game's
        for (var slot = before; slot < snapshot.Count; slot++)
            placed |= host.Positions.Has(slot);
        if (host.Session.Tick != 0 || !placed || host.Positions.Has(0) || units.Selected != -1)
        {
            GD.PrintErr(
                $"smoke: after `restart 11`, tick {host.Session.Tick}, {snapshot.Count} slots (were {before}), unit 0 "
                    + $"{(host.Positions.Has(0) ? "still placed" : "gone")}, selection {units.Selected}"
            );
            return false;
        }
        if (!Asked(host, GetNode<MapView>(Map), GetNode<ObjectsView>(Objects)))
            return false;
        GD.Print($"smoke: `restart 11` started a new game, {snapshot.Count - before} units after the {before} gone");
        return true;
    }

    // A step typed in the frame of a restart (#415): its ticks were asked of the game before, so it fails, saying so, in
    // both modes, whether they ran on the new game or went with the old one, never answered as run by the step's
    // number alone.
    private async Task<bool> RestartedUnderStep(ConsoleView view, MessySimHost host)
    {
        var seed = host.Seed;
        view.Run("step 4");
        view.Run("restart");
        if (
            !await AllAnswered(view, "step 4", "restart")
            || !Answered(view, "step 4", "the game restarted")
            || !Answered(view, "restart", $"restarted, seed {seed}")
        )
        {
            return false;
        }
        GD.Print("smoke: a step typed in the frame of a restart failed, saying the game restarted");
        return true;
    }

    // Whether the frames' snapshots, read while the console's step ran, as a view reads them, held in one frame the step's
    // two rejections and its edit of the map; said if not. Before #351, the step ran during the frame's input, and that
    // frame's own step emptied the change lists before any view read them.
    private static bool HeardStep(List<(string[] Refusals, MapChange[] Changes)> heard, MapChange edit)
    {
        if (
            heard.Count == 1
            && heard[0].Refusals.AsSpan().Contains("OffMap")
            && heard[0].Refusals.AsSpan().Contains("NoSuchUnit")
            && heard[0].Changes.AsSpan().Contains(edit)
        )
        {
            return true;
        }

        var frames = new List<string>();
        foreach (var (refusals, changes) in heard)
            frames.Add($"[{string.Join(", ", refusals)}; {string.Join(", ", changes)}]");
        GD.PrintErr(
            $"smoke: a node processed after the host read, frame by frame, {(frames.Count == 0 ? "nothing" : string.Join(" ", frames))}, not the step's OffMap and NoSuchUnit and {edit} in one frame"
        );
        return false;
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        if (_heard is null || GetNode<MessySimHost>(Host) is not { Running: true } host)
            return;
        var snapshot = host.Session.Snapshot;
        if (snapshot.Rejections.IsEmpty && snapshot.Map.Changes.IsEmpty)
            return;
        var refusals = new string[snapshot.Rejections.Length];
        for (var i = 0; i < refusals.Length; i++)
            refusals[i] = snapshot.Rejections[i].Name;
        _heard.Add((refusals, snapshot.Map.Changes.ToArray()));
    }

    // A key pressed and released, as the keyboard sends it to the window: the console's line has the keyboard.
    private void Typed(Key key)
    {
        foreach (var pressed in (ReadOnlySpan<bool>)[true, false])
            GetViewport().PushInput(new InputEventKey { Keycode = key, Pressed = pressed });
    }

    // Whether the line typed has its answer under it, the log's next line but Godot's own, mirrored there from any
    // thread, as expected; said if not.
    private static bool Answered(ConsoleView view, string line, string expected) =>
        Answered(view, line, answer => answer == expected, $"'{expected}'");

    // A query's answer of tiles, `N at tick T:` then a tile a line, each off the map: CanPlace's, a building wholly off.
    private static bool OffMapTiles(string answer)
    {
        var lines = answer.Split('\n');
        return lines.Length > 1
            && lines[0].Length > 0
            && lines[0][^1] == ':'
            && lines.AsValueEnumerable().Skip(1).All(static tile => tile.EndsWith(" OffMap", StringComparison.Ordinal));
    }

    // Whether the line typed has its answer under it, as `expected` says; said if not.
    private static bool Answered(ConsoleView view, string line, Func<string, bool> expected, string what)
    {
        var entries = new List<Loum.Presentation.Console.ConsoleEntry>();
        view.Console.Log.CopyTo(entries);
        for (var i = 0; i + 1 < entries.Count; i++)
        {
            if (entries[i].Kind != Loum.Presentation.Console.ConsoleEntryKind.Input || entries[i].Text != line)
                continue;
            var next = i + 1;
            while (
                next + 1 < entries.Count
                && entries[next].Text.StartsWith(ConsoleView.GodotLine, StringComparison.Ordinal)
            )
            {
                next++;
            }

            var answer = entries[next].Text;
            if (expected(answer))
                return true;
            GD.PrintErr($"smoke: the console answered '{line}' with '{answer}', not {what}");
            return false;
        }

        GD.PrintErr($"smoke: the console's log has no line '{line}' answered:\n{view.LogText}");
        return false;
    }

    // Every building's look (decision 504), as Write looks wrote it: preloaded in the background, its progress reaching
    // 1, then each a BuildingLook with its data's name and a prefab, a scene that instantiates; asked again, the same
    // resource, kept; and through the bake's handle, the typed Of gives that one too.
    private async Task<bool> Looked()
    {
        var reports = new Reports();
        await Looks.Preload(MessyLooks.Buildings, reports);
        if (MessyLooks.Buildings.Count == 0 || reports.Last != 1f)
        {
            GD.PrintErr($"smoke: {MessyLooks.Buildings.Count} buildings' looks preloaded, to {reports.Last}");
            return false;
        }
        foreach (var id in MessyLooks.Buildings)
        {
            var look = Looks.Of<BuildingLook>(id);
            if (look.Name.Length == 0 || look.Prefab?.Instantiate() is not { } prefab)
            {
                GD.PrintErr($"smoke: {id}'s look has no name, or no prefab that instantiates");
                return false;
            }
            prefab.Free();
            if (!ReferenceEquals(look, Looks.Of<BuildingLook>(id)))
            {
                GD.PrintErr($"smoke: {id}'s look was loaded again, not kept");
                return false;
            }
        }
        if (!ReferenceEquals(Looks.Of(Buildings.Warehouse), Looks.Of<BuildingLook>(new("buildings", "warehouse"))))
        {
            GD.PrintErr("smoke: the warehouse's look through its handle isn't the one its id gives");
            return false;
        }
        GD.Print($"smoke: {MessyLooks.Buildings.Count} buildings' looks loaded, each with its prefab");
        return true;
    }

#if TOOLS
    // A look's inspector (decision 504), as far as Godot runs headless: a slot the data owns has its source, the line
    // under it and the file and line its Edit in YAML button opens, the line the data's; a slot the artist set has none,
    // keeping Godot's own editor; and Godot's external editor is given its arguments as Godot gives them for a script.
    private bool Inspected()
    {
        var dungeon = Looks.Of(Buildings.Dungeon);
        if (
            !LookInspection.IsLook(dungeon)
            || LookInspection.IsLook(new Resource())
            || LookInspection.Source(dungeon, nameof(BuildingLook.Name)) is not ("buildings.yaml", var line)
            || LookInspection.Source(dungeon, nameof(BuildingLook.Prefab)) is not null
            || LookInspection.Source(dungeon, nameof(BuildingLook.Icon)) is not null
            || LookInspection.Shown("buildings.yaml", line) != $"set in buildings.yaml:{line}"
        )
        {
            GD.PrintErr(
                "smoke: the dungeon's look doesn't say its name is the data's, at its line, and its prefab the artist's"
            );
            return false;
        }
        var written = File.ReadAllLines(ProjectSettings.GlobalizePath("res://../Messy/Data/buildings.yaml"));
        if (line > written.Length || !written[line - 1].Contains("\"Dungeon\"", StringComparison.Ordinal))
        {
            GD.PrintErr($"smoke: buildings.yaml:{line} isn't where the dungeon's name is written");
            return false;
        }
        string[][] arguments =
        [
            [.. LookInspection.Arguments("{project} --goto {file}:{line}:{col}", "/p", "/p/a b.yaml", 24, 1)],
            [.. LookInspection.Arguments("", "/p", "/p/a.yaml", 3, 1)],
            [.. LookInspection.Arguments("\"--file={file}\" -l {Line}", "/p", "/p/a b.yaml", 3, 1)],
            [.. LookInspection.Arguments("--file={FILE}", "/p", "/p/a.yaml", 3, 1)],
        ];
        string[][] godot =
        [
            ["/p", "--goto", "/p/a b.yaml:24:1"],
            ["/p/a.yaml"],
            ["--file=/p/a b.yaml", "-l", "3"],
            ["--file=/p/a.yaml", "/p/a.yaml"], // Godot looks for `{file}` in its case alone, and adds the file
        ];
        for (var i = 0; i < godot.Length; i++)
        {
            if (!arguments[i].AsSpan().SequenceEqual(godot[i]))
            {
                GD.PrintErr(
                    $"smoke: the external editor was given [{string.Join(", ", arguments[i])}], not [{string.Join(", ", godot[i])}]"
                );
                return false;
            }
        }
        GD.Print(
            $"smoke: the dungeon's name shows as the data's, set in buildings.yaml:{line}, its prefab as the artist's"
        );
        return true;
    }

    // Write looks' program, as the tool runs it (decision 504), run from a folder of its own holding a copy of the
    // committed looks, the artist's slots among them: it writes nothing, so the published program is current and the
    // committed looks are what the data writes.
    private static bool WroteLooks()
    {
        var game = EditorGame.Load();
        var run = LooksTool.Prepare(game);
        if (run.Limit != TimeSpan.FromMinutes(1) || run.Arguments is not ["looks", var data] || run.Input.Length != 0)
        {
            GD.PrintErr("smoke: Write looks' program isn't run on the data folder, within a minute, given nothing");
            return false;
        }
        var project = Directory.CreateTempSubdirectory("messy-looks-").FullName;
        try
        {
            var committed = ProjectSettings.GlobalizePath(game.LooksFolder);
            var wrote = Path.Combine(project, "Looks");
            Copy(committed, wrote);
            // The data's asset paths are files under its assets root (decision 102), from the program's folder.
            var art = ProjectSettings.GlobalizePath("res://Messy/Art");
            if (Directory.Exists(art))
            {
                _ = Directory.CreateDirectory(Path.Combine(project, "Messy"));
                _ = Directory.CreateSymbolicLink(Path.Combine(project, "Messy", "Art"), art);
            }
            var (exit, lines) = ToolProgram.Run(run with { Folder = project });
            // It wrote nothing: what it writes is what's committed.
            var unchanged = lines
                .AsValueEnumerable()
                .Any(static line => line.Contains(": 0 file(s) written", StringComparison.Ordinal));
            var differs = new List<string>();
            foreach (var file in Directory.GetFiles(committed, "*", SearchOption.AllDirectories))
            {
                var at = Path.GetRelativePath(committed, file);
                if (!file.EndsWith(".uid", StringComparison.Ordinal) && File.ReadAllText(file) != Read(wrote, at))
                    differs.Add(at);
            }
            if (exit != 0 || !unchanged || differs.Count > 0 || data != ProjectSettings.GlobalizePath(game.DataFolder))
            {
                GD.PrintErr(
                    $"smoke: Write looks' program wrote otherwise than committed: {string.Join(", ", differs)} | {string.Join(" | ", lines)}"
                );
                return false;
            }
            GD.Print("smoke: Write looks' program writes every look as committed");
            return true;
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }

        static string? Read(string folder, string file) =>
            File.Exists(Path.Combine(folder, file)) ? File.ReadAllText(Path.Combine(folder, file)) : null;
    }
#endif

    // A preload's progress as it comes: every report on the thread it's made, not posted as Progress<T> does.
    private sealed class Reports : IProgress<float>
    {
        public float Last { get; private set; } = -1f;

        public void Report(float value) => Last = value;
    }

    // The scripts' warm-up (#240) loaded every script of the game, missing none, and GodotSharp's cache of native bases
    // holds each one's. That it ran before any background load is the scene service's constructor's to ensure: this
    // checks it covered them all. The cache is read by reflection, its field GodotSharp's own: a Godot that renames it
    // fails here, so the warm-up is checked again against it.
    private static bool Warmed()
    {
        var field = typeof(GodotObject).GetField("_nativeNames", BindingFlags.NonPublic | BindingFlags.Static);
        if (field?.GetValue(null) is not IDictionary cache)
        {
            GD.PrintErr(
                "smoke: GodotSharp keeps no GodotObject._nativeNames any more: check #240's warm-up against it"
            );
            return false;
        }

        var scripts = 0;
        var missing = new List<string>();
        foreach (var type in typeof(Smoke).Assembly.GetTypes())
        {
            var paths = type.GetCustomAttributes<ScriptPathAttribute>(false).AsValueEnumerable().Count();
            if (paths == 0)
                continue;
            scripts += paths;
            var native = type;
            while (native is not null && native.Assembly != typeof(GodotObject).Assembly)
            {
                native = native.BaseType;
            }

            // An editor-only script (its base GodotSharpEditor's, an EditorPlugin) is no scene's: no loader thread loads it.
            if (native is null)
                continue;
            if (!cache.Contains(native))
                missing.Add($"{type.Name} ({native.Name})");
        }

        if (missing.Count > 0)
        {
            GD.PrintErr(
                $"smoke: native bases not in GodotSharp's cache, which a loader thread would write: {string.Join(", ", missing)}"
            );
            return false;
        }

        if (scripts == 0 || ScriptWarmup.Loaded != scripts || ScriptWarmup.Missed > 0)
        {
            GD.PrintErr(
                $"smoke: the warm-up loaded {ScriptWarmup.Loaded} of the {scripts} scripts, missing {ScriptWarmup.Missed}"
            );
            return false;
        }

        GD.Print($"smoke: the warm-up loaded all {scripts} scripts; their native bases are in GodotSharp's cache");
        return true;
    }

    // Decision 517 (#385): a query asked as a view asks it, its answer ready at once, or with `-- --delay-answers`, in
    // a dev build, or with the sim on a worker (`--worker`, #404), waiting until the session's next step, which answers
    // it; said if not. Every check after it runs the same way, so a view that asks must draw with its answers late.
    private static bool Answers(MessySimHost host)
    {
        var delayed = DelayedAnswers();
#if LOUM_NAMES
        if (host.Session.DelayAnswers != delayed)
        {
            GD.PrintErr(
                $"smoke: started {(delayed ? "with" : "without")} `--delay-answers`, but the session's delay is {host.Session.DelayAnswers}"
            );
            return false;
        }
#endif
        var worker = OS.GetCmdlineUserArgs().AsSpan().Contains("--worker");
        if (host.Session.Thread != (worker ? SimThread.Worker : SimThread.Caller))
        {
            GD.PrintErr(
                $"smoke: started {(worker ? "with" : "without")} `--worker`, but the sim runs on {host.Session.Thread}"
            );
            return false;
        }
        var late = delayed || worker; // a worker answers between its ticks, taken by a later step (B4-2)
        var tick = host.Session.Tick;
        var crew = host.Session.CrewOf(host.Session.Snapshot.IdOf(0));
        if (crew.Ready == late || crew.Waiting != late)
        {
            GD.PrintErr($"smoke: CrewOf unit 0 should be {(late ? "waiting" : "ready")} as it's asked");
            return false;
        }
        if (late)
            host.StepNow(0); // a step of no tick now, as the next frame's would be, which answers it
        if (!crew.TryGet(out var answer) || answer.Tick != tick)
        {
            GD.PrintErr($"smoke: CrewOf unit 0 wasn't answered {(late ? "by the next step" : "at once")}");
            return false;
        }
        GD.Print(
            $"smoke: answers {(late ? "a step late" : "at once")}{(worker ? ", the sim on a worker" : "")}: CrewOf unit 0, {answer.Length} at tick {answer.Tick}"
        );
        return true;
    }

    // Whether the run was started with `-- --delay-answers`: a release build has no delay, and ignores it.
    private static bool DelayedAnswers()
    {
#if LOUM_NAMES
        return OS.GetCmdlineUserArgs().AsSpan().Contains("--delay-answers");
#else
        return false;
#endif
    }

    // Two frames on: the first runs every node's _Process, and Godot calls _Draw on what they queued at its end,
    // headless too; the second says that's done. Then frames on while a view waits for an answer to what it asked
    // (decision 517), each frame drawn before the next: none when answers come at once, a frame or two with
    // `--delay-answers` or the sim on a worker (#404), MostWaiting at most, in time, headless frames running uncapped
    // while a worker answers. The host is paused, so no tick runs meanwhile.
    private async Task Drawn()
    {
        _ = await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        _ = await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        var until = Time.GetTicksMsec() + MostWaiting;
        while (Asking() && Time.GetTicksMsec() < until)
            _ = await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    // Whether a view still waits for an answer: the map's and the objects' views, and in a dev build the debug views;
    // none once the game has ended, no answer coming.
    private bool Asking()
    {
        if (GetNodeOrNull<MessySimHost>(Host) is not { Running: true })
            return false;
        var asking = GetNode<MapView>(Map).Asking || GetNode<ObjectsView>(Objects).Asking;
#if LOUM_NAMES
        asking |= GetNode<MosaicView>(Mosaic).Asking || GetNode<RoutesView>(Routes).Asking;
        asking |= GetNode<CostsView>(Costs).Asking;
#endif
        return asking;
    }

    // Frames on until the map's views have their answers (decision 517, amended: they ask the map again after an
    // edit), drawn: what Drawn waits for, every view's.
    private Task Settled() => Drawn();

    // Frames on until each line typed has its answer under it, no longer pending: a sim command's or a step's waits
    // for its tick, which with the sim on a worker a later frame takes (#404). False, said, when one has none within
    // MostWaiting.
    private async Task<bool> AllAnswered(ConsoleView view, params string[] lines)
    {
        var until = Time.GetTicksMsec() + MostWaiting;
        while (!lines.AsValueEnumerable().All(line => HasAnswer(view, line)))
        {
            if (Time.GetTicksMsec() >= until)
            {
                GD.PrintErr($"smoke: the console didn't answer {string.Join(", ", lines)} in {MostWaiting} ms");
                return false;
            }
            _ = await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        return true;
    }

    // Whether the line typed has an answer under it, the log's next line but Godot's own, no longer pending.
    private static bool HasAnswer(ConsoleView view, string line)
    {
        var entries = new List<Loum.Presentation.Console.ConsoleEntry>();
        view.Console.Log.CopyTo(entries);
        for (var i = 0; i + 1 < entries.Count; i++)
        {
            if (entries[i].Kind != Loum.Presentation.Console.ConsoleEntryKind.Input || entries[i].Text != line)
                continue;
            var next = i + 1;
            while (
                next + 1 < entries.Count
                && entries[next].Text.StartsWith(ConsoleView.GodotLine, StringComparison.Ordinal)
            )
            {
                next++;
            }
            return !entries[next].Pending;
        }
        return false;
    }

    // The move flag of the order the right click sent (#407): drawn at its point once the frames after the click have
    // run the views, before any tick runs the order (the host is paused), from the session's pending orders.
    private async Task<bool> Flagged(MessySimHost host, Position to)
    {
        await Frames(2);
        var flags = GetNode<MoveFlags>(Flags).Flags;
        var pending = host.Session.Pending<MoveUnit>();
        if (flags.Count != 1 || flags[0].To != to || pending.Length != 1 || pending[0].Sequence != flags[0].Sequence)
        {
            GD.PrintErr($"smoke: {flags.Count} move flags drawn after the click, {pending.Length} moves pending");
            return false;
        }
        var tick = pending[0].RunsOn;
        GD.Print(
            $"smoke: the move flag drawn at {to} at once, its order pending{(tick > 0 ? $" for tick {tick}" : ", its tick not said yet")}"
        );
        return true;
    }

    // The move flag gone once its order has run: the unit set off, or the order was refused.
    private async Task<bool> Unflagged(MessySimHost host)
    {
        await Frames(2);
        var flags = GetNode<MoveFlags>(Flags).Flags;
        if (flags.Count != 0 || !host.Session.Pending<MoveUnit>().IsEmpty)
        {
            GD.PrintErr($"smoke: {flags.Count} move flags still drawn once the order ran");
            return false;
        }
        GD.Print("smoke: the move flag gone once its order ran");
        return true;
    }

    // A move off the map sent and run within one frame (#407), as a right click and a tick of the frame's clock make
    // it: the flags' view, reading after the host's step, never sees it pending, yet must leave a cross saying OffMap
    // where it was sent, told of it by the units view. Unit 1 is sent, unit 0's walk left as it is; the views' frame
    // after the step is the flags' _Process called at once, a paused host's next frame stepping no tick and emptying
    // the rejections first.
    private async Task<bool> Crossed(MessySimHost host, UnitsView units)
    {
        var flags = GetNode<MoveFlags>(Flags);
        units.Send(1, units.Projection.TilesToScreen(-3, -3).ToVector2());
        host.StepNow(1);
        flags._Process(0);
        var refused = flags.Refused;
        await Frames(2);
        if (!refused.AsSpan().Contains("OffMap") || flags.Flags.Count != 0)
        {
            GD.PrintErr(
                $"smoke: a move off the map left crosses [{string.Join(", ", refused)}], {flags.Flags.Count} flags"
            );
            return false;
        }
        GD.Print("smoke: a move off the map, sent and run within one frame, left a cross saying OffMap");
        return SentFor(host, flags);
    }

    // The kit's SendFor (#407): a node's callback is given the outcome of its order in the step that shows it, and
    // one whose node was freed before then is skipped; one that throws is logged by the host, the run going on.
    private static bool SentFor(MessySimHost host, MoveFlags flags)
    {
        var session = host.Session;
        var off = new MoveUnit(session.Snapshot.IdOf(1), new Position(-3_000, -3_000));
        CommandOutcome? heard = null;
        var freedCalled = false;
        var freed = new Node();
        var sent = session.SendFor(flags, off, (_, outcome) => heard = outcome);
        session.SendFor(freed, off, (_, _) => freedCalled = true);
        var failed = host.CallbacksFailed;
        session.SendFor(flags, off, (_, _) => throw new InvalidOperationException("a callback thrown on purpose"));
        freed.Free();
        host.StepNow(1); // the throwing callback logged by the host, the game running on
        if (
            heard is not { How: CommandHow.Refused } outcome
            || outcome.Sequence != sent
            || freedCalled
            || host.CallbacksFailed != failed + 1
        )
        {
            GD.PrintErr(
                $"smoke: SendFor's callbacks: its node's heard {heard}, the freed node's called {freedCalled}, "
                    + $"{host.CallbacksFailed - failed} thrown logged"
            );
            return false;
        }
        GD.Print(
            $"smoke: SendFor called its node back, {outcome}, skipped the node freed meanwhile, and the host logged the "
                + "callback thrown on purpose, the game running on"
        );
        return true;
    }

    // `count` frames on, each running every node's _Process.
    private async Task Frames(int count)
    {
        for (var frame = 0; frame < count; frame++)
            _ = await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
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
        var route = Route(host, 0);
        if (route.Count == 0)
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

#if LOUM_NAMES
    // The route of the unit in `slot` as the debug view asks it (#111), the RouteOf query (decision 517): asked with
    // the delay off, even under `--delay-answers`, so it's answered at once between two of the run's own steps, or with
    // the sim on a worker by a step of no tick, settled (#404); empty for a unit standing still.
    private static List<Position> Route(MessySimHost host, int slot)
    {
        var session = host.Session;
        var delayed = session.DelayAnswers;
        session.DelayAnswers = false;
        try
        {
            var asked = session.RouteOf(session.Snapshot.IdOf(slot));
            if (!asked.Ready && session.Thread == SimThread.Worker)
                host.StepNow(0); // the worker's answer taken, no tick run
            if (!asked.TryGet(out var answer))
                throw new InvalidOperationException("The route's answer waits, though asked with no delay.");
            var route = new List<Position>(answer.Length);
            foreach (var waypoint in answer)
                route.Add(new Position(waypoint.X, waypoint.Y));
            return route;
        }
        finally
        {
            session.DelayAnswers = delayed;
        }
    }
#endif

    // Steps until unit 0 stands on `to`, checking each tick that it stands on a tile a walker crosses: a tick a frame,
    // so the units' view draws every tick and eases the stop as it does at the clock's pace (#171).
    private async Task<bool> Arrives(MessySimHost host, MessyMap map, int walk, Position to)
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
            _ = await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        GD.PrintErr($"smoke: still at {positions.Current(0)} after {MostTicks} ticks");
        return false;
    }

    // Unit 0, arrived on `to` a tick a frame, eases out onto it (#171): drawn behind it the frame it arrives, it draws
    // nearer to it for at least two frames more, a tick each, never further, then rests on the sim's own position. Drawn
    // linearly, it would be on `to` the frame after it arrives. Measured as its distance to `to` in the sim's tiles, so a
    // last turn of its route, or the projection's way, changes nothing.
    private async Task<bool> DrawnAtRest(MessySimHost host, UnitsView units, Isometric projection, Position to)
    {
        const double Noise = 1e-4; // tiles: above a float pixel's rounding far from the origin, far below a frame's step
        var at = projection.MilliTilesToScreen(to.X, to.Y).ToVector2();
        var drawn = units.At(0);
        var (moving, last) = (0, Tiles(projection, drawn - at));
        for (var tick = 0; tick <= UnitsView.MostEase + 1; tick++)
        {
            host.StepNow(1);
            _ = await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            drawn = units.At(0);
            var away = Tiles(projection, drawn - at);
            if (away > last + Noise)
            {
                GD.PrintErr($"smoke: unit 0 drew away from {to} as it eased onto it: {away} tiles after {last}");
                return false;
            }
            if (away < last - Noise)
                moving++;
            last = away;
        }
        if (moving < 2 || drawn.DistanceTo(at) > 0.01f)
        {
            GD.PrintErr(
                $"smoke: unit 0 stands at {to}, the map's {at}: drawn at {drawn}, after moving {moving} frames once it stood"
            );
            return false;
        }
        GD.Print($"smoke: unit 0 eased onto {to} over {moving} frames after it stood, then rested on it");
        return true;
    }

    // How long `step`, a step on screen, is in the sim's tiles.
    private static double Tiles(Isometric projection, Vector2 step)
    {
        var (x, y) = projection.ScreenToTiles(step.X, step.Y);
        return Math.Sqrt((x * x) + (y * y));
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
