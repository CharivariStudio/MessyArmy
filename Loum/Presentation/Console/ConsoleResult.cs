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
/// What a console command answers: how it went and what it says. Return one from a command to say a warning or a
/// refusal, <c>ConsoleResult.Failed("off the map")</c>; a command that only succeeds can return a <c>string</c>, which
/// converts to a success saying it, or nothing at all.
/// </summary>
/// <remarks>
/// #225. A struct, so a success with nothing to say, <see cref="Done()"/>, allocates nothing, nor does a literal; only
/// text built at run time does.
/// </remarks>
/// <param name="Status">How it went.</param>
/// <param name="Text">What it says; null when it says nothing beyond its status.</param>
public readonly record struct ConsoleResult(ConsoleStatus Status, string? Text)
{
    /// <summary>A success with nothing to say.</summary>
    public static ConsoleResult Done() => default;

    /// <summary>A success, saying <paramref name="text"/>.</summary>
    /// <param name="text">What it says; null for nothing.</param>
    public static ConsoleResult Done(string? text) => new(ConsoleStatus.Done, text);

    /// <summary>A success with something worth a look, saying it.</summary>
    /// <param name="text">What's worth a look.</param>
    public static ConsoleResult Warning(string text) => new(ConsoleStatus.Warning, text);

    /// <summary>A failure, saying why: a refusal, a value out of range.</summary>
    /// <param name="text">Why it failed.</param>
    public static ConsoleResult Failed(string text) => new(ConsoleStatus.Failed, text);

    /// <summary>A command's string as its answer: a success saying it.</summary>
    /// <param name="text">What it says; null for nothing.</param>
    public static implicit operator ConsoleResult(string? text) => Done(text);

    /// <summary>A success saying <paramref name="text"/>: the same as the conversion from a string.</summary>
    /// <param name="text">What it says; null for nothing.</param>
    /// <remarks>Written for CA2225, which asks a named method beside each conversion operator.</remarks>
    public static ConsoleResult FromString(string? text) => Done(text);
}
