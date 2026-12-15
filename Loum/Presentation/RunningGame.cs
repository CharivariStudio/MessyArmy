using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// The game a session runs, as the sim's thread started it (#403): its sim, what can't change about it (its looks and
/// its map's facts), and where its numbers start. Made as the session starts and by each restart that ran, on the sim's
/// thread; a snapshot's buffer carries the one it shows, so the presenter's frame swaps <see cref="SimSession.Map"/>
/// and <see cref="SimSession.Looks"/> as it takes the first buffer of a new game, never mid-frame. Immutable.
/// </summary>
/// <param name="Sim">
/// The game's sim, read on the presenter's thread only for what its systems fixed as it was made.
/// </param>
/// <param name="Looks">What its data's entries show.</param>
/// <param name="Map">What can't change about its map.</param>
/// <param name="Number">How many restarts ran before it: 0 for the session's first game.</param>
/// <param name="Carried">
/// How many restart orders the sim's thread had carried out as it started: ran or refused.
/// </param>
/// <param name="NextSequence">The number the player's next command takes in it.</param>
/// <param name="FirstSlot">The first slot its entities take: those before are a game's before it.</param>
internal sealed record RunningGame(
    Sim Sim,
    ContentLooks Looks,
    MapFacts Map,
    long Number,
    long Carried,
    long NextSequence,
    int FirstSlot
);

/// <summary>
/// What a restart's <c>next</c> gave (#403): the sim to run, or why there's none, a refused load's reason.
/// </summary>
/// <param name="Sim">The new game's sim; null when refused.</param>
/// <param name="Refusal">
/// Why it was refused, as the session's <see cref="SimSession.LastRestart"/> says it; null when it ran.
/// </param>
internal readonly record struct RestartResult(Sim? Sim, string? Refusal);

/// <summary>
/// The outcome of the restart orders the sim's thread last carried out (#403), as the presenter's next take reads it:
/// how many it carried out in all, and the last one's refusal, null when it ran.
/// </summary>
/// <param name="Carried">How many restart orders the sim's thread has carried out, ran or refused.</param>
/// <param name="Refusal">Why the last was refused; null when it ran.</param>
internal sealed record RestartOutcome(long Carried, string? Refusal);
