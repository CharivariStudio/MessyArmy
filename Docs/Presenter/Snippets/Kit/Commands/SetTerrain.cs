using Godot;
using Loum.Authoring;
using Loum.GodotKit;
using Messy.Content;
using Messy.Game;
using Messy.Presenter;

namespace Messy.Snippets;

#region Node
/// <summary>
/// A terrain brush: while the left button is held, each tile the pointer crosses is turned to the brush's terrain, an
/// edit a tile; the edits the sim refuses are said on screen.
/// </summary>
internal sealed partial class TerrainBrush : Node2D
{
    private SimHost _host = null!; // !: found in _Ready
    private MapView _map = null!; // !: found in _Ready
    private bool _painting;
    private (int X, int Y) _last = (-1, -1); // the tile just painted in this stroke

    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    // Messy's map view: its projection converts the pointer to tiles.
    [Export]
    public NodePath Map { get; set; } = new("../Map");

    [Export]
    public Label? Message { get; set; }

    // The terrain it paints, by the bake's handle.
    public EntryKey<TerrainEntry> Terrain { get; set; } = Terrains.Rock;

    public override void _Ready()
    {
        _host = GetNode<SimHost>(Host);
        _map = GetNode<MapView>(Map);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
            (_painting, _last) = (button.Pressed, (-1, -1)); // a stroke starts, or ends
        else if (@event is InputEventMouseMotion motion && !motion.ButtonMask.HasFlag(MouseButtonMask.Left))
            _painting = false; // released where this node didn't hear it, over a control say
        if (!_painting || _map.Size == 0 || @event is not InputEventMouse)
            return;
        var pointer = ((InputEventMouse)MakeInputLocal(@event)).Position; // in the map's pixels
        var (x, y) = _map.Projection.ScreenToTiles(pointer.X, pointer.Y);
        var tile = (X: (int)Math.Floor(x), Y: (int)Math.Floor(y));
        var map = _host.Session.Map;
        if (tile == _last || map.ReadOnly || (uint)tile.X >= (uint)map.Width || (uint)tile.Y >= (uint)map.Height)
            return; // the tile just painted; or a map that can't be edited, or off it: the sim would refuse it
        _last = tile;
        _host.Session.Send(SetTerrain.Of(BakedContent.Data, Terrain, tile.X, tile.Y, 1, 1));
        GetViewport().SetInputAsHandled();
    }

    // After the host's _Process, which stepped the session: every edit refused in the frame's ticks.
    public override void _Process(double delta)
    {
        if (!_host.Running || Message is not { } message)
            return;
        foreach (var rejection in _host.Session.Snapshot.Rejections)
        {
            if (rejection.Is(out TerrainRefusal why))
                message.Text = TerrainMessages.Of(why);
        }
    }
}
#endregion

#region Refusals
/// <summary>What the player is told when the sim refuses an edit of the map.</summary>
internal static class TerrainMessages
{
    public static string Of(TerrainRefusal why) =>
        why switch
        {
            TerrainRefusal.OffMap => "That's off the map.",
            TerrainRefusal.NoSuchTerrain => "This terrain is gone from the game's data.",
            TerrainRefusal.ReadOnlyMap => "This map can't be edited.",
            _ => why.ToString(), // a reason added later is said by its name until it has its words
        };
}
#endregion
