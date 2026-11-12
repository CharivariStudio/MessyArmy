using Loum.Authoring;
using Messy.Content;
using Messy.Game;

namespace Messy.Presenter;

/// <summary>
/// The one table from a map object to its scene (#131, #143): what <see cref="ObjectsView"/> draws each with, and
/// whose collision shapes Loum's editor tool writes each footprint from (<see cref="MessyEditorGame"/>). Each named by
/// its handle, so one renamed in the data stops this build.
/// </summary>
internal static class ObjectScenes
{
    /// <summary>What a map object the table doesn't know is drawn with: magenta.</summary>
    public const string Unknown = "res://Messy/Presenter/Art/Objects/Unknown.tscn";

    /// <summary>Each map object drawn by a scene of its own, and that scene.</summary>
    public static IReadOnlyList<(EntryKey<MapObjectEntry> Entry, string Scene)> All { get; } =
    [
        (MapObjects.Tree, "res://Messy/Presenter/Art/Objects/Tree.tscn"),
        (MapObjects.Boulder, "res://Messy/Presenter/Art/Objects/Boulder.tscn"),
    ];
}
