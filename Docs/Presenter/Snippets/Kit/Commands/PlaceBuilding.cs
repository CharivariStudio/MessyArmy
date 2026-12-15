using Godot;
using Loum.Authoring;
using Loum.GodotKit;
using Loum.Presentation;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Presenter;

namespace Messy.Snippets;

#region Node
/// <summary>
/// A building's ghost under the pointer, each tile it would cover drawn green where it may and red where it may not,
/// asked of the sim every frame by the rule it runs on the order's tick; a left click places it. The building placed is
/// drawn at once and kept on its tiles until its order runs, a tick or more later: then the map's views draw it, or,
/// when the sim refused it, it's taken back, saying why.
/// </summary>
internal sealed partial class BuildingGhost : Node2D
{
    private static readonly Color Fits = new(0.3f, 0.9f, 0.3f, 0.5f);
    private static readonly Color DoesNotFit = new(0.9f, 0.2f, 0.2f, 0.5f);
    private static readonly Color Waiting = new(1, 1, 1, 0.5f);

    private SimHost _host = null!; // !: found in _Ready
    private MapView _map = null!; // !: found in _Ready
    private QueryHandle<PlaceTile> _asked; // this frame's CanPlace, until its answer is taken
    private PlaceBuilding _askedFor; // the order it asked about
    private readonly List<PlaceTile> _ghost = []; // the last answer's tiles, kept: an answer lasts until the next step
    private PlaceBuilding _shown; // the order the ghost shows, the one a click sends
    private PlaceRefusal? _refusal; // why it may not stand there, null where it may: the last answer's
    private bool _answered; // whether the ghost holds an answer yet
    private long _order; // the placement sent, as Send returned it: 0 for none
    private PlaceTile[] _placed = []; // the tiles of the placement sent, drawn until its tick runs

    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    // Messy's map view: its projection converts the pointer to tiles, and the tiles to the map's pixels.
    [Export]
    public NodePath Map { get; set; } = new("../Map");

    [Export]
    public Label? Message { get; set; }

    // The building it places, by the bake's handle.
    public EntryKey<BuildingEntry> Building { get; set; } = Buildings.Warehouse;

    public override void _Ready()
    {
        _host = GetNode<SimHost>(Host); // earlier in the tree: its session is made
        _map = GetNode<MapView>(Map);
    }

    // After the host's _Process, which stepped the session: the frame's ticks are in the snapshot.
    public override void _Process(double delta)
    {
        if (!_host.Running || _map.Size == 0)
            return;
        var session = _host.Session;
        if (session.Snapshot.Restarted)
            (_order, _placed, _answered) = (0, [], false); // a new game: the placement went with the game before
        // The placement sent, in the frame its tick ran: refused in this frame, or it stands, drawn by the map's views.
        if (_order != 0 && session.Snapshot.Ran.Contains(_order))
        {
            if (session.Snapshot.Rejected(_order, out PlaceRefusal why) && Message is { } message)
                message.Text = PlaceMessages.Of(why);
            (_order, _placed) = (0, []); // the sim's answer wins: taken back, or drawn as the map's own
        }

        // The ghost, asked again every frame: the pointer may have moved, and the frame's ticks changed the map.
        Take(); // the answer the step gave first, where answers come a frame late
        var pointer = GetLocalMousePosition();
        var (x, y) = _map.Projection.ScreenToTiles(pointer.X, pointer.Y);
        _askedFor = PlaceBuilding.Of(BakedContent.Data, Building, (int)Math.Floor(x), (int)Math.Floor(y));
        _asked = session.CanPlace(_askedFor.Building, _askedFor.X, _askedFor.Y);
        Take(); // ready at once, or by the next frame: until then, the last ghost is drawn
        QueueRedraw();
    }

    // The answer kept once it's ready, with the order it answers and its refusal, the worst of its tiles'.
    private void Take()
    {
        if (_asked == default || !_asked.Ready || !_asked.TryGet(out var tiles))
            return;
        _ghost.Clear();
        foreach (var tile in tiles)
            _ghost.Add(tile);
        _refusal = CanPlace.RefusalOf(tiles.Items, _host.Session.Map.ReadOnly);
        (_shown, _answered, _asked) = (_askedFor, true, default);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } || !_answered)
            return;
        if (_refusal is null)
        {
            var session = _host.Session;
            // It runs a tick or more later, the input delay counted: the sim checks it again then, on the map as it is.
            // Its tiles are drawn until then, among the session's pending placements.
            (_order, _placed) = (session.Send(_shown), [.. _ghost]);
        }
        else if (Message is { } message)
        {
            message.Text = PlaceMessages.Of(_refusal.Value); // nothing sent: the sim would refuse it
        }
        GetViewport().SetInputAsHandled();
    }

    public override void _Draw()
    {
        foreach (var tile in _placed)
            DrawTile(tile.X, tile.Y, Waiting);
        if (!_answered || _map.Size == 0)
            return;
        foreach (var tile in _ghost)
            DrawTile(tile.X, tile.Y, tile.Status == TileStatus.Free ? Fits : DoesNotFit);
    }

    // A tile's diamond, its corners projected from the sim's tiles to the map's pixels.
    private void DrawTile(int x, int y, Color color)
    {
        var projection = _map.Projection;
        DrawColoredPolygon(
            [
                projection.TilesToScreen(x, y).ToVector2(),
                projection.TilesToScreen(x + 1, y).ToVector2(),
                projection.TilesToScreen(x + 1, y + 1).ToVector2(),
                projection.TilesToScreen(x, y + 1).ToVector2(),
            ],
            color
        );
    }
}
#endregion

#region Refusals
/// <summary>What the player is told when a building may not stand where it was put.</summary>
internal static class PlaceMessages
{
    public static string Of(PlaceRefusal why) =>
        why switch
        {
            PlaceRefusal.OffMap => "It doesn't fit on the map there.",
            PlaceRefusal.NotBuildable => "You can't build on that ground.",
            PlaceRefusal.Blocked => "Something is in the way.",
            PlaceRefusal.NoSuchBuilding => "That building can't be built.",
            PlaceRefusal.ReadOnlyMap => "This map can't be edited.",
            _ => why.ToString(), // a reason added later is said by its name until it has its words
        };
}
#endregion
