using System.Globalization;

namespace Loum.Presentation;

/// <summary>
/// Thrown by <see cref="SimSession.Step"/> when a command's callback threw (<see cref="SimSession.Send{T, TState}"/>):
/// a view's bug, not the sim's. The step ran whole and called its other callbacks all the same, so the session and
/// its sim are fine to step on: log it and run on, as the Godot kit's host does. The first callback's exception is
/// <see cref="Exception.InnerException"/>, and <see cref="Count"/> says how many threw. A failure of the sim, a
/// tick's, its worker's or a query's handler answering the step, throws as itself instead, before any callback's,
/// and a step that has one drops its callbacks' failures. What a callback does itself is its own, though: an ask the
/// sim answers at once, or a dispose of the session, made from inside a callback and throwing, is that callback's.
/// </summary>
/// <remarks>
/// #407: told apart so the host keeps a sim's fault fatal and a callback's not (the user's decision).
/// </remarks>
/// <example>
/// A frame stepping a session with no host, a callback's failure logged and the game run on:
/// <code source="Docs/Presenter/Snippets/Session.cs" region="CallbackFailed" lang="csharp"/>
/// </example>
public sealed class CommandCallbackException : Exception
{
    /// <summary>
    /// A callback's failure, with no detail, <see cref="Sequence"/> and <see cref="Count"/> 0: for tests.
    /// </summary>
    public CommandCallbackException()
        : this("A command's callback threw.") { }

    /// <summary>
    /// A callback's failure saying <paramref name="message"/>, <see cref="Sequence"/> and <see cref="Count"/> 0: for
    /// code that rethrows one.
    /// </summary>
    /// <param name="message">What failed.</param>
    public CommandCallbackException(string message)
        : base(message) { }

    /// <summary>
    /// A callback's failure saying <paramref name="message"/>, caused by <paramref name="inner"/>,
    /// <see cref="Sequence"/> and <see cref="Count"/> 0: for code that rethrows one.
    /// </summary>
    /// <param name="message">What failed.</param>
    /// <param name="inner">What the callback threw.</param>
    public CommandCallbackException(string message, Exception inner)
        : base(message, inner) { }

    /// <summary>
    /// The callbacks of one step that threw: <paramref name="first"/>, the callback of the command numbered
    /// <paramref name="sequence"/>, then <paramref name="count"/> less one others.
    /// </summary>
    internal CommandCallbackException(Exception first, long sequence, int count)
        : base(Describe(first, sequence, count), first)
    {
        Sequence = sequence;
        Count = count;
    }

    /// <summary>
    /// The number of the command whose callback threw first, as <see cref="SimSession.Send{T}(in T)"/> returned it; 0
    /// for one made with a public constructor.
    /// </summary>
    public long Sequence { get; }

    /// <summary>
    /// How many of the step's callbacks threw, the first being <see cref="Exception.InnerException"/>, the others'
    /// exceptions not kept; 0 for one made with a public constructor.
    /// </summary>
    public int Count { get; }

    private static string Describe(Exception first, long sequence, int count)
    {
        var more =
            count > 1 ? string.Create(CultureInfo.InvariantCulture, $", and {count - 1} more of the step's") : "";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"The callback of command {sequence} threw{more}, the step's others called all the same: {first.Message}"
        );
    }
}
