using System.Globalization;

namespace Loum.Presentation;

/// <summary>
/// Thrown by <see cref="SimSession.Step"/> when a command's callback threw (<see cref="SimSession.Send{T, TState}"/>):
/// a view's bug, not the sim's. The step ran whole and called its other callbacks all the same, so the session and
/// its sim are fine to step on: log it and run on, as the Godot kit's host does. The first callback's exception is
/// <see cref="Exception.InnerException"/>; every other failure of a step, a tick's, the sim's worker's or a query's
/// handler's, throws as itself and is no callback's.
/// </summary>
/// <remarks>
/// #407: told apart so the host keeps a sim's fault fatal and a callback's not (the user's decision).
/// </remarks>
public sealed class CommandCallbackException : Exception
{
    /// <summary>A callback's failure, with no detail: for serializers and tests.</summary>
    public CommandCallbackException()
        : this("A command's callback threw.") { }

    /// <summary>A callback's failure saying <paramref name="message"/>.</summary>
    /// <param name="message">What failed.</param>
    public CommandCallbackException(string message)
        : base(message) { }

    /// <summary>A callback's failure saying <paramref name="message"/>, caused by <paramref name="inner"/>.</summary>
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
    /// The number of the command whose callback threw first, as <see cref="SimSession.Send{T}(in T)"/> returned it.
    /// </summary>
    public long Sequence { get; }

    /// <summary>
    /// How many of the step's callbacks threw: 1 or more, the first being <see cref="Exception.InnerException"/>.
    /// </summary>
    public int Count { get; }

    private static string Describe(Exception first, long sequence, int count) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"The callback of command {sequence} threw{(count > 1 ? $", and {count - 1} more of the step's" : "")}, the step's others called all the same: {first.Message}"
        );
}
