namespace Loum.Authoring;

/// <summary>
/// A job (decision 512): what a unit holds while the player has it build a site or work a building, one at a time.
/// Loum's own section, as <c>traits:</c> is, its entries keyed by the job's kind, which the events and the snapshot
/// carry: <c>jobs: { look_schema: {...}, types: { build: { look: {...}, requires: [ builder ], grants: building } } }</c>.
/// The game's code ties a component to its entry, <c>[State, Job(Jobs.Build)] record struct BuildJob(...) : IJob</c>,
/// the handle a constant the bake writes into the game's committed file beside the trait components (decision 511); a
/// component without its entry, or an entry without its component, is refused when the sim is built. A job's entry
/// has no prefab and no traits of its own: nothing spawns from it.
/// </summary>
[SectionData("jobs")]
public partial struct JobEntry
{
    /// <summary>The section's shape, for Loum's own code.</summary>
    internal static SectionShape Section => Of<JobEntry>();

    private static SectionShape<T> Of<T>()
        where T : struct, ISectionData<T> => T.Shape;

    /// <summary>
    /// The named traits a unit must hold to take the job (<c>requires: [ builder ]</c>): what the sim's
    /// <c>CanTake</c> asks, and what a presenter narrows its list of available units by. None when unwritten: any
    /// unit may take it.
    /// </summary>
    public IdList<TraitEntry>? Requires;

    /// <summary>
    /// The named trait a unit holds while on the job (<c>grants: building</c>): its modifiers, and
    /// <c>when: { has: building }</c>, with it, given and taken with the job as a component's <c>[Grants]</c> is
    /// (decision 511). Two jobs may grant the same one. A trait with stats, or one including such a trait, isn't
    /// granted for now: its columns would come and go in play.
    /// </summary>
    public Id<TraitEntry>? Grants;

    // Decision 511's rule for a granted trait, said at the data's line: the data's own rule, which the sim doesn't check
    // again (decision 512).
    private static void Check(in JobEntry job, Id<JobEntry> self, DataCheck check)
    {
        if (job.Grants is not { } granted)
            return;
        var data = check.Data;
        foreach (var trait in data.Reached(granted.Index))
        {
            if (data.DeclaredStats(trait).Count == 0)
                continue;
            var name = data.Key(granted);
            var with = data.KeyAt(typeof(TraitEntry), trait);
            check.Error(
                nameof(Grants),
                trait == granted.Index
                    ? $"`jobs.{data.Key(self)}` grants `{name}`, a trait with stats: a granted trait's columns would come and go in play, so a trait with stats isn't granted for now (decision 511). Grant a trait without stats, or give `{name}` to the units that need it through their template."
                    : $"`jobs.{data.Key(self)}` grants `{name}`, which includes `{with}`, a trait with stats: a granted trait's columns would come and go in play, so a trait with stats isn't granted for now (decision 511). Take `{with}` out of what `{name}` includes, or give it to the units that need it through their template."
            );
            return;
        }
    }
}
