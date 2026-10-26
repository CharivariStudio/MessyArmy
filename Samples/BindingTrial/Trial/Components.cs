namespace Messy.BindingTrial;

// The same components as Samples/FlecsTrial, as plain unmanaged structs for Messy.Ecs.

public struct StatV
{
    public long Raw, Min, Max;
    public byte Gauge;
}

public struct Mod
{
    public long Flat, Percent;
}

public struct SimId
{
    public int Value;
}

public struct UnitRef
{
    public ushort Index;
}

public struct Pos
{
    public int X, Y;
}

public struct Goal
{
    public int X, Y;
}

public struct Food
{
    public int Nutrition;
}

/// <summary>Tag.</summary>
public struct Building
{
}

/// <summary>Tag used as a relation: (WorksAt, building).</summary>
public struct WorksAt
{
}

public sealed class Report(string name)
{
    private readonly List<string> _notes = new();

    public string Name { get; } = name;
    public bool Passed { get; private set; } = true;
    public IReadOnlyList<string> Notes => _notes;

    public void Note(string text) => _notes.Add(text);

    public void Expect(bool condition, string what)
    {
        if (condition) return;
        Passed = false;
        _notes.Add($"FAILED: {what}");
    }

    public void Fail(string what, Exception e)
    {
        Passed = false;
        _notes.Add($"FAILED: {what}: {e.GetType().Name}: {e.Message}");
    }
}
