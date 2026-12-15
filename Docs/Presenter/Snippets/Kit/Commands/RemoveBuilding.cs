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
    private QueryHandle<OnTile> _clicked; // what stands on the clicked tile, asked: kept while its answer waits
    private long _order; // the removal sent, as Send returned it: 0 for none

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
        _clicked = _host.Session.At((int)Math.Floor(x), (int)Math.Floor(y)); // what stands there
        // Answered at once, the click is ours when it's on a building; one whose answer is still to come is kept.
        if (!_clicked.Ready || Remove())
            GetViewport().SetInputAsHandled();
    }

    // After the host's _Process, which stepped the session: a click's answer that came with the step, then the
    // removal's, in the frame its tick ran: refused now, or gone.
    public override void _Process(double delta)
    {
        if (!_host.Running)
            return;
        _ = Remove();
        if (_host.Session.Snapshot.Restarted)
            _order = 0; // a new game: the order went with the game before, its number another order's now
        if (_order == 0 || !_host.Session.Snapshot.Ran.Contains(_order))
            return; // nothing sent, or its tick hasn't run yet
        if (_host.Session.Snapshot.Rejected(_order, out RemoveRefusal why) && Message is { } message)
            message.Text = RemoveMessages.Of(why);
        _order = 0; // answered: refused, or gone from the session's map, which the map view draws again
    }

    // The clicked tile's building removed once the answer has come, the answer read once: true when there was one.
    private bool Remove()
    {
        if (!_clicked.Ready || !_clicked.TryGet(out var answer))
            return false; // nothing asked, or not yet: the next frame has it
        _clicked = default;
        if (answer.IsEmpty || !answer[0].HasBuilding)
            return false; // off the map, or no building there: a tree or a unit isn't demolished
        var session = _host.Session;
        _order = session.Send(new RemoveBuilding(answer[0].Building));
        return true;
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
