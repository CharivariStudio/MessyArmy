using Godot;
using Loum.GodotKit;
using Loum.Presentation;
using Messy.Content;
using Messy.Game.Commands;

namespace Messy.Snippets;

#region SendFor
/// <summary>
/// A building placed by a call from the UI, its outline drawn until the sim answers. The callback is given this node,
/// and skipped when the node was freed before the answer came: a closed menu, a scene left.
/// </summary>
internal sealed partial class PlaceOnClick : Node2D
{
    private SimHost _host = null!; // !: found in _Ready
    private (int X, int Y)? _placed; // the outline drawn while its placement waits

    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    [Export]
    public Label? Message { get; set; }

    public override void _Ready() => _host = GetNode<SimHost>(Host);

    public void Place(int x, int y)
    {
        _placed = (x, y);
        QueueRedraw();
        var order = PlaceBuilding.Of(BakedContent.Data, Buildings.Warehouse, x, y);
        _host.Session.SendFor(this, order, static (node, outcome) => node.Answered(outcome));
    }

    // At the end of the step whose snapshot shows the outcome, while this node lives.
    private void Answered(CommandOutcome outcome)
    {
        _placed = null; // ran: the map's views draw it now; refused, or dropped by a new game: taken back
        QueueRedraw();
        if (outcome.Is(out PlaceRefusal why) && Message is { } message)
            message.Text = PlaceMessages.Of(why);
    }

    public override void _Draw()
    {
        if (_placed is { } at)
            DrawOutline(at.X, at.Y); // its tiles, as the building's ghost draws them
    }

    private static void DrawOutline(int x, int y) => _ = (x, y);
}
#endregion
