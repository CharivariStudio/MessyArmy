using Godot;
using Loum.GodotKit;
using Loum.Presentation;
using Messy.Game;

namespace Messy.Presenter;

/// <summary>
/// The move flags (#407): a flag where each move order sent goes, drawn from the frame it's sent until the frame its
/// tick runs, from the session's pending orders (<c>SimSession.Pending</c>), so a right click shows at once though the
/// sim takes the order a tick or more later; one the sim refuses leaves a red cross there for a moment, its reason by
/// name. The flag is the order, not where the unit will stop: the unit's route, and the snapshot, are the sim's answer
/// (a goal on a blocked sub-tile is moved, decision 454). Reads the session only, and hears from the units view each
/// move it sends, so a move sent and run within one frame, never pending when this view reads, still has its cross.
/// </summary>
public sealed partial class MoveFlags : Node2D
{
    // How long a refused order's cross shows, in seconds.
    private const double RefusedFor = 1.5;

    private static readonly Color Pole = new(0.95f, 0.95f, 0.9f);
    private static readonly Color Pennant = new(1, 0.82f, 0.2f);
    private static readonly Color Cross = new(0.95f, 0.25f, 0.2f);

    // The moves it knows still to answer: those pending as the last frame read them, then those the units view sent
    // since; each frame's rejections are matched against them before they're read again.
    private readonly List<(long Sequence, Position To)> _flags = [];
    private readonly List<(Position At, string Why, double Left)> _refused = []; // the crosses still showing
    private MessySimHost? _host;
    private UnitsView? _units;
    private ContentLooks? _looks; // the game the flags are of: a restart's new game has other looks (#403)

    /// <summary>The host whose session it reads.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    /// <summary>The units view, whose projection places the flags and which says each move it sends.</summary>
    [Export]
    public NodePath Units { get; set; } = new("../Units");

    /// <summary>
    /// The flags drawn, each order's number and point, for the smoke run: the moves pending as the last frame read
    /// them, and those the units view sent since.
    /// </summary>
    internal IReadOnlyList<(long Sequence, Position To)> Flags => _flags;

    /// <summary>The reasons of the crosses showing, for the smoke run.</summary>
    internal string[] Refused
    {
        get
        {
            var reasons = new string[_refused.Count];
            for (var i = 0; i < reasons.Length; i++)
                reasons[i] = _refused[i].Why;
            return reasons;
        }
    }

    /// <summary>Finds the host and the units view, and listens for the moves the units view sends.</summary>
    public override void _Ready()
    {
        _host = GetNode<MessySimHost>(Host);
        _units = GetNode<UnitsView>(Units);
        _units.Sent += Heard;
    }

    /// <summary>Stops listening to the units view, which may outlive it.</summary>
    public override void _ExitTree()
    {
        if (_units is not null)
            _units.Sent -= Heard;
    }

    // A move the units view sent: known before the frame's step, which may run it before this view reads.
    private void Heard(long sequence, Position to) => _flags.Add((sequence, to));

    /// <summary>
    /// After the host has stepped the session: a cross for each move it knew of whose order the sim refused, the
    /// crosses aged, and the flags read again from the pending moves.
    /// </summary>
    public override void _Process(double delta)
    {
        using var zone = FrameProfile.Zone(this);
        if (_host is not { Running: true } || _units is not { Shown: true })
            return;
        var session = _host.Session;
        if (!ReferenceEquals(session.Looks, _looks)) // a new game: what was shown was the game before's
        {
            _looks = session.Looks;
            _refused.Clear();
            _flags.Clear(); // the game before's numbers: the new game's rejections name other orders by them
        }
        for (var i = _refused.Count - 1; i >= 0; i--)
        {
            var (at, why, left) = _refused[i];
            if (left <= delta)
                _refused.RemoveAt(i);
            else
                _refused[i] = (at, why, left - delta);
        }
        foreach (var rejection in session.Snapshot.Rejections)
        {
            if (!rejection.Is(out MoveRefusal _))
                continue; // another command's: its own view says it
            foreach (var (sequence, to) in _flags)
            {
                if (sequence == rejection.Sequence)
                    _refused.Add((to, rejection.Name, RefusedFor));
            }
        }
        _flags.Clear();
        foreach (var order in session.Pending<MoveUnit>())
            _flags.Add((order.Sequence, order.Command.To));
        QueueRedraw();
    }

    /// <summary>Draws a flag at each pending move's point, a fading cross and its reason at each refused one.</summary>
    public override void _Draw()
    {
        using var zone = FrameProfile.Zone(this);
        if (_units is not { Shown: true })
            return;
        var projection = _units.Projection;
        var height = projection.TileHeight;
        foreach (var (_, to) in _flags)
        {
            var foot = projection.TilesToScreen(Space.Tiles(to.X), Space.Tiles(to.Y)).ToVector2();
            var top = foot + new Vector2(0, -0.9f * height);
            DrawLine(foot, top, Pole, 2);
            DrawColoredPolygon(
                [top, top + new Vector2(0.45f * height, 0.15f * height), top + new Vector2(0, 0.3f * height)],
                Pennant
            );
        }
        var font = ThemeDB.FallbackFont;
        foreach (var (at, why, left) in _refused)
        {
            var color = Cross with { A = (float)(left / RefusedFor) };
            var centre = projection.TilesToScreen(Space.Tiles(at.X), Space.Tiles(at.Y)).ToVector2();
            var arm = new Vector2(0.25f * height, 0.125f * height);
            DrawLine(centre - arm, centre + arm, color, 3);
            DrawLine(centre + new Vector2(-arm.X, arm.Y), centre + new Vector2(arm.X, -arm.Y), color, 3);
            DrawString(
                font,
                centre + new Vector2(-2 * height, -0.4f * height),
                why,
                HorizontalAlignment.Center,
                4 * height,
                14,
                color
            );
        }
    }
}
