using Godot;

namespace MessyArmy;

/// <summary>How the entities' nodes follow the sim, in one measure.</summary>
internal enum FollowWay
{
    /// <summary>Nothing moves them: the nodes' own cost, the baseline the others are read against.</summary>
    Nothing,

    /// <summary>One system's loop over the frame's change list, a setter a moved node (decision 518's MoveSystem).</summary>
    ChangeList,

    /// <summary>One system's loop over every node, a setter each.</summary>
    EverySetter,

    /// <summary>One system's loop over every node, a compare with what it last set, a setter a moved one.</summary>
    EveryCompare,

    /// <summary>One system's loop over every node, a compare with the node's own position read back from Godot.</summary>
    EveryGetter,

    /// <summary>A <c>_Process</c> per node doing nothing: Godot's call alone.</summary>
    EmptyProcess,

    /// <summary>A <c>_Process</c> per node reading the sim by slot.</summary>
    SimBySlot,

    /// <summary>A <c>_Process</c> per node reading the sim through a <c>Dictionary</c>, as <c>SlotOf</c> does.</summary>
    SimByLookup,
}

/// <summary>
/// The system of decision 518's <c>MoveSystem</c> shape: one node whose <c>_Process</c> sets the entities' positions
/// in one loop, run between the host's frame and the entities' nodes.
/// </summary>
internal sealed partial class FollowSystem : Node
{
    private readonly FollowWay _way;
    private readonly Node2D[] _nodes = [];
    private readonly Vector2[] _positions = [];
    private readonly Vector2[] _shown = []; // what the loop last set, by slot, for EveryCompare
    private readonly WalkingFrame? _frame;

    /// <summary>Godot's constructor, for a scene: a system that moves nothing.</summary>
    public FollowSystem() { }

    /// <summary>A system setting <paramref name="nodes"/> from <paramref name="positions"/>, the way given.</summary>
    public FollowSystem(FollowWay way, Node2D[] nodes, Vector2[] positions, WalkingFrame frame)
    {
        _way = way;
        _nodes = nodes;
        _positions = positions;
        _shown = (Vector2[])positions.Clone();
        _frame = frame;
    }

    /// <summary>Sets the nodes' positions the way it was made for.</summary>
    public override void _Process(double delta)
    {
        switch (_way)
        {
            case FollowWay.ChangeList when _frame is not null:
                var moved = _frame.Moved;
                for (var i = 0; i < _frame.MovedCount; i++)
                    _nodes[moved[i]].Position = _positions[moved[i]];
                break;
            case FollowWay.EverySetter:
                for (var slot = 0; slot < _nodes.Length; slot++)
                    _nodes[slot].Position = _positions[slot];
                break;
            case FollowWay.EveryCompare:
                for (var slot = 0; slot < _nodes.Length; slot++)
                {
                    if (_positions[slot] == _shown[slot])
                        continue;
                    _shown[slot] = _positions[slot];
                    _nodes[slot].Position = _positions[slot];
                }
                break;
            case FollowWay.EveryGetter:
                for (var slot = 0; slot < _nodes.Length; slot++)
                {
                    if (_nodes[slot].Position != _positions[slot])
                        _nodes[slot].Position = _positions[slot];
                }
                break;
        }
    }
}
