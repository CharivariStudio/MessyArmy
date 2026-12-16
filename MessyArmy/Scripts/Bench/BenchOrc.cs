namespace MessyArmy;

/// <summary>
/// A type deriving from <see cref="BenchUnit"/> with nothing of its own: its inherited [Inject] member must still be
/// filled, the composition building it up by its runtime type.
/// </summary>
internal sealed partial class BenchOrc : BenchUnit;
