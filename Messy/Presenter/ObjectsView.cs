using Godot;
using Loum.Presentation;

namespace Messy.Presenter;

/// <summary>
/// The map objects placed on the map (#131, decisions 437 and 444), trunks and boulders: each its scene, from the one
/// table of a map object's key to its scene (<see cref="ObjectScenes"/>), placed where it stands, to the milli-tile, and
/// its placeholder drawn on what it blocks there. Read from the session's copy of the map (decision 506), and following
/// its changes: an object placed in play gets its scene after the frame's steps, one taken off loses it; the map's
/// changes the frame didn't see (two snapshots built before it) have every object placed again. A child of the units'
/// node, Y-sorted with them, so a unit walking behind a boulder is drawn behind it. Nothing here reaches the sim.
/// </summary>
public sealed partial class ObjectsView : Node2D
{
    private MessySimHost? _host;
    private MapView? _view;
    private PackedScene?[] _scenes = []; // each kind's, by its place
    private readonly List<(MapPlacement At, MapObjectMarker? Marker)> _markers = []; // the map's placed, in its order
    private long _edits; // the map's edits when its objects were last placed

    /// <summary>The host whose map it draws.</summary>
    [Export]
    public NodePath Host { get; set; } = new("../../Sim");

    /// <summary>The map view, whose projection places the objects.</summary>
    [Export]
    public NodePath Map { get; set; } = new("../../Map");

    /// <summary>How many map objects it placed: what the smoke run checks against the map's.</summary>
    public int Placed { get; private set; }

    /// <inheritdoc/>
    public override void _Ready()
    {
        YSortEnabled = true; // its children sorted with the units', its parent's
        var host = GetNode<MessySimHost>(Host);
        var view = GetNode<MapView>(Map);
        if (view.Size == 0)
            return; // its sim or its tile set failed, and says so
        (_host, _view) = (host, view);
        _scenes = Scenes(host.Map);
        PlaceAll(host.Map);
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        if (_host is not { Running: true } || _host.Map.Edits == _edits)
            return;
        var map = _host.Map;
        var changes = _host.Session.Snapshot.Map.Changes;
        if (_edits + changes.Length != map.Edits)
        {
            PlaceAll(map); // changes it didn't see: the objects as the map now has them
            return;
        }
        foreach (var change in changes)
        {
            if (change.Kind == MapChangeKind.Placed)
                _markers.Add((change.Placement, Made(map, change.Placement)));
            else if (change.Kind == MapChangeKind.Removed)
                Remove(change.Placement);
        }
        _edits = map.Edits;
    }

    // Every object the map has placed, each its scene, those placed before freed.
    private void PlaceAll(ClientMap map)
    {
        foreach (var (_, marker) in _markers)
            marker?.QueueFree();
        _markers.Clear();
        Placed = 0;
        foreach (var placed in map.Placed)
            _markers.Add((placed, Made(map, placed)));
        _edits = map.Edits;
    }

    // `placed`'s scene, placed where it stands with what it blocks there; none when there's nothing to draw it with.
    private MapObjectMarker? Made(ClientMap map, MapPlacement placed)
    {
        if ((uint)placed.Kind >= (uint)_scenes.Length || _scenes[placed.Kind] is not { } scene)
            return null;
        var marker = scene.Instantiate<MapObjectMarker>();
        marker.Place(_view!.Projection, (placed.X, placed.Y), map.Footprint(placed)); // !: placed once ready
        AddChild(marker);
        Placed++;
        return marker;
    }

    // The first object standing as `removed` does, its scene freed.
    private void Remove(MapPlacement removed)
    {
        for (var i = 0; i < _markers.Count; i++)
        {
            if (_markers[i].At != removed)
                continue;
            if (_markers[i].Marker is { } marker)
            {
                marker.QueueFree();
                Placed--;
            }
            _markers.RemoveAt(i);
            return;
        }
    }

    // Each map object's scene, by its place, from the one table of a map object's key to its scene (ObjectScenes). A
    // map object the table doesn't know is drawn magenta.
    private static PackedScene?[] Scenes(ClientMap map)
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
