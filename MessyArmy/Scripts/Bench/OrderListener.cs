using Godot;

namespace MessyArmy;

/// <summary>A node listening to orders' answers with named methods, as decision 518's handlers are written.</summary>
internal sealed partial class OrderListener : Node
{
    /// <summary>How many answers it got.</summary>
    public long Answers { get; private set; }

    /// <summary>An order ran.</summary>
    public void OnRan() => Answers++;

    /// <summary>An order was refused.</summary>
    public void OnRefused(string reason) => Answers++;
}
