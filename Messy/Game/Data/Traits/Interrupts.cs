using Loum.Authoring;

namespace Messy.Game.Traits;

/// <summary>
/// What a need's zone interrupts (decision 513): <c>tired: { interrupts: work }</c>, <c>exhausted: { interrupts: order }</c>.
/// A unit whose need enters it, or a zone under it, leaves what it does for that need, above its task, when what it does
/// is what the zone interrupts or less (idle, then work, then the player's order); a unit's traits move where each
/// starts (<c>interrupts_at</c>). Written on a zone of a need, a named trait's stat's zone; read by the need layer
/// (<see cref="Systems.SeeingToNeeds"/>), never baked.
/// </summary>
[TraitData("interrupts", On = [typeof(TraitEntry)], Sharing = Sharing.Never, ReadByGame = true)]
public partial struct InterruptData
{
    /// <summary>What the zone interrupts, and what's less: <c>work</c> (and idling), or <c>order</c> (and work).</summary>
    public Interruption Level;
}

/// <summary>What a need's zone interrupts (decision 513), from the least: a unit's work, then the player's order.</summary>
public enum Interruption
{
    /// <summary>Its work, and a unit with nothing to do: not the player's order.</summary>
    Work = 1,

    /// <summary>The player's order too.</summary>
    Order = 2,
}

/// <summary>
/// Where a unit's quirk moves its needs' thresholds (decision 513), keyed by need, each level's zone:
/// <c>diligent: { interrupts_at: { sleep: { work: exhausted } } }</c> leaves work only once exhausted,
/// <c>lazy: { interrupts_at: { sleep: { order: tired } } }</c> leaves an order once tired. Each zone named is one of that
/// need's, from where it starts down, in place of the zones' own <c>interrupts</c>. Written on a named trait, which a
/// unit holds as any (its template's includes, its type's, a grant in play): the need layer asks which of those it holds
/// when one of its needs enters a zone, the first in the data's order of traits moving that level. Allowed where a named
/// trait is included, units, factions and families, but read from the named traits alone: a quirk is a named trait.
/// Never baked.
/// </summary>
[TraitData(
    "interrupts_at",
    KeyedBy = "need",
    On = [typeof(TraitEntry), typeof(UnitEntry), typeof(FactionEntry), typeof(FamilyEntry)],
    Sharing = Sharing.Never,
    ReadByGame = true
)]
public partial struct InterruptsAtData
{
    /// <summary>The zone the player's order is left from, and every zone under it; unset, the need's own.</summary>
    public Id<TraitEntry>? Order;

    /// <summary>The zone work is left from, and every zone under it; unset, the need's own.</summary>
    public Id<TraitEntry>? Work;
}
