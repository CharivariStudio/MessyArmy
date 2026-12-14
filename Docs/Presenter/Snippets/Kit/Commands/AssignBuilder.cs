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

    // Asked on first use, the session running: the same number and channels after.
    private int? _builder; // the trait `builder`'s number: -1 when the data has none
    private Channel<Construction>? _sites; // the sites still to build
    private Channel<Position>? _positions;
    private long _order; // the order sent, as Send returned it: 0 for none
    private long _runsOn; // the tick it runs on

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
        var site = SiteAt((int)Math.Floor(x), (int)Math.Floor(y));
        if (site < 0)
        {
            Say("There's no site to build there.");
            return;
        }
        var session = _host.Session;
        (_order, _runsOn) = (
            session.Send(new AssignBuilder(snapshot.IdOf(unit), snapshot.IdOf(site))),
            session.Tick + 1
        );
        GetViewport().SetInputAsHandled();
    }

    // After the host's _Process, which stepped the session: once its tick has run, refused now, or the job started.
    public override void _Process(double delta)
    {
        if (_order == 0 || !_host.Running || _host.Session.Tick < _runsOn)
            return;
        if (_host.Session.Snapshot.Rejected(_order, out BuilderRefusal why))
            Say(BuilderMessages.Of(why));
        _order = 0; // answered: refused, or the unit is on its way to the site
    }

    // The site whose footprint covers tile (x, y), by its slot: a building that holds a Construction; -1 for none. Two
    // buildings share a point only when one stands on the other's free centre tile, which none of Messy's has.
    private int SiteAt(int x, int y)
    {
        var (map, snapshot) = (_host.Session.Map, _host.Session.Snapshot);
        var sites = _sites ??= snapshot.Component<Construction>();
        var positions = _positions ??= snapshot.Component<Position>();
        foreach (var placed in map.Placed)
        {
            if (map.Footprint(placed) is not { } footprint || !footprint.Cuts(x, y))
                continue;
            var point = new Position(placed.X, placed.Y);
            for (var slot = 0; slot < snapshot.Count; slot++)
            {
                if (sites.Has(slot) && positions.Has(slot) && positions.Current(slot) == point)
                    return slot;
            }
        }
        return -1;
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
