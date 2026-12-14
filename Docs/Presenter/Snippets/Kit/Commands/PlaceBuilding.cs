using Godot;
using Loum.Authoring;
using Loum.GodotKit;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Presenter;

namespace Messy.Snippets;

#region Node
/// <summary>
/// A building's ghost under the pointer, each tile it would cover drawn green where it may and red where it may not,
/// checked every frame on the client by the rule the sim runs; a left click places it. The building placed is drawn
/// at once, before the sim answers, and taken back, saying why, when the sim refuses it.
/// </summary>
internal sealed partial class BuildingGhost : Node2D
{
    private static readonly Color Fits = new(0.3f, 0.9f, 0.3f, 0.5f);
    private static readonly Color DoesNotFit = new(0.9f, 0.2f, 0.2f, 0.5f);
    private static readonly Color Waiting = new(1, 1, 1, 0.5f);

    private SimHost _host = null!; // !: found in _Ready
    private MapView _map = null!; // !: found in _Ready
    private BuildingPlacement? _placement; // the rule over the session's copy of the map: one a session
    private PlaceBuilding _under; // the order for the tile under the pointer, checked this frame
    private bool _may; // whether the client's check lets it stand there
    private long _order; // the placement sent, as Send returned it: 0 for none
    private long _runsOn; // the tick it runs on
    private PlaceTile[] _placed = []; // the tiles of the placement sent, drawn until the sim answers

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
        if (_host.Running)
            _placement = new BuildingPlacement(_host.Session.Map, PlacementRules.Of(BakedContent.Data));
    }

    // After the host's _Process, which stepped the session: the frame's ticks are in the snapshot and the map.
    public override void _Process(double delta)
    {
        if (_placement is null || _map.Size == 0)
            return;
        var session = _host.Session;
        // The placement sent, once its tick has run: refused in this frame, or it stands, drawn by the map view.
        if (_order != 0 && session.Tick >= _runsOn)
        {
            if (session.Snapshot.Rejected(_order, out PlaceRefusal why) && Message is { } message)
                message.Text = PlaceMessages.Of(why);
            (_order, _placed) = (0, []); // the sim's answer wins: taken back, or drawn as the map's own
        }

        // The ghost, checked again every frame: the frame's ticks may have changed the map under it.
        var pointer = GetLocalMousePosition();
        var (x, y) = _map.Projection.ScreenToTiles(pointer.X, pointer.Y);
        _under = PlaceBuilding.Of(BakedContent.Data, Building, (int)Math.Floor(x), (int)Math.Floor(y));
        _may = _placement.CanPlace(_under.Building, _under.X, _under.Y);
        QueueRedraw();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } || _placement is null)
            return;
        if (_may)
        {
            var session = _host.Session;
            (_order, _runsOn) = (session.Send(_under), session.Tick + 1);
            _placed = _placement.Answer.Tiles.ToArray(); // the answer is refilled by the next frame's check
        }
        else if (_placement.Answer.Refusal is { } why && Message is { } message)
        {
            message.Text = PlaceMessages.Of(why); // nothing sent: the sim would refuse it
        }
        GetViewport().SetInputAsHandled();
    }

    public override void _Draw()
    {
        foreach (var tile in _placed)
            DrawTile(tile.X, tile.Y, Waiting);
        if (_placement is null || _map.Size == 0)
            return;
        foreach (var tile in _placement.Answer.Tiles)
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
