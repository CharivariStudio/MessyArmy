using Loum.Authoring;
using Loum.Core;
using Messy.Game.Traits;

namespace Messy.Game;

/// <summary>A unit (<c>units:</c>): what's spawned, one of a faction.</summary>
[SectionData("units", Spawns = true)]
public partial struct UnitEntry
{
    /// <summary>The faction it belongs to.</summary>
    public Id<FactionEntry> Is;

    /// <summary>The unit's own traits, the named traits it includes, its needs among them (decision 277).</summary>
    public TraitBlock Traits;

    // Decision 425: a unit moves by a kind of movement some terrain lists, or it could cross nothing. And decision
    // 474, said once at the first unit: the route kinds the units use, at most what a map holds routes for.
    private static void Check(in UnitEntry unit, Id<UnitEntry> self, DataCheck check)
    {
        if (ReferenceEquals(check.Data.Ids<UnitEntry>()[0], self))
            CheckRouteKinds(check);
        if (!unit.Traits.TryGet<MobileData>(out var mobile))
            return;
        // Decision 508: a unit walks from where it stands, its `Position`, which `placed` alone bakes.
        if (!unit.Traits.Has<PlacedData>())
        {
            check.Error(
                nameof(Traits),
                $"`{check.Data.Key(self)}` is `mobile` but not `placed`: it would walk from nowhere. Write `placed: {{}}` in the `traits:` block of `units:`, so every unit stands on the map (decision 508)."
            );
        }
        var moves = mobile.Moves ?? MessyTerrains.Walk;
        if (MessyTerrains.KindIn(check.Data, moves, mobile.Body is { } body ? check.Data.Key(body) : null) >= 0)
            return;
        var said = mobile.Moves is null ? ", as a `mobile` unit that doesn't say `moves`" : "";
        check.Error(
            nameof(Traits),
            $"`{check.Data.Key(self)}` moves by `{moves}`{said}, which no terrain lists in its `cost`: it could cross nothing. List `{moves}` in the `cost` of the terrains it crosses, or write another `moves`."
        );
    }

    // Decision 474: each pair of a kind of movement and a body the units use is a set of the map's routes, reported to
    // the designer, at most `Map.MaxKinds` of them.
    private static void CheckRouteKinds(DataCheck check)
    {
        var terrains = MessyTerrains.Of(check.Data);
        if (terrains.Kinds == 0)
            return;
        var names = new string[terrains.Kinds];
        for (var kind = 0; kind < names.Length; kind++)
            names[kind] = terrains.Body(kind) is null ? $"{terrains.Name(kind)} (point)" : terrains.Name(kind);
        var listed = names.AsValueEnumerable().JoinToString(", ");
        var count = names.Length == 1 ? "1 kind" : $"{names.Length} kinds";
        check.Note($"{count} of movement for routes: {listed}.");
        if (terrains.Kinds > Map.MaxKinds)
        {
            check.Error(
                nameof(Traits),
                $"The units move by {terrains.Kinds} pairs of a kind of movement and a body ({listed}): a map holds routes for at most {Map.MaxKinds}, each pair a set of them. Give the units of a `moves` fewer bodies."
            );
        }
    }
}
