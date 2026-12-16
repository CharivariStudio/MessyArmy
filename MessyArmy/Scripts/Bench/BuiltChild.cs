using Godot;

namespace MessyArmy;

/// <summary>The scripted child of <c>Built.tscn</c>, logging as <see cref="BuiltRoot"/> does.</summary>
internal sealed partial class BuiltChild : Node2D
{
    private int _mark;

    /// <summary>Godot's constructor: logs it, taking the instancing scope's id if one is still open.</summary>
    public BuiltChild()
    {
        var (id, _) = BenchSpawning.Take();
        ConstructionLog.Add($"child constructed (scope's id {id})");
    }

    /// <summary>A value the scene sets, logged when Godot sets it.</summary>
    [Export]
    public int Mark
    {
        get => _mark;
        set
        {
            _mark = value;
            ConstructionLog.Add($"child's export set ({value})");
        }
    }

    /// <summary>Logs it.</summary>
    public override void _EnterTree() => ConstructionLog.Add("child entered the tree");

    /// <summary>Logs it.</summary>
    public override void _Ready() => ConstructionLog.Add("child ready");
}
