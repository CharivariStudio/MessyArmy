using Godot;
using Loum.Presentation;
using Loum.Presentation.Scenes;

namespace MessyArmy;

/// <summary>
/// Decision 518's <c>Unit</c>, stood in for: the script of a kind, over the generic base, with a service injected
/// (Loum.Godot.Generators writes its constructor) and an export of its own. A type with its own behaviour derives from
/// it, as <see cref="BenchGoblin"/> does.
/// </summary>
internal partial class BenchUnit : BenchNode2D<BenchUnitLook>
{
    /// <summary>A service the composition binds, injected from the constructor.</summary>
    [Inject]
    internal ISceneService Scenes { get; set; } = null!; // !: filled by the composition, in the constructor

    /// <summary>An export of the kind's script.</summary>
    [Export]
    public int Speed { get; set; } = 3;
}
