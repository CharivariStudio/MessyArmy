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
/// (a goal on a blocked sub-tile is moved, decision 454). Reads the session only.
/// </summary>
public sealed partial class MoveFlags : Node2D
{
    // How long a refused order's cross shows, in seconds.
    private const double RefusedFor = 1.5;

    private static readonly Color Pole = new(0.95f, 0.95f, 0.9f);
    private static readonly Color Pennant = new(1, 0.82f, 0.2f);
    private static readonly Color Cross = new(0.95f, 0.25f, 0.2f);

    private readonly List<(long Sequence, Position To)> _pending = []; // the pending moves as this frame read them
    private readonly List<(Position At, string Why, double Left)> _refused = []; // the crosses still showing
    private MessySimHost? _host;
    private UnitsView? _units;
    private ContentLooks? _looks; // the game the crosses are of: a restart's new game has other looks (#403)

    /// <summary>The host whose session it reads.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    /// <summary>The units view, whose projection places the flags.</summary>
    [Export]
    public NodePath Units { get; set; } = new("../Units");

    /// <summary>Where the flags of the last draw stand, in milli-tiles, for the smoke run, which sees no screen.</summary>
    internal IReadOnlyList<(long Sequence, Position To)> Flags => _pending;

    /// <summary>The reasons of the crosses showing, for the smoke run.</summary>
    internal IEnumerable<string> Refused
    {
        get
        {
            foreach (var (_, why, _) in _refused)
                yield return why;
        }
    }

    /// <summary>Finds the host and the units view.</summary>
    public override void _Ready()
    {
        _host = GetNode<MessySimHost>(Host);
        _units = GetNode<UnitsView>(Units);
    }

    /// <summary>
    /// After the host has stepped the session: a cross for each flag of the frame before whose order the sim refused,
    /// the crosses aged, and the flags read again from the pending moves.
    /// </summary>
    public override void _Process(double delta)
    {
        if (_host is not { Running: true } || _units is not { Shown: true })
            return;
        var session = _host.Session;
        if (!ReferenceEquals(session.Looks, _looks)) // a new game: what was shown was the game before's
        {
            _looks = session.Looks;
            _refused.Clear();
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
            foreach (var (sequence, to) in _pending)
            {
                if (sequence == rejection.Sequence)
                    _refused.Add((to, rejection.Name, RefusedFor));
            }
        }
        _pending.Clear();
        foreach (var order in session.Pending<MoveUnit>())
            _pending.Add((order.Sequence, order.Command.To));
        QueueRedraw();
    }

    /// <summary>Draws a flag at each pending move's point, and a fading cross with its reason at each refused one.</summary>
    public override void _Draw()
    {
        if (_units is not { Shown: true })
            return;
        var projection = _units.Projection;
        var height = projection.TileHeight;
        foreach (var (_, to) in _pending)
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
