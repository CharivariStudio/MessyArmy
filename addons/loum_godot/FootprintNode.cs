using Godot;
#if TOOLS
using Loum.GodotKit.Editor;
#endif

namespace Loum.GodotKit;

/// <summary>
/// The root node of a map object's scene (a tree, a boulder) whose collision shapes are its footprint: the parts of
/// the map it blocks, which units walk round and no building may cover. The game's map object script derives it, as a
/// <c>[Tool]</c> script. While <see cref="FootprintFromColliders"/> is ticked, the editor follows the shapes: it draws
/// the sub-tiles they block over the art as they're edited, warns on the node when something's wrong, and writes the
/// object's footprint into the game's data each time the scene is saved. In a game that runs, it does nothing of it.
/// </summary>
/// <remarks>
/// #149, decision 443. A save writes the footprint through the same door as Write footprints
/// (the Manual's <c>Docs/Presenter/manual/editor-tools.md</c>, "How a footprint's save works").
/// </remarks>
[Tool]
public abstract partial class FootprintNode : Node2D
{
    private bool _fromColliders = true;

    /// <summary>
    /// Made by Godot as it loads the map object's scene, <see cref="FootprintFromColliders"/> ticked until the scene
    /// says otherwise.
    /// </summary>
    protected FootprintNode() { }

    /// <summary>
    /// Whether the map object's footprint follows its colliders. Ticked, the default: saving the scene writes it, or
    /// removes it when no collider is left. Unticked: nothing writes it, Write footprints included, and the footprint
    /// already written stays as it is.
    /// </summary>
    /// <remarks>Decision 443.</remarks>
    [Export]
    public bool FootprintFromColliders
    {
        get => _fromColliders;
        set
        {
            _fromColliders = value;
#if TOOLS
            if (IsInsideTree())
                UpdateConfigurationWarnings();
#endif
        }
    }

#if TOOLS
    private FootprintPreview? _preview;

    /// <summary>
    /// Editor only: adds the preview of the sub-tiles its colliders block, drawn over the art; in a game run from the
    /// editor, does nothing. A node deriving it with its own <c>_Ready</c> calls this one first.
    /// </summary>
    public override void _Ready()
    {
        if (!Engine.IsEditorHint() || Preview() is not null)
            return;
        _preview = new FootprintPreview();
        // Internal, so never saved with the scene nor shown in its tree; at the back, drawn after the art.
        AddChild(_preview, forceReadableName: false, InternalMode.Back);
    }

    /// <summary>
    /// Editor only: what the editor warns of on the node while <see cref="FootprintFromColliders"/> is ticked: no
    /// collider (and that the build then fails, when the map places the object), a collider the footprint tool can't
    /// read or that blocks nothing, a scene the game lists for no map object, and a footprint out of date with the
    /// data's.
    /// </summary>
    public override string[] _GetConfigurationWarnings() => Preview()?.Warnings ?? [];

    // Its preview, found again among its internal children after a reload of the assembly, which keeps the nodes but
    // not every C# field.
    private FootprintPreview? Preview()
    {
        if (_preview is not null && IsInstanceValid(_preview))
            return _preview;
        _preview = null;
        for (var i = GetChildCount(includeInternal: true) - 1; i >= 0; i--)
        {
            if (GetChild(i, includeInternal: true) is FootprintPreview found)
                return _preview = found;
        }
        return null;
    }
#endif
}
