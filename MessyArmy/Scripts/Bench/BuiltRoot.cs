using Godot;

namespace MessyArmy;

/// <summary>
/// A scene's scripted root, logging when it's constructed (and whether the instancing scope was open for it then),
/// when its export is set, when it enters the tree and when it's ready: <c>Built.tscn</c>, with a scripted child.
/// </summary>
internal sealed partial class BuiltRoot : Node2D
{
    private int _mark;

    /// <summary>Godot's constructor: logs it, taking the instancing scope's id if one is open.</summary>
    public BuiltRoot()
    {
        var (id, _) = BenchSpawning.Take();
        ConstructionLog.Add($"root constructed (scope's id {id}, Mark {_mark})");
    }

    /// <summary>A value the scene sets, logged when Godot sets it.</summary>
    [Export]
    public int Mark
    {
        get => _mark;
        set
        {
            _mark = value;
            ConstructionLog.Add($"root's export set ({value})");
        }
    }

    /// <summary>Logs it.</summary>
    public override void _EnterTree() => ConstructionLog.Add("root entered the tree");

    /// <summary>Logs it.</summary>
    public override void _Ready() => ConstructionLog.Add("root ready");
}
