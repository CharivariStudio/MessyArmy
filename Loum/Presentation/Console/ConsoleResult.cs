namespace Loum.Presentation.Console;

/// <summary>How a console line went: what the log colours it by, and what a test or a script checks.</summary>
public enum ConsoleStatus
{
    /// <summary>It did what it says.</summary>
    Done,

    /// <summary>It did it, with something worth a look.</summary>
    Warning,

    /// <summary>It didn't: a parse error, a refusal, an exception.</summary>
    Failed,
}

/// <summary>
/// What a command answers (#225): its status and its text, none for a plain success. A struct, so a success with
/// nothing to say, <see cref="Done()"/>, allocates nothing, nor does a literal; only text built at run time does. A
/// string converts to a success, so a command may return one.
/// </summary>
/// <param name="Status">How it went.</param>
/// <param name="Text">What it says; null when it says nothing beyond its status.</param>
public readonly record struct ConsoleResult(ConsoleStatus Status, string? Text)
{
    /// <summary>A success with nothing to say.</summary>
    public static ConsoleResult Done() => default;

    /// <summary>A success, saying <paramref name="text"/>.</summary>
    public static ConsoleResult Done(string? text) => new(ConsoleStatus.Done, text);

    /// <summary>A success with something worth a look.</summary>
    public static ConsoleResult Warning(string text) => new(ConsoleStatus.Warning, text);

    /// <summary>A failure, saying why.</summary>
    public static ConsoleResult Failed(string text) => new(ConsoleStatus.Failed, text);

    /// <summary>A command's string: a success saying it.</summary>
    public static implicit operator ConsoleResult(string? text) => Done(text);

    /// <summary>The same, for CA2225: a success saying <paramref name="text"/>.</summary>
    public static ConsoleResult FromString(string? text) => Done(text);
}
