using Godot;
using Messy.Content;
using Messy.Game;

namespace Messy.Presenter;

/// <summary>
/// The map objects the sim placed (#131, decision 437), trunks and boulders: each its scene, from the one table of a
/// map object's key to its scene (<see cref="Scenes"/>), placed on its tile, read once as the sim made the map. A child
/// of the units' node, Y-sorted with them, so a unit walking behind a boulder is drawn behind it. Nothing here reaches
/// the sim.
/// </summary>
public sealed partial class ObjectsView : Node2D
{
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
        var map = host.Map;
        var scenes = Scenes(map.Objects);
        foreach (var at in map.Placed)
        {
            if (scenes[at.Entry] is not { } scene || map.Objects.Footprint(at.Entry) is not { } footprint)
                continue; // nothing to draw it with, or nothing it blocks
            var marker = scene.Instantiate<MapObjectMarker>();
            marker.Place(view.Projection, (at.X, at.Y), footprint);
            AddChild(marker);
            Placed++;
        }
    }

    // Each map object's scene, by its place: the one table from a map object's key to its look, each named by its
    // handle, so one renamed in the data stops this build. A map object the table doesn't know is drawn magenta.
    private static PackedScene?[] Scenes(MessyObjects objects)
    {
        var unknown = GD.Load<PackedScene>("res://Messy/Presenter/Art/Objects/Unknown.tscn");
        var scenes = new PackedScene?[objects.Count];
        Array.Fill(scenes, unknown);
        void Put(int place, string path)
        {
            if (place >= 0)
                scenes[place] = GD.Load<PackedScene>(path);
        }
        Put(objects.Place(MapObjects.Tree), "res://Messy/Presenter/Art/Objects/Tree.tscn");
        Put(objects.Place(MapObjects.Boulder), "res://Messy/Presenter/Art/Objects/Boulder.tscn");
        return scenes;
    }
}
