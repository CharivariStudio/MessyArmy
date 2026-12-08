using Loum.Authoring;

namespace Messy.Game;

/// <summary>
/// A thing placed on the map (<c>map_objects:</c>): by the level, the map's generator or a producer, never built. A
/// tree or a boulder; what it blocks is its entry in <c>footprints:</c> (decisions 437 and 441).
/// </summary>
[SectionData("map_objects")]
public partial struct MapObjectEntry
{
    /// <summary>Its traits: what it holds to harvest, what it does when emptied.</summary>
    public TraitBlock Traits;

    private static void Check(in MapObjectEntry entry, Id<MapObjectEntry> self, DataCheck check)
    {
        // Each map object the map's generator places (decision 437, MessyMap.Placing) has a footprint: said at it.
        var key = check.Data.Key(self);
        foreach (var (placed, _) in MessyMap.Placing)
        {
            if (placed == key && !check.Data.TryFind<FootprintEntry>(key, out _))
            {
                check.Error(
                    nameof(Traits),
                    $"The map's generator places `{key}` (decision 437), which has no entry in `footprints:`: draw its collision shape and run Write footprints (decision 441)."
                );
            }
        }
        // What's of the whole section is said once, at its first entry: the map objects the generator places exist.
        if (!ReferenceEquals(check.Data.Ids<MapObjectEntry>()[0], self))
            return;
        foreach (var (placed, _) in MessyMap.Placing)
        {
            if (!check.Data.TryFind<MapObjectEntry>(placed, out _))
            {
                check.Error(
                    nameof(Traits),
                    $"The map's generator places `{placed}` (decision 437), which `map_objects:` doesn't have: add `{placed}`, and its footprint."
                );
            }
        }
    }
}
