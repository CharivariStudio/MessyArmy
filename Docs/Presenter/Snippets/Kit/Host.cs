using Godot;
using Loum.GodotKit;
using Loum.Presentation;
using Messy.Content;
using Messy.Game;

namespace Messy.Snippets;

#region Host
/// <summary>The game's sim in Godot: a new game's session, which the kit's host steps every frame.</summary>
internal sealed partial class GameHost : SimHost
{
    // Once, from the host's _Ready, with the seed: the inspector's, or `-- --seed 7` on Godot's command line; and on
    // the host's Thread: the inspector's, or a worker with `-- --worker`.
    protected override SimSession Start(ulong seed)
    {
        var game = MessyGame.New(BakedContent.Data, seed, Factions.Goblin, Factions.Orc);
        // The session owns the sim; the host disposes of it when it leaves the tree.
        return new SimSession(game.Sim, thread: Thread);
    }
}
#endregion

#region View
/// <summary>The units as dots, drawn from the snapshot the host built this frame.</summary>
internal sealed partial class DotsView : Node2D
{
    private SimHost _host = null!; // !: found in _Ready
    private Isometric _projection = null!; // !: made in _Ready
    private Channel<Position>? _positions;

    // The host, by its path from this node: its parent unless set.
    [Export]
    public NodePath Host { get; set; } = new("..");

    // The map's tiles, whose tile set sets the tile size, there and nowhere else.
    [Export]
    public NodePath Map { get; set; } = new("../Map");

    public override void _Ready()
    {
        _host = GetNode<SimHost>(Host);
        _projection = new Isometric(GetNode<TileMapLayer>(Map).TileSet.TileSize.X); // as wide as its tiles
    }

    // The host's _Process has run first: the frame's ticks are in the snapshot.
    public override void _Process(double delta) => QueueRedraw();

    public override void _Draw()
    {
        if (!_host.Running)
            return; // its sim failed to start, or stopped: said in the output
        var snapshot = _host.Session.Snapshot;
        _positions ??= snapshot.Component<Position>(); // asked once, the same channel every frame after
        for (var slot = 0; slot < snapshot.Count; slot++)
        {
            if (!_positions.Has(slot))
                continue;
            var (before, now) = (_positions.Previous(slot), _positions.Current(slot));
            var at = _projection.TilesToScreen(
                Space.Tiles(before.X, now.X, _host.Alpha),
                Space.Tiles(before.Y, now.Y, _host.Alpha)
            );
            DrawCircle(new Vector2((float)at.X, (float)at.Y), 8, Colors.White);
        }
    }
}
#endregion

#region ProfiledView
/// <summary>A view whose frame shows in the profiler as <c>CountView._Process</c>.</summary>
internal sealed partial class CountView : Label
{
    private SimHost _host = null!; // !: found in _Ready
    private int _shown = -1;

    public override void _Ready() => _host = GetParent<SimHost>();

    public override void _Process(double delta)
    {
        // First, so the zone holds the whole method; nothing outside the profiling build.
        using var zone = FrameProfile.Zone(this);
        if (!_host.Running || _host.Session.Snapshot.Count == _shown)
            return;
        _shown = _host.Session.Snapshot.Count;
        Text = $"{_shown} slots";
    }
}
#endregion
