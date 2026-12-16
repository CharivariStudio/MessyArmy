using Godot;

namespace MessyArmy;

/// <summary>A node awaiting a signal through its own <c>ToSignal</c>, then saying it resumed.</summary>
internal sealed partial class AwaitingNode : Node
{
    /// <summary>Whether its await resumed.</summary>
    public bool Resumed { get; private set; }

    /// <summary>Awaits <paramref name="signal"/> on <paramref name="source"/>.</summary>
    public async Task Await(GodotObject source, StringName signal)
    {
        await ToSignal(source, signal);
        Resumed = true;
    }
}
