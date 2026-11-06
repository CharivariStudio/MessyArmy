using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// Every <c>while</c> of a sim, numbered (decisions 198 and 199): a trait held while its condition
/// holds, with what it grants. The bake numbers the data's: a gauge's zones, each lowered into the
/// trait its zone holds while the unit is in it (decision 198), and every <c>while</c> the data
/// writes, each with its bit in <see cref="TraitBits.Holds"/> (decision 216). Read by the
/// <c>while</c> service and the inspector; filled before the first tick and only read after, so
/// the workers read it with no lock.
/// </summary>
internal sealed class WhileRegistry
{
    private readonly List<WhileInfo> _all = [];
    private readonly List<WhileInfo> _written = [];
    private readonly List<WhileInfo> _shared = [];

    /// <summary>
    /// One <c>while</c>: its number (its place in <see cref="All"/>, kept for the inspector and the
    /// save, decision 199), where the data writes it (a gauge's zone, by the gauge's index in
    /// <see cref="SimContent.GaugeInfos"/> and the zone's, both -1 for a written one), and the
    /// modifiers its grant blocks write themselves to the subject, summed per stat in the order each
    /// stat first comes (decision 175): empty for a zone's, whose trait's modifiers come from its
    /// bit, as every trait's do (decision 219).
    /// </summary>
    internal sealed record WhileInfo(int Number, int Gauge, int Zone, (Entity Stat, StatMods Mods)[] Grants)
    {
        /// <summary>A written one's bit in <see cref="TraitBits.Holds"/>; -1 for a zone's.</summary>
        public int Slot { get; init; } = -1;

        /// <summary>
        /// A written one's condition, compiled (decision 204): first whether the subject has what
        /// carries it, its entry or its named trait. Null for a zone's, and for one reading what
        /// the sim doesn't evaluate yet (another scope, c1d): it never holds.
        /// </summary>
        public ConditionStep[]? Steps { get; init; }

        /// <summary>The traits it grants the subject, as bits of <see cref="TraitBits.Own"/>; empty for a zone's.</summary>
        public ulong[] Granted { get; init; } = [];

        /// <summary>The block writing it, by section and index, a section's own block at index -1 (decision 285); a zone's has none.</summary>
        public (Type? Section, int Index) Writer { get; init; } = (null, -1);

        /// <summary>A written one's rule, for the inspector's line; null for a zone's.</summary>
        public Authoring.WhileRule? Rule { get; init; }

        /// <summary>
        /// Its condition compiled for a type holding it (decisions 287 and 331), what carries it
        /// left to the type's own count of what it holds: a <c>shared</c> block's, or a named
        /// trait's a type may hold through <c>shared</c>. Null where it never runs on a type, or
        /// reads what a type doesn't evaluate yet (a threshold, decision 288).
        /// </summary>
        public ConditionStep[]? TypeSteps { get; init; }

        /// <summary>Its bit among what a type's <c>while</c>s hold: a written one's <see cref="Slot"/>, a <c>shared</c> one's after them; -1 for a zone's.</summary>
        public int TypeSlot { get; init; } = -1;
    }

    /// <summary>Every <c>while</c>, by number.</summary>
    public IReadOnlyList<WhileInfo> All => _all;

    /// <summary>Every written <c>while</c>, by its bit in <see cref="TraitBits.Holds"/>.</summary>
    public IReadOnlyList<WhileInfo> Written => _written;

    /// <summary>Every <c>while</c> a <c>shared</c> block writes (decision 287), in its order after the written ones' slots.</summary>
    public IReadOnlyList<WhileInfo> Shared => _shared;

    /// <summary>How many bits a type's <c>while</c>s take: the written ones', then the <c>shared</c> ones'.</summary>
    public int TypeCount => _written.Count + _shared.Count;

    /// <summary>Numbers the <c>while</c> a gauge's zone is lowered into (decision 198).</summary>
    /// <returns>Its number.</returns>
    public int AddZone(int gauge, int zone)
    {
        var number = _all.Count;
        _all.Add(new WhileInfo(number, gauge, zone, []));
        return number;
    }

    /// <summary>Numbers a written <c>while</c>, its bit the next of <see cref="TraitBits.Holds"/>.</summary>
    /// <returns>Its number.</returns>
    /// <exception cref="InvalidOperationException">A <c>shared</c> one was numbered: its type bit would come before this one's.</exception>
    public int AddWritten(WhileInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (_shared.Count > 0)
        {
            throw new InvalidOperationException(
                "Number every written `while` before the `shared` ones: their type bits come after."
            );
        }
        var number = _all.Count;
        var numbered = info with
        {
            Number = number,
            Gauge = -1,
            Zone = -1,
            Slot = _written.Count,
            TypeSlot = _written.Count,
        };
        _all.Add(numbered);
        _written.Add(numbered);
        return number;
    }

    /// <summary>
    /// Numbers a <c>while</c> a <c>shared</c> block writes (decision 287): it runs on its type only,
    /// so it takes no bit of <see cref="TraitBits.Holds"/>, its type bit after every written one's.
    /// </summary>
    /// <returns>Its number.</returns>
    public int AddShared(WhileInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var number = _all.Count;
        var numbered = info with
        {
            Number = number,
            Gauge = -1,
            Zone = -1,
            Slot = -1,
            TypeSlot = _written.Count + _shared.Count,
        };
        _all.Add(numbered);
        _shared.Add(numbered);
        return number;
    }
}
