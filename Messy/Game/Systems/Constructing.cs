using Loum.Core;
using Loum.Ecs;
using Messy.Game.Commands;
using Messy.Game.Tables;

namespace Messy.Game.Systems;

/// <summary>
/// Every entity that stands without <c>mobile</c>'s <see cref="Mobile"/>: where RemoveBuilding reads a building's
/// point, once Spawning's <c>EntryOf</c> said the id is a building's. A unit never is one, so the pass skips the walkers.
/// </summary>
[Read<SimId>, Read<Position>, Without<Mobile>]
internal readonly partial struct StandingQuery;

/// <summary>
/// Building sites placed in play (decisions 497, 498 and 507): it handles <see cref="PlaceBuilding"/>, a building
/// holding <c>constructible</c>, checked by <see cref="Placement"/> against <c>footprint</c>'s tiles, put on the
/// map through <see cref="Mapping"/>, and spawned as its entity at its point, its <c>placed</c> <see cref="Position"/>;
/// and <see cref="RemoveBuilding"/>, its mirror (#280): the entity's own building, which Spawning gives back from its
/// id, and its point, read among the entities that stand without <c>mobile</c>'s <see cref="Mobile"/>, find the map
/// object its placement added, taken off the map, its tiles freed, and the entity despawned. Construction's progress, <c>constructible</c>'s points, comes with #282.
/// </summary>
internal sealed class Constructing : ISystem, ICommandHandler<PlaceBuilding>, ICommandHandler<RemoveBuilding>
{
    private readonly Mapping _mapping;
    private readonly BuildingIndices _buildings;
    private readonly PlacementRules _rules;
    private readonly CommandRejections _rejections;
    private readonly Spawning _spawning;
    private readonly StandingQuery _standing;

    [NotSimState("scratch: a PlaceBuilding's answer, read by nothing once it's judged")]
    private readonly PlaceAnswer _answer;

    internal Constructing(SystemSetup setup, Mapping mapping)
    {
        _mapping = mapping;
        _buildings = mapping.Map.Objects.Buildings;
        _rules = new PlacementRules(_buildings, mapping.Map.Terrains);
        _rejections = setup.Rejections();
        _spawning = setup.Spawning();
        _standing = StandingQuery.Build(setup.World);
        _answer = new PlaceAnswer(_buildings.MostTiles);
        setup.Handle<PlaceBuilding>(this);
        setup.Handle<RemoveBuilding>(this);
    }

    /// <inheritdoc/>
    public void Run(in Tick tick) { }

    /// <inheritdoc/>
    public void Handle(in Tick tick, in Command<PlaceBuilding> command)
    {
        var map = _mapping.Map;
        var (x, y) = (command.Value.X, command.Value.Y);
        var number = _buildings.Index.NumberOf(command.Value.Building);
        // A read-only map refused first by the rule itself, as a presenter's ghost sees it.
        Placement.Check(map, _rules, number, x, y, _answer);
        if (_answer.Refusal is { } refusal)
        {
            _rejections.Reject(command.Stamp, (int)refusal);
            return;
        }
        // Its entity asked first: Spawn checks its prefab and only queues, so a refusal leaves the map as it was; once
        // Placement.Check passed, Add and Edited can't throw.
        var at = MessyMap.Centre(x, y);
        _spawning.Spawn<BuildingEntry, Position>(_buildings.Index.IdOf(number), at);
        map.Add(new PlacedObject(at, map.Objects.BuildingKind(number)));
        var (dx, dy, width, height) = _buildings.Bounds(number);
        _mapping.Edited(tick, x + dx, y + dy, width, height);
    }

    /// <inheritdoc/>
    public void Handle(in Tick tick, in Command<RemoveBuilding> command)
    {
        var map = _mapping.Map;
        if (map.ReadOnly)
        {
            _rejections.Reject(command.Stamp, (int)RemoveRefusal.ReadOnlyMap);
            return;
        }
        var id = command.Value.Building;
        // An id whose removal is asked already this tick still stands until the Spawning slot: refused before its point
        // finds a building of its key placed there since, on the same tick. Its map object is the one at its point of
        // its own building: two buildings may share a point, one's free centre tile under the other (decision 500), but
        // never of one key, whose covered tiles would overlap.
        if (
            _spawning.DespawnAsked(id)
            || NumberOf(id) is not { } number
            || StandingAt(id) is not { } at
            || PlacedAt(map, at, map.Objects.BuildingKind(number)) is not { } placed
        )
        {
            _rejections.Reject(command.Stamp, (int)RemoveRefusal.NoSuchBuilding);
            return;
        }
        // Its entity let go first, as a placement asks for it first: Despawn only queues, and refuses none found standing
        // whose removal isn't asked yet. The map rid of it before its routes are edited, so they read its tiles free:
        // the rectangle the placement edited, its centre tile the one its point is the centre of, clipped to the map for
        // a building a dev load kept across data that changed its tiles (decision 396).
        _spawning.Despawn(id);
        map.Remove(placed);
        var (x, y) = (at.X / MessyMap.TileSize, at.Y / MessyMap.TileSize);
        var (dx, dy, width, height) = _buildings.Bounds(number);
        int left = Math.Max(0, x + dx),
            top = Math.Max(0, y + dy),
            right = Math.Min(map.Size, x + dx + width),
            bottom = Math.Min(map.Size, y + dy + height);
        if (right > left && bottom > top)
            _mapping.Edited(tick, left, top, right - left, bottom - top);
    }

    // The number of the building the entity `id` was spawned from, Spawning's mirror of its spawn; null when no entity
    // alive has that id, or it isn't a building's.
    private int? NumberOf(SimId id) =>
        _spawning.EntryOf<BuildingEntry>(id) is { } entry
        && _buildings.Index.NumberOf(entry.AsRef) is >= 0 and var number
            ? number
            : null;

    // Where the entity `id` stands, if it stands and doesn't walk; null when no such entity is alive.
    private Position? StandingAt(SimId id)
    {
        foreach (var chunk in _standing)
        {
            var ids = chunk.SimId;
            for (var i = 0; i < ids.Length; i++)
            {
                if (ids[i] == id)
                    return chunk.Position[i];
            }
        }
        return null;
    }

    // The object of kind `kind` placed on `map` at `at`; null when none stands exactly there, or it was taken off
    // already, by an earlier removal this tick among them.
    private static PlacedObject? PlacedAt(MessyMap map, Position at, int kind)
    {
        foreach (var placed in map.Placed)
        {
            if (placed.At == at && placed.Entry == kind)
                return placed;
        }
        return null;
    }
}
