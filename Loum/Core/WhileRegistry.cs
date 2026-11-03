using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// Every <c>while</c> of a sim, numbered (decisions 198 and 199): a trait held while its condition
/// holds, with what it grants. The bake numbers the data's; in c1a those are a gauge's zones, each
/// lowered into the trait its zone holds while the unit is in it (decision 198). Read by the
/// <c>while</c> service and the inspector; filled before the first tick and only read after, so
/// the workers read it with no lock.
/// </summary>
internal sealed class WhileRegistry
{
    private readonly List<WhileInfo> _all = [];

    /// <summary>
    /// One <c>while</c>: its number (its place in <see cref="All"/>, kept for the inspector and the
    /// save, decision 199), where the data writes it (in c1a, a gauge's zone, by the
    /// gauge's index in <see cref="SimContent.GaugeInfos"/> and the zone's), and its grants: its
    /// trait's modifiers summed per stat, in the order each stat first comes (decision 175).
    /// </summary>
    internal sealed record WhileInfo(int Number, int Gauge, int Zone, (Entity Stat, StatMods Mods)[] Grants);

    /// <summary>Every <c>while</c>, by number.</summary>
    public IReadOnlyList<WhileInfo> All => _all;

    /// <summary>Numbers the <c>while</c> a gauge's zone is lowered into (decision 198).</summary>
    /// <returns>Its number.</returns>
    public int AddZone(int gauge, int zone, (Entity Stat, StatMods Mods)[] grants)
    {
        var number = _all.Count;
        _all.Add(new WhileInfo(number, gauge, zone, grants));
        return number;
    }
}
