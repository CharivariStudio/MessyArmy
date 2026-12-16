using Godot;

namespace MessyArmy;

/// <summary>
/// A scripted <c>RefCounted</c> with no signal: beside a plain <c>RefCounted</c> and <see cref="BenchOrder"/>, what an
/// order object's cost owes to the script and what to its signals.
/// </summary>
internal sealed partial class BenchPlainRef : RefCounted;
