using Godot;
using Loum;
using Loum.GodotKit;
using Loum.Presentation;

namespace Messy.Presenter;

/// <summary>
/// The objects standing on the map (#131, decisions 437 and 444), trunks, boulders and buildings: each its scene, from
/// the one table of a map object's key to its scene (<see cref="ObjectScenes"/>), placed where it stands, to the
/// milli-tile, and its placeholder drawn on what it blocks there, its footprint worked out from its kind's shapes in
/// the map's facts. Read from the answer to <c>PlacedOf</c> (decision 517, amended), asked as it starts and again when
/// the snapshot's map changes say an object was placed or taken off: an object new to the answer gets its scene, one
/// gone from it loses its own, the others kept. A child of the units' node, Y-sorted with them, so a unit walking
/// behind a boulder is drawn behind it. A restart's new game (#403) brings new facts: every marker goes, the objects
/// asked anew. Nothing here reaches the sim.
/// </summary>
public sealed partial class ObjectsView : Node2D
{
    private MessySimHost? _host;
    private MapView? _view;
    private PackedScene?[] _scenes = []; // each kind's, by its place
    private readonly List<(MapPlacement At, MapObjectMarker? Marker)> _markers = []; // the map's placed, as answered
    private long _edits = -1; // the map's changes when its objects were last asked: -1 asks at once
    private QueryHandle<MapPlacement> _asked; // the last ask, while its answer is still to be taken: default for none
    private MapFacts? _facts; // the facts its scenes were read from: a restart's new game has others (#403)

    // What Follow matches an answer against, kept and reused: the markers before it, the first of each point and kind
    // among them, and for each the next of the same point and kind, -1 for none.
    private (MapPlacement At, MapObjectMarker? Marker)[] _before = [];
    private int[] _next = [];
    private readonly Dictionary<MapPlacement, int> _first = [];

    /// <summary>The host whose map it draws.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../../Sim");

    /// <summary>The map view, whose projection places the objects.</summary>
    [Export]
    public NodePath Map { get; set; } = new("../../Map");

    /// <summary>How many map objects it placed: what the smoke run checks against the map's.</summary>
    public int Placed { get; private set; }

    /// <summary>True while it waits for the answer to its ask: what the smoke run waits on.</summary>
    internal bool Asking => _asked != default;

    /// <inheritdoc/>
    public override void _Ready()
    {
        YSortEnabled = true; // its children sorted with the units', its parent's
        var host = GetNode<MessySimHost>(Host);
        var view = GetNode<MapView>(Map);
        if (view.Size == 0)
            return; // its sim or its tile set failed, and says so
        (_host, _view) = (host, view);
        Read(host.Map);
        _Process(0); // the objects asked at once, placed now when the answer comes in the same frame
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        using var zone = FrameProfile.Zone(this);
        if (_host is not { Running: true })
            return;
        // Decision 517: the answer the step gave first, then asked again when the frame's ticks changed the map; then
        // the answer given at once. A restart's new game (#403) has new facts: every marker freed, its objects asked.
        if (!ReferenceEquals(_host.Map, _facts))
            Read(_host.Map);
        Take();
        if (MapView.AskAgain(_host.Session.Snapshot.Map, ref _edits, objects: true))
            _asked = _host.Session.PlacedOf();
        Take();
    }

    // The map's facts read: each kind's scene. A restart's new map (#403) may number its kinds and shape them
    // otherwise: every marker of the map before freed, and its objects asked anew.
    private void Read(MapFacts map)
    {
        _facts = map;
        _scenes = Scenes(map);
        foreach (var (_, marker) in _markers)
            marker?.QueueFree();
        _markers.Clear();
        Placed = 0;
        (_edits, _asked) = (-1, default);
    }

    // The objects kept once their answer has come; asked again when a step outside the frame let the ask go unread.
    private void Take()
    {
        if (_asked == default || _asked.Waiting)
            return;
        if (!_asked.Ready)
        {
            _asked = _host!.Session.PlacedOf(); // !: asked once running
            if (!_asked.Ready)
                return;
        }
        _ = _asked.TryGet(out var placed); // ready: it has its answer
        _asked = default;
        Follow(placed.Items);
    }

    // The markers made to be `placed`, in its order: each one already standing kept, the first of its point and kind
    // for each, each one new made, each one gone freed. A pass over the objects, its buffers grown once and reused.
    private void Follow(ReadOnlySpan<MapPlacement> placed)
    {
        var count = _markers.Count;
        if (_before.Length < count)
            (_before, _next) = (new (MapPlacement, MapObjectMarker?)[count * 2], new int[count * 2]);
        _first.Clear();
        for (var i = count - 1; i >= 0; i--) // backwards: each point's first marker found first in its chain
        {
            _before[i] = _markers[i];
            _next[i] = _first.TryGetValue(_before[i].At, out var after) ? after : -1;
            _first[_before[i].At] = i;
        }
        _markers.Clear();
        foreach (var at in placed)
        {
            if (_first.TryGetValue(at, out var standing) && standing >= 0)
            {
                _markers.Add(_before[standing]);
                _first[at] = _next[standing]; // the next of its point and kind, for the next one answered there
            }
            else
            {
                _markers.Add((at, Made(at)));
            }
        }
        foreach (var gone in _first.Values) // what no answered object took, each chain from its first left
        {
            for (var i = gone; i >= 0; i = _next[i])
            {
                if (_before[i].Marker is not { } marker)
                    continue;
                marker.QueueFree();
                Placed--;
            }
        }
        Array.Clear(_before, 0, count); // no freed node kept
    }

    /// <summary>
    /// True when it draws <paramref name="placed"/>, a <c>PlacedOf</c> answer: a scene each, in its order, each where it
    /// stands through the map's projection. For the smoke run, which sees no screen.
    /// </summary>
    internal bool Shows(ReadOnlySpan<MapPlacement> placed)
    {
        if (_view is null || placed.Length != _markers.Count)
            return false;
        for (var i = 0; i < placed.Length; i++)
        {
            var (at, marker) = _markers[i];
            if (
                at != placed[i]
                || marker is null
                || marker.Position != _view.Projection.MilliTilesToScreen(at.X, at.Y).ToVector2()
            )
            {
                return false;
            }
        }
        return true;
    }

    // `placed`'s scene, placed where it stands with what it blocks there; none when there's nothing to draw it with.
    private MapObjectMarker? Made(MapPlacement placed)
    {
        if ((uint)placed.Kind >= (uint)_scenes.Length || _scenes[placed.Kind] is not { } scene)
            return null;
        var marker = scene.Instantiate<MapObjectMarker>();
        // !: placed once ready
        marker.Place(_view!.Projection, (placed.X, placed.Y), _host!.Map.Footprint(placed));
        AddChild(marker);
        Placed++;
        return marker;
    }

    // Each map object's scene, by its place, from the one table of a map object's key to its scene (ObjectScenes). A
    // map object the table doesn't know is drawn magenta.
    private static PackedScene?[] Scenes(MapFacts map)
    {
        var scenes = new PackedScene?[map.Kinds.Count];
        Array.Fill(scenes, GD.Load<PackedScene>(ObjectScenes.Unknown));
        foreach (var (entry, path) in ObjectScenes.All)
        {
            if (map.KindOf(entry) is var place and >= 0)
                scenes[place] = GD.Load<PackedScene>(path);
        }
        return scenes;
    }
}
