using Godot;
using Loum.GodotKit;
using Loum.Presentation;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Presenter;

namespace Messy.Snippets;

#region Node
/// <summary>
/// A demolish tool: a left click on a building removes it, a site still to build or one built; a removal the sim
/// refuses is said on screen.
/// </summary>
internal sealed partial class DemolishTool : Node2D
{
    private SimHost _host = null!; // !: found in _Ready
    private MapView _map = null!; // !: found in _Ready
    private Channel<Position>? _positions; // asked on first use, the session running: the same channels after
    private Channel<Mobile>? _mobiles;
    private long _order; // the removal sent, as Send returned it: 0 for none
    private long _runsOn; // the tick it runs on

    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    [Export]
    public NodePath Map { get; set; } = new("../Map");

    [Export]
    public Label? Message { get; set; }

    public override void _Ready()
    {
        _host = GetNode<SimHost>(Host);
        _map = GetNode<MapView>(Map);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } || _map.Size == 0)
            return;
        var click = (InputEventMouseButton)MakeInputLocal(@event); // in the map's pixels, through the camera
        var (x, y) = _map.Projection.ScreenToTiles(click.Position.X, click.Position.Y);
        var building = BuildingAt((int)Math.Floor(x), (int)Math.Floor(y));
        if (building < 0)
            return; // no building there: the click is someone else's
        var session = _host.Session;
        (_order, _runsOn) = (session.Send(new RemoveBuilding(session.Snapshot.IdOf(building))), session.Tick + 1);
        GetViewport().SetInputAsHandled();
    }

    // After the host's _Process, which stepped the session: once its tick has run, refused now, or gone.
    public override void _Process(double delta)
    {
        if (_order == 0 || !_host.Running || _host.Session.Tick < _runsOn)
            return;
        if (_host.Session.Snapshot.Rejected(_order, out RemoveRefusal why) && Message is { } message)
            message.Text = RemoveMessages.Of(why);
        _order = 0; // answered: refused, or gone from the session's map, which the map view draws again
    }

    // The building whose footprint covers tile (x, y), by its slot; -1 for none. It stands among the map's objects at
    // its point, and its entity at that same point; a tree or a boulder has no slot, and a unit walks. Two buildings
    // share a point only when one stands on the other's free centre tile, which none of Messy's has: the first is taken.
    private int BuildingAt(int x, int y)
    {
        var session = _host.Session;
        var positions = _positions ??= session.Snapshot.Component<Position>();
        var mobiles = _mobiles ??= session.Snapshot.Component<Mobile>();
        foreach (var placed in session.Map.Placed)
        {
            if (session.Map.Footprint(placed) is not { } footprint || !footprint.Cuts(x, y))
                continue;
            var point = new Position(placed.X, placed.Y);
            for (var slot = 0; slot < session.Snapshot.Count; slot++)
            {
                if (positions.Has(slot) && positions.Current(slot) == point && !mobiles.Has(slot))
                    return slot;
            }
        }
        return -1;
    }
}
#endregion

#region Refusals
/// <summary>What the player is told when the sim refuses to remove a building.</summary>
internal static class RemoveMessages
{
    public static string Of(RemoveRefusal why) =>
        why switch
        {
            RemoveRefusal.NoSuchBuilding => "That building is gone already.",
            RemoveRefusal.ReadOnlyMap => "This map can't be edited.",
            _ => why.ToString(), // a reason added later is said by its name until it has its words
        };
}
#endregion
