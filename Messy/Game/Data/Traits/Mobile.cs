using Loum.Authoring;

namespace Messy.Game.Traits;

/// <summary>
/// A unit that walks (<c>mobile: { speed: 2.5, moves: walk, body: large }</c>, decisions 374, 411, 425 and 474): it
/// gets a <see cref="Walk"/>, and its speed and its route kind, its kind of movement and its body, as a
/// <see cref="Mobile"/>. It walks from where it stands, a <see cref="Position"/> that <c>placed</c> gives (decision
/// 508): <c>check</c> refuses a <c>mobile</c> unit without it.
/// </summary>
[TraitData("mobile", On = [typeof(UnitEntry)], Sharing = Sharing.Never)]
public partial struct MobileData
{
    /// <summary>
    /// Tiles per second on a terrain costing 1, more than 0 and less than 1000: whole milli-tiles per tick (2.5 at 20
    /// ticks a second is 125). On a terrain costing more it's divided by the cost.
    /// </summary>
    [Speed(Min = 0, Max = 1000, Exclusive = true)]
    public long Speed;

    /// <summary>
    /// How it moves (decision 425): a kind of movement, one the terrains' <c>cost</c> list, <c>walk</c> when it
    /// doesn't say. It crosses the terrains that list its kind, at the cost they give it.
    /// </summary>
    public string? Moves;

    /// <summary>
    /// Its body (decision 474), one of <c>bodies:</c>: a disc it keeps clear of map objects and of the tiles it can't
    /// cross. None, a point of radius 0. Each pair of a kind of movement and a body units use is a set of the map's
    /// routes.
    /// </summary>
    public Id<BodyEntry>? Body;

    // Its walk starts where it stands, placed by Messy's start (MapSystem) or by the walk's first pass over a unit
    // spawned in play (#108), its goal there; where it stands, its `Position`, is `placed`'s (decision 508). Its kind
    // of movement is one the terrains list, or `check` refused the data; were none to list it, its route kind's place
    // is -1, one that crosses nothing and is never searched for.
    private static void Bake(in MobileData mobile, TraitBake bake)
    {
        var body = mobile.Body is { } named ? bake.Data.Key(named) : null;
        var kind = MessyTerrains.KindIn(bake.Data, mobile.Moves ?? MessyTerrains.Walk, body);
        bake.Set(new Mobile { Speed = (int)mobile.Speed, Kind = kind });
        bake.Set(new Walk());
    }
}
