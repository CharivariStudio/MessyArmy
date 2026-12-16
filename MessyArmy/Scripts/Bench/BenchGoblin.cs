using Godot;
using Loum.Presentation;
using Loum.Presentation.Console;

namespace MessyArmy;

/// <summary>What a scene's node finds of its scene's leader, through [InjectFromScene].</summary>
internal interface IBenchLeader
{
    /// <summary>The leader's shout.</summary>
    string Shout { get; }
}

/// <summary>
/// Decision 518's <c>Goblin : Unit</c>, stood in for: a type with behaviour of its own, attached to
/// <c>BenchGoblin.tscn</c>, with a service injected of its own beside the inherited one, an export of its own, a
/// handler for the base's signal, and itself offered to its scene. Its constructor logs what it sees: the base's id,
/// look and injections are there before its own body runs.
/// </summary>
[ProvideToScene(typeof(IBenchLeader))]
internal sealed partial class BenchGoblin : BenchUnit, IBenchLeader
{
    /// <summary>Godot's constructor: logs what the bases gave it, then offers itself to its scene.</summary>
    public BenchGoblin()
    {
        ConstructionLog.Add(
            $"goblin constructed: id {Id}, look {(Look is null ? "none" : Look.Name)}, scenes "
                + $"{(Scenes is null ? "not injected" : "injected")}, console "
                + $"{(Console is null ? "not injected" : "injected")}"
        );
        InjectDependencies();
    }

    /// <summary>A service of its own, beside the one <see cref="BenchUnit"/> declares.</summary>
    [Inject]
    internal IConsole Console { get; set; } = null!; // !: filled by the composition, in the base's constructor

    /// <summary>An export of its own.</summary>
    [Export]
    public string Shout { get; set; } = "waaagh";

    /// <summary>How many times the base's <c>MovingChanged</c> reached its handler.</summary>
    public int MovingChanges { get; private set; }

    /// <summary>Connects its handler to the base's signal.</summary>
    public override void _Ready() => MovingChanged += OnMovingChanged;

    private void OnMovingChanged(bool moving) => MovingChanges++;
}
