namespace Loum.Core;

/// <summary>
/// How many units are marked for the stats system (decisions 146 and 181): the threshold pass counts
/// each unit it marks, so the while service and the stats system's second pass do nothing on a
/// quiet tick; the stats system sets it back to 0 as it clears the marks. One per sim, shared by
/// the systems that mark and those that read the marks.
/// </summary>
internal sealed class StatMarks
{
    // S1: outside Flecs on purpose: it only says whether to look at the marks, which are in Flecs,
    // and it's 0 between ticks, so nothing of it needs saving.

    /// <summary>The units marked since the stats system last cleared the marks.</summary>
    public long Count { get; set; }

    /// <summary>
    /// True when a type's modifier sums changed this tick (decision 332): the second pass then
    /// computes every unit below it, whole chunks, none of them marked one by one; it sets it back.
    /// </summary>
    public bool Whole { get; set; }
}
