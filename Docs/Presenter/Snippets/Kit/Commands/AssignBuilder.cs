using Godot;
using Loum.GodotKit;
using Loum.Presentation;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Presenter;

namespace Messy.Snippets;

#region Node
/// <summary>
/// With a builder selected, B sets it to build the site under the pointer; an order the sim refuses is said on screen.
/// </summary>
internal sealed partial class BuildOrders : Node2D
{
    private SimHost _host = null!; // !: found in _Ready
    private UnitsView _units = null!; // !: found in _Ready

    private int? _builder; // the trait `builder`'s number, asked on first use, the session running: -1 when none
    private int _unit = -1; // the builder B was pressed for, by its slot
    private QueryHandle<OnTile> _pointed; // what stands on the tile under the pointer, asked: kept while it waits
    private long _order; // the order sent, as Send returned it: 0 for none

    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    // Messy's units view: it holds the selection (a left click) and the map's projection.
    [Export]
    public NodePath Units { get; set; } = new("../Units");

    [Export]
    public Label? Message { get; set; }

    public override void _Ready()
    {
        _host = GetNode<SimHost>(Host);
        _units = GetNode<UnitsView>(Units);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.B } || !_units.Shown)
            return;
        var unit = _units.Selected;
        var snapshot = _host.Session.Snapshot;
        _builder ??= snapshot.Traits.Of(Traits.Builder);
        if (unit < 0 || !snapshot.Traits.Has(unit, _builder.Value))
        {
            Say("Select a builder first.");
            return;
        }
        var pointer = GetLocalMousePosition(); // in the map's pixels
        var (x, y) = _units.Projection.ScreenToTiles(pointer.X, pointer.Y);
        (_unit, _pointed) = (unit, _host.Session.At((int)Math.Floor(x), (int)Math.Floor(y))); // what stands there
        Build(); // at once when the answer is ready, else after the next step
        GetViewport().SetInputAsHandled();
    }

    // After the host's _Process, which stepped the session: a pointed tile's answer that came with the step, then the
    // order's, in the frame its tick ran: refused now, or the job started.
    public override void _Process(double delta)
    {
        if (!_host.Running)
            return;
        Build();
        if (_host.Session.Snapshot.Restarted)
            _order = 0; // a new game: the order went with the game before, its number another order's now
        if (_order == 0 || !_host.Session.Snapshot.Ran.Contains(_order))
            return; // nothing sent, or its tick hasn't run yet
        if (_host.Session.Snapshot.Rejected(_order, out BuilderRefusal why))
            Say(BuilderMessages.Of(why));
        _order = 0; // answered: refused, or the unit is on its way to the site
    }

    // The builder sent to the site under the pointer once the answer has come, the answer read once.
    private void Build()
    {
        if (!_pointed.Ready || !_pointed.TryGet(out var answer))
            return; // nothing asked, or not yet: the next frame has it
        _pointed = default;
        if (answer.IsEmpty || !answer[0].Site)
        {
            Say("There's no site to build there."); // off the map, no building, or one built already
            return;
        }
        var session = _host.Session;
        _order = session.Send(new AssignBuilder(session.Snapshot.IdOf(_unit), answer[0].Building));
    }

    private void Say(string text)
    {
        if (Message is { } message)
            message.Text = text;
    }
}
#endregion

#region Refusals
/// <summary>What the player is told when the sim refuses a build order.</summary>
internal static class BuilderMessages
{
    public static string Of(BuilderRefusal why) =>
        why switch
        {
            BuilderRefusal.NoSuchUnit => "That unit is gone.",
            BuilderRefusal.NotABuilder => "That unit can't build.",
            BuilderRefusal.NoSuchSite => "That site is gone.",
            BuilderRefusal.Unreachable => "The builder has no way to the site.",
            BuilderRefusal.AlreadyBuilt => "That's built already.",
            _ => why.ToString(), // a reason added later is said by its name until it has its words
        };
}
#endregion
