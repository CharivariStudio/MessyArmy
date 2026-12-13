using Godot;
#if TOOLS
using Loum.GodotKit.Editor;
#endif

namespace Loum.GodotKit;

/// <summary>
/// The root of an element's scene whose collision shapes are its footprint (#149, decision 443): a game's map object
/// node derives it, as a <c>[Tool]</c> script. Its box, <see cref="FootprintFromColliders"/>, ticked unless unticked,
/// has the kit's editor follow the shapes: the sub-tiles they block drawn over the art as they're edited, a warning on
/// the node when it has none, and on saving the scene its element's footprint written from them, through the same door
/// as Write footprints (<c>addons/loum_godot/README.md</c>). In a game that runs, it does nothing of it.
/// </summary>
[Tool]
public abstract partial class FootprintNode : Node2D
{
    private bool _fromColliders = true;

    /// <summary>
    /// Made by Godot as it loads the element's scene, <see cref="FootprintFromColliders"/> ticked until the scene says
    /// otherwise.
    /// </summary>
    protected FootprintNode() { }

    /// <summary>
    /// Whether its element's footprint follows its colliders (decision 443): on, saving the scene writes it, or removes
    /// it when there's no collider left; off, nothing writes it, Write footprints included, and the footprint written
    /// stays as it is.
    /// </summary>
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
    /// In the editor, adds the preview of the sub-tiles its colliders block, drawn over the art; in a game that runs,
    /// does nothing. A node deriving it with its own <c>_Ready</c> calls this one first.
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
    /// What the editor warns of on the node while <see cref="FootprintFromColliders"/> is ticked: no collider (and that
    /// the build then fails, when the map places it), a collider the footprint tool can't read or that blocks nothing,
    /// a scene in no element's list, and a footprint out of date with the data's.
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
