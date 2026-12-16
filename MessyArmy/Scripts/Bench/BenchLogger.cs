using Godot;

namespace MessyArmy;

/// <summary>
/// The errors Godot logs while the bench runs. Godot catches what a C# <c>_Process</c>, <c>_UnhandledInput</c>, a
/// constructor it runs or a signal's handler throws, and logs it, so the run would otherwise end ok with a measure
/// broken; the report fails on each. Warnings and plain prints aren't kept: the report's own failures go out by
/// <c>GD.PrintErr</c>, a print, and would come back here. Godot calls it from any thread.
/// </summary>
internal sealed partial class BenchLogger : Logger
{
    private readonly Lock _gate = new();
    private readonly List<string> _errors = [];

    /// <summary>The errors logged so far, each said once, and forgotten.</summary>
    public List<string> Take()
    {
        lock (_gate)
        {
            var taken = new List<string>(_errors);
            _errors.Clear();
            return taken;
        }
    }

    /// <summary>Keeps an error, never a warning.</summary>
    public override void _LogError(
        string function,
        string file,
        int line,
        string code,
        string rationale,
        bool editorNotify,
        int errorType,
        Godot.Collections.Array<ScriptBacktrace> scriptBacktraces
    )
    {
        if ((ErrorType)errorType == ErrorType.Warning)
            return;
        var what = string.IsNullOrEmpty(rationale) ? code : rationale;
        lock (_gate)
            _errors.Add($"Godot logged an error: {what} ({file}:{line})");
    }
}
