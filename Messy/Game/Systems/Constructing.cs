using Loum.Core;
using Loum.Ecs;
using Messy.Game.Commands;
using Messy.Game.Tables;

namespace Messy.Game.Systems;

/// <summary>Every entity that stands but doesn't walk: a building's, which RemoveBuilding looks its id up among.</summary>
[Read<SimId>, Read<Position>, Without<Mobile>]
internal readonly partial struct StandingQuery;

/// <summary>
/// Building sites placed in play (decisions 497, 498 and 507): it handles <see cref="PlaceBuilding"/>, a building
/// holding <c>constructible</c>, checked by <see cref="Placement"/> against <c>footprint</c>'s tiles, put on the
/// map through <see cref="Mapping"/>, and spawned as its entity at its point, its <c>placed</c> <see cref="Position"/>;
/// and <see cref="RemoveBuilding"/>, one taken off the map, its tiles freed, and its entity despawned (#280), found by its
/// id among the entities that stand without <c>mobile</c>'s <see cref="Mobile"/>.
/// Construction's progress, <c>constructible</c>'s points, comes with #282.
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
        if (map.ReadOnly)
        {
            _rejections.Reject(command.Stamp, (int)PlaceRefusal.ReadOnlyMap);
            return;
        }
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
        // finds a building placed there since, on the same tick.
        if (_spawning.DespawnAsked(id) || StandingAt(id) is not { } at || BuildingAt(map, at) is not { } building)
        {
            _rejections.Reject(command.Stamp, (int)RemoveRefusal.NoSuchBuilding);
            return;
        }
        // Its entity let go first, as a placement asks for it first: Despawn only queues, and refuses none found standing
        // whose removal isn't asked yet. The map rid of it before its routes are edited, so they read its tiles free:
        // the rectangle the placement edited, its centre tile the one its point is the centre of, clipped to the map for
        // a building a dev load kept across data that changed its tiles (decision 396).
        _spawning.Despawn(id);
        map.Remove(building.Placed);
        var (x, y) = (at.X / MessyMap.TileSize, at.Y / MessyMap.TileSize);
        var (dx, dy, width, height) = _buildings.Bounds(building.Number);
        int left = Math.Max(0, x + dx),
            top = Math.Max(0, y + dy),
            right = Math.Min(map.Size, x + dx + width),
            bottom = Math.Min(map.Size, y + dy + height);
        if (right > left && bottom > top)
            _mapping.Edited(tick, left, top, right - left, bottom - top);
    }

    // Where the entity `id` stands, if it stands and doesn't walk; null when no such entity is alive, a walker's id among
    // them. A building placed this tick isn't one yet: its entity is spawned after the commands.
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

    // The building placed on `map` at `at`, its map object and its number; null when none stands exactly there, or it
    // was taken off already, by an earlier removal this tick among them.
    private static (PlacedObject Placed, int Number)? BuildingAt(MessyMap map, Position at)
    {
        foreach (var placed in map.Placed)
        {
            if (placed.At == at && map.Objects.IsBuilding(placed.Entry))
                return (placed, map.Objects.BuildingNumber(placed.Entry));
        }
        return null;
    }
}
