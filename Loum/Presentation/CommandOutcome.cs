using System.Globalization;

namespace Loum.Presentation;

/// <summary>How a command sent with a callback ended: <see cref="CommandOutcome.How"/>.</summary>
/// <remarks>#407.</remarks>
public enum CommandHow
{
    /// <summary>The sim ran it on its tick and didn't refuse it there.</summary>
    Ran,

    /// <summary>The sim refused it on its tick: <see cref="CommandOutcome.Refusal"/> says why.</summary>
    Refused,

    /// <summary>
    /// A new game, a load or a reload replaced the game it was sent to before a frame showed its outcome. Mostly it
    /// never ran; with the sim on a worker it may have run in that game's last ticks, which no frame showed. Either way
    /// that game is gone: take back what was drawn for it, a ghost or a flag.
    /// </summary>
    Dropped,
}

/// <summary>
/// What became of a command sent with a callback, <see cref="SimSession.Send{T, TState}"/>: it ran, the sim refused it,
/// or a restart dropped it with its game. The callback gets it in the frame whose snapshot shows it: the number is in
/// <see cref="Snapshot.Ran"/> then, and a refusal in <see cref="Snapshot.Rejections"/>.
/// </summary>
/// <remarks>
/// #407, decision 517 as amended: the same signal as <see cref="Snapshot.Ran"/> and the rejections, read from the same
/// place, handed to the code that sent the order.
/// </remarks>
public readonly struct CommandOutcome : IEquatable<CommandOutcome>
{
    /// <summary>The outcome of the command sent as <paramref name="sequence"/>.</summary>
    internal CommandOutcome(long sequence, CommandHow how, long tick, CommandRefusal refusal)
    {
        Sequence = sequence;
        How = how;
        Tick = tick;
        Refusal = refusal;
    }

    /// <summary>The command's number, as <see cref="SimSession.Send{T}(in T)"/> returned it.</summary>
    public long Sequence { get; }

    /// <summary>Whether it ran, was refused, or was dropped by a restart.</summary>
    public CommandHow How { get; }

    /// <summary>The tick it ran on, refused or not; 0 when a restart dropped it.</summary>
    public long Tick { get; }

    /// <summary>
    /// Why the sim refused it, in the command's own terms, as <see cref="Rejection.Refusal"/> says it; its default
    /// unless <see cref="How"/> is <see cref="CommandHow.Refused"/>.
    /// </summary>
    public CommandRefusal Refusal { get; }

    /// <summary>
    /// Reads why it was refused as <typeparamref name="TRefusal"/>, the command's refusal enum:
    /// <c>outcome.Is(out PlaceRefusal why)</c>. False, <paramref name="reason"/> its default, when it wasn't refused or
    /// its enum is another. Allocates nothing for a reason its enum declares.
    /// </summary>
    /// <typeparam name="TRefusal">The command's refusal enum, Messy's <c>PlaceRefusal</c> say.</typeparam>
    /// <param name="reason">The reason, when it's <typeparamref name="TRefusal"/>'s.</param>
    /// <returns>True when it was refused and its refusal enum is <typeparamref name="TRefusal"/>.</returns>
    public bool Is<TRefusal>(out TRefusal reason)
        where TRefusal : struct, Enum
    {
        if (How == CommandHow.Refused)
            return Refusal.Is(out reason);
        reason = default;
        return false;
    }

    /// <summary>The number and the outcome, "41 refused at 12: Unreachable", for a log line.</summary>
    public override string ToString() =>
        How switch
        {
            CommandHow.Ran => string.Create(CultureInfo.InvariantCulture, $"{Sequence} ran at {Tick}"),
            CommandHow.Refused => string.Create(
                CultureInfo.InvariantCulture,
                $"{Sequence} refused at {Tick}: {Refusal}"
            ),
            _ => string.Create(CultureInfo.InvariantCulture, $"{Sequence} dropped"),
        };

    /// <summary>True when <paramref name="other"/> is the same outcome of the same command.</summary>
    public bool Equals(CommandOutcome other) =>
        Sequence == other.Sequence && How == other.How && Tick == other.Tick && Refusal == other.Refusal;

    /// <summary>True when <paramref name="obj"/> is the same outcome of the same command.</summary>
    public override bool Equals(object? obj) => obj is CommandOutcome other && Equals(other);

    /// <summary>A hash of the number, the outcome, the tick and the refusal.</summary>
    public override int GetHashCode() => HashCode.Combine(Sequence, How, Tick, Refusal);

    /// <summary>True when both are the same outcome of the same command.</summary>
    public static bool operator ==(CommandOutcome left, CommandOutcome right) => left.Equals(right);

    /// <summary>True when they're different outcomes, or of different commands.</summary>
    public static bool operator !=(CommandOutcome left, CommandOutcome right) => !left.Equals(right);
}
