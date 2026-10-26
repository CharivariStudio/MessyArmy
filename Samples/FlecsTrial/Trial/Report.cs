namespace Messy.FlecsTrial;

/// <summary>One check's outcome: pass/fail plus what was observed.</summary>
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
