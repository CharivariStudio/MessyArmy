using Loum.Authoring;

namespace Messy.Game.Traits;

/// <summary>
/// <c>placed</c>: the entity stands somewhere on the map (decision 508), a <see cref="Position"/> its own. It owns
/// that component: no other trait bakes it. Written once in the <c>traits:</c> block of a section whose entries stand
/// on the map (decision 285), <c>units:</c> and <c>buildings:</c>, so each of their entries has it.
/// </summary>
[TraitData("placed", On = [typeof(UnitEntry), typeof(BuildingEntry)], Sharing = Sharing.Never)]
public partial struct PlacedData
{
    // Nowhere until a system puts it somewhere: a mobile unit by Messy's start (Mapping) or the walk's first pass over
    // one spawned in play (#108), a building by the Buildings system, which spawns it at its point (decision 507). A
    // unit that isn't mobile has its Position but stays nowhere: no system places one yet.
    private static void Bake(in PlacedData placed, TraitBake bake)
    {
        bake.Set(Position.Nowhere);
    }
}
