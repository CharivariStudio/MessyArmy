#if LOUM_NAMES
using Godot;
using Loum.Presentation.Console;

namespace Loum.GodotKit.Console;

/// <summary>
/// Godot's warnings and errors in the console's log, dev builds only (#224's answer, #227): what <c>push_warning</c>,
/// <c>push_error</c>, the engine's own errors and <c>printerr</c> say, as the Output panel shows them. Plain prints
/// aren't mirrored. Godot calls it from any thread, at once from several: the console's log takes its writes under its
/// lock. It never logs through Godot itself, which would call it again.
/// </summary>
internal sealed partial class ConsoleLogger : Logger
{
    // Godot's ErrorType: an error, a warning, a script's error, a shader's.
    private const int Warning = 1;

    private readonly IConsole? _console;

    /// <summary>A logger writing to <paramref name="console"/>.</summary>
    public ConsoleLogger(IConsole console) => _console = console;

    /// <summary>For Godot, which makes a script's objects through it: an instance writing nowhere, never registered.</summary>
    public ConsoleLogger() { }

    /// <inheritdoc/>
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
        if (_console is null)
            return;
        var what = string.IsNullOrEmpty(rationale) ? code : rationale;
        _console.Write(
            $"{ConsoleView.GodotLine}{what} ({file}:{line})",
            errorType == Warning ? ConsoleStatus.Warning : ConsoleStatus.Failed
        );
    }

    /// <inheritdoc/>
    public override void _LogMessage(string message, bool error)
    {
        if (_console is null || !error)
            return;
        _console.Write(ConsoleView.GodotLine + message.TrimEnd(), ConsoleStatus.Failed);
    }
}
#endif
