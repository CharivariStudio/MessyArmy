using Loum.Core;
using Messy.Game.Commands;
using Messy.Game.Tables;

namespace Messy.Game.Systems;

/// <summary>
/// Building sites placed in play (decisions 497, 498 and 507): it handles <see cref="PlaceBuilding"/>, a building
/// holding <c>constructible</c>, checked by <see cref="Placement"/> against <c>footprint</c>'s tiles, put on the
/// map through <see cref="Mapping"/>, and spawned as its entity at its point, its <c>placed</c> <see cref="Position"/>.
/// Construction's progress, <c>constructible</c>'s points, comes with #282.
/// </summary>
internal sealed class Constructing : ISystem, ICommandHandler<PlaceBuilding>
{
    private readonly Mapping _mapping;
    private readonly BuildingIndices _buildings;
    private readonly CommandRejections _rejections;
    private readonly Spawning _spawning;

    [NotSimState("scratch: a PlaceBuilding's answer, read by nothing once it's judged")]
    private readonly PlaceAnswer _answer;

    internal Constructing(SystemSetup setup, Mapping mapping)
    {
        _mapping = mapping;
        _buildings = mapping.Map.Objects.Buildings;
        _rejections = setup.Rejections();
        _spawning = setup.Spawning();
        _answer = new PlaceAnswer(_buildings.MostTiles);
        setup.Handle<PlaceBuilding>(this);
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
        Placement.Check(map, _buildings, number, x, y, _answer);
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
}
