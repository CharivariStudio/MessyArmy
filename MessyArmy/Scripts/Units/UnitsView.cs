using System.Diagnostics.CodeAnalysis;
using Godot;
using Loum.GodotKit;
using Loum.Presentation;
using Messy.Game;

namespace Messy.Presenter;

/// <summary>
/// Messy's units (#104, #116): each a <see cref="UnitMarker"/> of its faction's look colour, at its position
/// interpolated in the sim's space between two ticks, then projected; eased as it sets off and as it stops, and
/// turning toward the way it walks at a bounded rate (#171, <see cref="DrawnMotion"/>); ordered by screen depth by
/// Godot's Y-sort, so a unit lower on screen is drawn over one above it. Left click selects the unit whose drawn disc
/// is under the pointer, the one in front where two overlap; right click sends the selected one to the point under the
/// pointer (<see cref="MoveUnit"/>, through the session's envelope), the projection's inverse giving its milli-tiles at
/// any zoom and pan. Reads the snapshot only.
/// </summary>
public sealed partial class UnitsView : Node2D
{
    private const float Radius = 0.35f; // a unit's disc, in tile heights

    private const int Track = DrawnTrack.Length;

    /// <summary>
    /// The longest ease, in ticks: past it, a unit setting off after a stand of two ticks and stopping a tick or two
    /// later, still the ease behind the sim, has no room left to ease out, and stops hard.
    /// </summary>
    public const float MostEase = 3;

    /// <summary>The ease a unit is drawn with unless set, in ticks: <see cref="Ease"/>'s default.</summary>
    public const float DefaultEase = 2;

    private MessySimHost? _host;
    private Isometric? _projection;
    private Color?[] _colors = []; // by template: its faction's look color, none for a template with no colored faction
    private ContentLooks? _looks; // the looks its colors were read from: a restart's new game has others (#403)
    private UnitMarker?[] _markers = []; // by slot, in slot order in the tree: none for a slot not checked yet
    private int _checked; // the slots below it have a marker
    private DrawnUnit[] _drawn = []; // by slot: where its marker is drawn along its track, and its heading
    private Position[] _tracks = []; // by slot, a DrawnTrack ring each
    private long[] _recorded = []; // by slot: the last tick its track holds
    private long _tick; // the ticks this view has seen run, the last one's position at (_tick mod Track)
    private SimTime _seen; // the snapshot's moment at the last tick seen
    private double _now; // the moment drawn: _tick − 1 + alpha, in ticks

    /// <summary>The host whose snapshot it draws.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../Sim");

    /// <summary>The map view, whose projection places the units.</summary>
    [Export]
    public NodePath Map { get; set; } = new("../Map");

    /// <summary>How fast a unit's drawn heading turns toward the way it walks, in degrees a second (#171).</summary>
    [Export(PropertyHint.Range, "0,1440,15")]
    public float TurnRate { get; set; } = 540;

    /// <summary>
    /// How long a unit's drawn pace takes to ease in as it sets off, and out as it stops, in the sim's ticks (#171); 0
    /// draws it at the sim's moment throughout, on the curve through its positions. At most <see cref="MostEase"/>.
    /// </summary>
    [Export(PropertyHint.Range, "0,3,0.25")]
    public float Ease { get; set; } = DefaultEase;

    /// <summary>
    /// The share of the tick the frame is drawn at, 0 to 1, instead of the host's clock's while set: for the smoke run,
    /// whose paused clock stands still, to draw a tick in several frames (#187).
    /// </summary>
    internal double? Phase { get; set; }

    /// <summary>The selected unit's slot, or -1.</summary>
    public int Selected { get; private set; } = -1;

    /// <summary>Whether it draws units: its sim runs and its map has a projection (its tile set didn't fail).</summary>
    [MemberNotNullWhen(true, nameof(_projection), nameof(_host))]
    public bool Shown => _projection is not null && _host is { Running: true };

    /// <summary>The map's projection: from <c>_Ready</c> on.</summary>
    public Isometric Projection =>
        _projection
        ?? throw new InvalidOperationException("The projection comes with the map: read it from _Ready on.");

    /// <inheritdoc/>
    public override void _Ready()
    {
        YSortEnabled = true; // each marker by its foot's depth, its children (a sprite, later) with it
        _host = GetNode<MessySimHost>(Host);
        var map = GetNode<MapView>(Map);
        if (map.Size == 0)
            return; // its sim or its tile set failed, and says so
        _projection = map.Projection;
        _looks = _host.Session.Looks;
        _colors = FactionColors(_looks);
        _seen = _host.Session.Snapshot.Time;
        _tick = Track; // so a track's first ticks are never before 0
        _now = _tick - 1 + (double)_host.Alpha;
        Check();
    }

    // Each template's color: its faction's look color (the template's `is`), one color a faction (#104).
    private static Color?[] FactionColors(ContentLooks looks)
    {
        var colors = new Color?[looks.Count];
        for (var template = 0; template < looks.Count; template++)
        {
            var faction = looks.ParentOf(template);
            if (faction != ContentLooks.None && looks.TryColor(faction, "color", out var color))
                colors[template] = new Color(color.Red / 255f, color.Green / 255f, color.Blue / 255f);
        }
        return colors;
    }

    // Each unit, once, as it gets its slot (slots are given in order, a unit's template never changes): a marker made
    // and placed. One whose faction has no color stops the game, loudly. Which color it should take instead is the
    // designer's question, not this view's.
    private void Check()
    {
        var snapshot = _host!.Session.Snapshot; // !: called once ready
        if (_markers.Length < snapshot.Count)
        {
            var length = Math.Max(snapshot.Count, _markers.Length * 2);
            Array.Resize(ref _markers, length);
            Array.Resize(ref _drawn, length);
            Array.Resize(ref _recorded, length);
            Array.Resize(ref _tracks, length * Track);
        }
        Span<Position> track = stackalloc Position[Track];
        for (; _checked < snapshot.Count; _checked++)
        {
            if (!snapshot.Templates.Has(_checked))
                continue; // gone already: nothing to draw
            var template = snapshot.Templates.Current(_checked);
            if (template == ContentLooks.None || _colors[template] is not { } color)
            {
                GD.PushError(
                    "A unit's faction has no `color` in its look: give every faction one in the data (Messy/Data/units.yaml)."
                );
                GetTree().Quit(1);
                return;
            }
            // Decision 474: a body's disc is the circle of its radius on the ground, a point's the disc it always was.
            var body = _host.Map.Radius(_host.KindOf(_checked)) / 1000f;
            var marker = new UnitMarker
            {
                Color = color,
                Radius = body > 0 ? body * Mathf.Sqrt2 * Projection.TileHeight : Radius * Projection.TileHeight,
                Squash = body > 0 ? 0.5f : 1,
                Visible = false, // until placed
            };
            AddChild(marker);
            _markers[_checked] = marker;
            // Its track standing where it's first placed, so it's drawn there and sets off from there; one not placed
            // yet starts its track once it is (Record).
            if (Placed(_checked))
            {
                _tracks.AsSpan(_checked * Track, Track).Fill(_host.Positions.Current(_checked));
                _recorded[_checked] = _tick;
            }
            _drawn[_checked] = DrawnUnit.Standing(_now, DrawnMotion.South);
            Place(_checked, track, 0, 0);
        }
    }

    // A restart's new game (#403): the selection was the game before's, its factions' colors may be others, and its
    // units are gone, their slots never given again: their markers freed.
    private void Restarted()
    {
        Selected = -1;
        _looks = _host!.Session.Looks; // !: shown once ready
        _colors = FactionColors(_looks);
        var templates = _host.Session.Snapshot.Templates;
        for (var slot = 0; slot < _checked; slot++)
        {
            if (_markers[slot] is not { } marker || templates.Has(slot))
                continue;
            marker.QueueFree();
            _markers[slot] = null;
        }
    }

    // Whether the unit in `slot` stands on the map: it has a position, and not the one of a unit not placed yet.
    private bool Placed(int slot) =>
        _host!.Positions.Has(slot) && _host.Positions.Current(slot) != Messy.Game.Position.Nowhere; // !: called once ready

    // Each unit's positions at the ticks run since the last frame, into its track (DrawnTrack.Record).
    private void Record()
    {
        var session = _host!.Session; // !: called once ready
        var time = session.Snapshot.Time;
        if (time == _seen)
            return;
        var ran = Math.Max(1, (long)Math.Round((time.Elapsed - _seen.Elapsed) / session.TickLength));
        var held = _tick; // the last tick the tracks hold
        _seen = time;
        _tick += ran;
        var positions = _host.Positions;
        for (var slot = 0; slot < _checked; slot++)
        {
            if (!positions.Has(slot))
                continue;
            _ = DrawnTrack.Record(
                _tracks.AsSpan(slot * Track, Track),
                ref _drawn[slot],
                ref _recorded[slot],
                held,
                _tick,
                positions.Previous(slot),
                positions.Current(slot)
            );
        }
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        using var zone = FrameProfile.Zone(this);
        if (!Shown)
            return;
        if (!ReferenceEquals(_host!.Session.Looks, _looks)) // !: shown once ready; new looks: a restart's new game
            Restarted();
        Record();
        var now = _tick - 1 + (Phase ?? _host.Alpha);
        var frame = Math.Max(now - _now, 0);
        _now = now;
        Check();
        Span<Position> track = stackalloc Position[Track];
        for (var slot = 0; slot < _checked; slot++)
            Place(slot, track, frame, delta);
    }

    // The unit's marker where the unit is drawn this frame, `frame` ticks on, its heading turned for `seconds`,
    // ringed if selected; hidden once the unit is gone. Its track is copied in order, oldest first, into `track`.
    private void Place(int slot, Span<Position> track, double frame, double seconds)
    {
        if (_markers[slot] is not { } marker)
            return;
        var shown = marker.Visible;
        marker.Visible = Placed(slot) && _host!.Session.Snapshot.Templates.Has(slot); // !: called once ready
        if (!marker.Visible)
            return;
        var first = _tick - Track + 1; // the tick of track[0]
        DrawnTrack.Order(_tracks.AsSpan(slot * Track, Track), _tick, track);
        ref var drawn = ref _drawn[slot];
        var unit = drawn with
        {
            Time = drawn.Time - first,
            Stop = drawn.Stop - first,
            PieceTick = drawn.PieceTick - first,
        };
        DrawnMotion.Advance(ref unit, track, _now - first, frame, Math.Clamp(Ease, 0, MostEase));
        if (frame > 0 && DrawnMotion.Travel(track, unit) is { } travel) // standing or paused, it keeps its heading
            unit.Heading = DrawnMotion.Turn(unit.Heading, travel, Mathf.DegToRad(TurnRate) * seconds);
        drawn = unit with { Time = unit.Time + first, Stop = unit.Stop + first, PieceTick = unit.PieceTick + first };
        var (x, y) = DrawnMotion.At(track, unit);
        var position = Projection.TilesToScreen(x, y).ToVector2();
        marker.Stride = shown ? position.DistanceTo(marker.Position) : 0; // none on (re)appearing
        marker.Position = position;
        marker.Facing = DrawnMotion.Facing(drawn.Heading);
        marker.Selected = slot == Selected;
    }

    /// <summary>The unit's position as drawn this frame, in the map's pixels: its marker's.</summary>
    /// <exception cref="ArgumentOutOfRangeException">No unit is drawn in that slot.</exception>
    public Vector2 At(int slot) =>
        (uint)slot < (uint)_checked && _markers[slot] is { } marker
            ? marker.Position
            : throw new ArgumentOutOfRangeException(nameof(slot), slot, "No unit is drawn in that slot.");

    /// <summary>
    /// The disc of the unit in <paramref name="slot"/>, in the map's pixels: its radius across the screen and its height
    /// over its width, 0.5 for a body flat on the ground (decision 474), what a click picks it by.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">No unit is drawn in that slot.</exception>
    public (float Radius, float Squash) Disc(int slot) =>
        (uint)slot < (uint)_checked && _markers[slot] is { } marker
            ? (marker.Radius, marker.Squash)
            : throw new ArgumentOutOfRangeException(nameof(slot), slot, "No unit is drawn in that slot.");

    /// <summary>The way the unit in <paramref name="slot"/> faces on screen, for its sprite.</summary>
    /// <exception cref="ArgumentOutOfRangeException">No unit is drawn in that slot.</exception>
    public ScreenDirection Facing(int slot) =>
        (uint)slot < (uint)_checked && _markers[slot] is { } marker
            ? marker.Facing
            : throw new ArgumentOutOfRangeException(nameof(slot), slot, "No unit is drawn in that slot.");

    /// <inheritdoc/>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true } || !Shown)
            return;
        var click = (InputEventMouseButton)MakeInputLocal(@event); // in the map's pixels, through the camera
        switch (click.ButtonIndex)
        {
            case MouseButton.Left:
                Selected = UnitAt(click.Position);
                GetViewport().SetInputAsHandled();
                break;
            case MouseButton.Right when Selected >= 0:
                Send(Selected, click.Position);
                GetViewport().SetInputAsHandled();
                break;
        }
    }

    /// <summary>
    /// Each move a right click sent, its number and its point, as it's sent: the move flags hear of an order run in the
    /// frame it was sent, never pending when they read (#407).
    /// </summary>
    internal event Action<long, Position>? Sent;

    /// <summary>
    /// Sends the unit in <paramref name="slot"/> to <paramref name="point"/>, in the map's pixels, converted once to
    /// milli-tiles, as a right click does: the smoke run sends one off the map this way.
    /// </summary>
    internal void Send(int slot, Vector2 point)
    {
        var session = _host!.Session; // !: input reaches it once ready
        var (x, y) = Projection.ScreenToMilliTiles(point.X, point.Y);
        var to = new Position(x, y);
        Sent?.Invoke(session.Send(new MoveUnit(session.Snapshot.IdOf(slot), to)), to);
    }

    // The unit whose drawn disc holds the point, the one in front where several do, or -1. In front is what Godot's
    // Y-sort draws last: the lowest foot on screen, and of two at the same depth the later in the tree, the later slot.
    private int UnitAt(Vector2 point)
    {
        var picked = -1;
        var depth = float.NegativeInfinity;
        for (var slot = 0; slot < _checked; slot++)
        {
            if (_markers[slot] is { Visible: true } marker && marker.Holds(point) && marker.Position.Y >= depth)
                (picked, depth) = (slot, marker.Position.Y);
        }
        return picked;
    }
}
