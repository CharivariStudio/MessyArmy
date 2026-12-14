using Godot;
using Loum.GodotKit;
using Messy.Game;
using Messy.Presenter;

namespace Messy.Snippets;

#region Node
/// <summary>
/// A right click sends the selected unit to the point under the pointer; a refused order is said on screen. It takes
/// the units view's own right click over: put it after the units view in the scene, since Godot hands unhandled input
/// to the last node first, and the units view would otherwise send the move itself.
/// </summary>
internal sealed partial class MoveOrders : Node2D
{
    private SimHost _host = null!; // !: found in _Ready
    private UnitsView _units = null!; // !: found in _Ready
    private long _order; // the last order sent, as Send returned it: 0 for none
    private long _runsOn; // the tick it runs on

    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    // Messy's units view: it holds the selection (a left click) and the map's projection.
    [Export]
    public NodePath Units { get; set; } = new("../Units");

    // Where a refusal is said.
    [Export]
    public Label? Message { get; set; }

    public override void _Ready()
    {
        _host = GetNode<SimHost>(Host);
        _units = GetNode<UnitsView>(Units);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
            return;
        if (!_units.Shown || _units.Selected < 0)
            return; // no game running, or no unit selected
        var click = (InputEventMouseButton)MakeInputLocal(@event); // in the map's pixels, through the camera
        var (x, y) = _units.Projection.ScreenToMilliTiles(click.Position.X, click.Position.Y);
        var session = _host.Session;
        _order = session.Send(new MoveUnit(session.Snapshot.IdOf(_units.Selected), new Position(x, y)));
        _runsOn = session.Tick + 1;
        GetViewport().SetInputAsHandled();
    }

    // After the host's _Process, earlier in the tree, which stepped the session: the frame's ticks are in the snapshot.
    public override void _Process(double delta)
    {
        if (_order == 0 || !_host.Running || _host.Session.Tick < _runsOn)
            return; // nothing sent, or its tick hasn't run yet
        if (_host.Session.Snapshot.Rejected(_order, out MoveRefusal why) && Message is { } message)
            message.Text = MoveMessages.Of(why);
        _order = 0; // answered: refused, or it ran and the unit sets off once its route is found
    }
}
#endregion

#region Refusals
/// <summary>What the player is told when the sim refuses a move.</summary>
internal static class MoveMessages
{
    public static string Of(MoveRefusal why) =>
        why switch
        {
            MoveRefusal.OffMap => "That's off the map.",
            MoveRefusal.NoWalkableTile => "There's nowhere this unit can walk.",
            MoveRefusal.NoSuchUnit => "That unit is gone.",
            MoveRefusal.NotMobile => "That unit can't move.",
            MoveRefusal.Unreachable => "There's no way there.",
            _ => why.ToString(), // a reason added later is said by its name until it has its words
        };
}
#endregion
