using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Values;
using Messy.Game.Commands;
using Messy.Game.Queries;
using Messy.Game.Tables;

namespace Messy.Game.Systems;

/// <summary>
/// Building sites placed in play (decisions 497, 498 and 507): it handles <see cref="PlaceBuilding"/>, a building
/// holding <c>constructible</c>, checked by <see cref="Placement"/> against <c>footprint</c>'s tiles, put on the
/// map through <see cref="MapSystem"/>, and spawned as its entity at its point, its <c>placed</c>
/// <see cref="Position"/>, given its <see cref="Construction"/> unless its <c>points</c> are 0 (decision 510);
/// and <see cref="RemoveBuilding"/>, its mirror (#280): the entity's own building, which SpawnSystem gives back from
/// its id, and its point, read among the entities that stand without <c>mobile</c>'s <see cref="Mobile"/>, find the map
/// object its placement added, taken off the map, its tiles freed, and the entity despawned. And who builds them (#282):
/// <see cref="AssignBuilder"/> gives a unit holding <c>builder</c> (what <c>jobs.build</c> requires, read through
/// <see cref="Assigning.CanTake{T}"/>) a <see cref="BuildJob"/> on the task layer, its spot beside the site, a site
/// built already refused; its pass reads each builder whose job is active, its <c>placed</c> <see cref="Position"/>,
/// <c>mobile</c>'s <see cref="Walk"/> and <see cref="Mobile"/> and <c>builder</c>'s <see cref="TraitComponents.Builder"/>,
/// and walks it to its spot (<see cref="MovementSystem.Send"/>), the walk marked as its task's
/// (<see cref="OrderWalk"/>) until it's there; a spot no route reaches is rejected on its order's tick and its job
/// cancelled, and a job whose site is gone is cancelled, its unit stopped where it is (decision 513). Then it builds
/// (decision 502): each site's builders standing at their spot start it once they fill
/// <c>constructible.requires.families</c> (each family's count, then <c>any</c>), and from then on add their
/// <c>builder.rate</c> each tick to its <see cref="Construction"/>, whoever is there; at its points' worth it's built,
/// its construction taken off, every builder's job completed (paused ones too), and <see cref="SiteBuilt"/> told, its
/// <c>on_built</c> hooks firing, the sites built on one tick in id order. It answers <see cref="CanPlace"/> by the same
/// check over the map as the last tick left it (#383).
/// </summary>
internal sealed class ConstructionSystem
    : ISystem,
        ICommandHandler<PlaceBuilding>,
        ICommandHandler<RemoveBuilding>,
        ICommandHandler<AssignBuilder>,
        IQueryHandler<CanPlace, PlaceTile>
{
    private readonly MapSystem _mapping;
    private readonly BuildingIndices _buildings;
    private readonly PlacementRules _rules;
    private readonly CommandRejections _rejections;
    private readonly SpawnSystem _spawning;
    private readonly StandingQuery _standing;
    private readonly Assigning _assigning;
    private readonly MovementSystem _walking;
    private readonly BuilderQuery _builders;

    private readonly SiteQuery _sites;
    private readonly EventPublisher<SiteBuilt> _built;
    private readonly long _perPoint; // a point's worth of a tick's rates: Bounded.Scale × ticks per second
    private readonly int _buildLayer; // the build job's layer, the task's (decision 513)
    private readonly EntryIndex<UnitEntry> _units; // the unit entries, numbered as `_familyOf` indexes them

    [NotSimState("fixed at setup: each unit entry's family, read from the data")]
    private readonly Ref<FamilyEntry>[] _familyOf; // each unit entry's family, by its number in `_units`

    [NotSimState("scratch: this tick's builders at their spot, each with its site and rate; empty between ticks")]
    private readonly List<(SimId Site, SimId Unit, int Rate)> _working = [];

    [NotSimState("scratch: the families of a site's builders, for its quota, grown as needed; read within a tick")]
    private Ref<FamilyEntry>[] _families = new Ref<FamilyEntry>[16];

    [NotSimState("scratch: the sites built this tick, told by id (D5); empty between ticks")]
    private readonly List<(SimId Site, Entity Building)> _done = [];

    [NotSimState("scratch: a PlaceBuilding's answer, read by nothing once it's judged")]
    private readonly PlaceAnswer _answer;

    [NotSimState("scratch: a CanPlace's check, copied into the asker's answer between two ticks")]
    private readonly PlaceAnswer _asked;

    [NotSimState(
        "scratch: this tick's AssignBuilder orders by unit, the last one's stamp, for a refusal told on their tick; emptied by the pass"
    )]
    private readonly Dictionary<SimId, CommandStamp> _orders = [];

    [NotSimState(
        "scratch: this tick's AssignBuilder orders no route answers, told after the pass in the commands' order (decision 402); empty between ticks"
    )]
    private readonly List<CommandStamp> _unreachable = [];

    internal ConstructionSystem(SystemSetup setup, MapSystem mapping, MovementSystem walking)
    {
        _mapping = mapping;
        _buildings = mapping.Map.Objects.Buildings;
        _rules = new PlacementRules(_buildings, mapping.Map.Terrains);
        _rejections = setup.Rejections();
        _spawning = setup.SpawnSystem();
        _standing = StandingQuery.Build(setup.World);
        _answer = new PlaceAnswer(_buildings.MostTiles);
        _asked = new PlaceAnswer(_buildings.MostTiles);
        _assigning = setup.Assigning();
        _assigning.Register<BuildJob>();
        _sites = SiteQuery.Build(setup.World);
        _built = setup.Publisher<SiteBuilt>();
        _perPoint = (long)Bounded.Scale * setup.Data.TicksPerSecond;

        // A unit's entry is its faction's (`is:`), whose `is:` is its family: what requires.families counts it as.
        var data = setup.Data;
        _units = EntryIndex<UnitEntry>.Of(data);
        _familyOf = new Ref<FamilyEntry>[_units.Count];
        for (var number = 0; number < _units.Count; number++)
        {
            var unit = data.Entry(_units.IdOf(number));
            var faction = data.Entry(unit.Is);
            _familyOf[number] = faction.Is.AsRef;
        }

        // Decision 513: MovementSystem stops a task's walk once its unit holds nothing on the move's layer, so a build is there
        // too; the data says where each job is. MovementSystem is set up first, its move job registered.
        _buildLayer = _assigning.LayerOf<BuildJob>();
        if (_buildLayer != _assigning.LayerOf<MoveJob>())
        {
            throw new InvalidOperationException(
                "jobs.build is on jobs.move's layer, the task's: MovementSystem stops a task's walk by that layer (decision 513)."
            );
        }
        _walking = walking;
        _builders = BuilderQuery.Build(setup.World);
        setup.Handle<PlaceBuilding>(this);
        setup.Handle<RemoveBuilding>(this);
        setup.Handle<AssignBuilder>(this);
        setup.Answer<CanPlace, PlaceTile>(this);
    }

    /// <summary>
    /// Whether the building <paramref name="query"/> names may stand where it asks (#383, decision 517 amended): the
    /// check <see cref="PlaceBuilding"/> runs, over the map as the last tick left it, its tiles each with its status. A
    /// point off the map that no tile of the footprint is, its centre tile left free, is told as a tile of its own,
    /// off the map, so the answer's worst status is always the check's refusal.
    /// </summary>
    public void Answer(in CanPlace query, Answer<PlaceTile> answer)
    {
        Placement.Check(_mapping.Map, _rules, query.Building, query.X, query.Y, _asked);
        var off = false;
        foreach (var tile in _asked.Tiles)
        {
            answer.Add(tile);
            off |= tile.Status == TileStatus.OffMap;
        }
        if (_asked.Refusal == PlaceRefusal.OffMap && !off)
            answer.Add(new PlaceTile(query.X, query.Y, TileStatus.OffMap));
    }

    /// <inheritdoc/>
    public void Run(in Tick tick)
    {
        // A tick that threw leaves its scratch behind: a sim carrying on mustn't count those builders twice.
        _working.Clear();
        _done.Clear();
        var now = tick.Number;
        foreach (var builder in _builders)
        {
            ref var job = ref builder.BuildJob;
            var unit = builder.SimId;
            // Its site removed: nothing left to build. A removal's despawn applies at the slot before this pass, so the
            // site is gone by now. Its walk keeps its mark, so MovementSystem stops the unit where it is (decision
            // 513).
            if (!_spawning.IsAlive(job.Target))
            {
                _assigning.Cancel<BuildJob>(unit);
                continue;
            }
            if (builder.Position == job.Spot)
            {
                // There (step 5 builds): the walk that took it there is over, its mark taken off once.
                if (job.Sent != 0)
                {
                    job.Sent = 0;
                    _spawning.Remove<OrderWalk>(unit);
                }
                // One that lost `builder` (a dev load across a data edit) keeps its job, adding nothing.
                _working.Add((job.Target, unit, builder.HasBuilder ? builder.Builder.Rate.Value : 0));
                continue;
            }
            // On its way: to the spot, or to where its kind reaches it now, where MovementSystem takes a walk sent there, a map
            // edit since it was sent having moved it as it moves an order onto a closed point, the walk given all the
            // same. A walk it didn't send (a move's onto the spot, which the job replaced) made its own, once.
            var kind = builder.Mobile.Kind;
            var reached = builder.Walk.Goal == job.Spot ? job.Spot : _mapping.Map.Reachable(kind, job.Spot);
            if (reached is { } goal && builder.Walk.Goal == goal)
            {
                job.Spot = goal;
                if (job.Sent == 0)
                {
                    job.Sent = now;
                    _spawning.Add<OrderWalk>(unit);
                }
                continue;
            }
            // Not there and not going: just given, resumed from under a need, or its walk cut. Refused last tick, or no
            // route there, it goes nowhere: its job cancelled, its walk what it was, no task's to stop. The refusal last
            // tick is what Reaches foresees today, but checked on its own: a refusal it didn't foresee would have the
            // pass send the walk again every tick, unseen. Ticks count from 1, so a sent tick is never 0.
            if (
                (job.Sent > 0 && job.Sent == now - 1)
                || reached is not { } spot
                || !_walking.Reaches(builder.Position, spot, kind)
            )
            {
                if (_orders.TryGetValue(unit, out var stamp))
                    _unreachable.Add(stamp);
                _assigning.Cancel<BuildJob>(unit);
                _spawning.Remove<OrderWalk>(unit);
                continue;
            }
            job.Spot = spot;
            job.Sent = now;
            _walking.Send(tick, unit, spot);
            _spawning.Add<OrderWalk>(unit); // its walk the job's, stopped if the job goes otherwise (decision 513)
        }
        Build();
        // Decision 402: told in the commands' order, not the rows', which a load changes. All are this tick's.
        _unreachable.Sort(
            static (a, b) => a.Player != b.Player ? a.Player.CompareTo(b.Player) : a.Sequence.CompareTo(b.Sequence)
        );
        foreach (var stamp in _unreachable)
            _rejections.Reject(stamp, (int)BuilderRefusal.Unreachable);
        _unreachable.Clear();
        _orders.Clear();
    }

    // Each site its builders work on, those standing at their spot: started once they fill its requires.families, then
    // their builder.rate summed each tick; built at its points' worth, every holder of its job (paused ones too) having
    // its job completed and SiteBuilt told, in id order (D5: the sites' rows come in another order after a load). A
    // pass over the sites, each reading the tick's few builders at work.
    private void Build()
    {
        if (_working.Count == 0)
            return;
        foreach (var site in _sites)
        {
            ref var c = ref site.Construction;
            var (count, rates) = Working(site.SimId);
            if (count == 0)
                continue;
            if (!c.Started)
            {
                if (Quota(site.SimId) is { } quota && !quota.FilledBy(Families(site.SimId, count)))
                    continue;
                c.Started = true;
            }
            // Whole points as a tick's rates add up to them, the rest kept for the next tick.
            c.Part += rates;
            c.Progress += c.Part / _perPoint;
            c.Part %= _perPoint;
            if (c.Progress >= c.Points)
                _done.Add((site.SimId, site.Entity)); // its construction taken off this tick: no one reads it capped
        }
        _done.Sort(static (a, b) => a.Site.Value.CompareTo(b.Site.Value)); // a site once a tick: no tie
        foreach (var (id, building) in _done)
        {
            // Its crew holds every job on it: only the build jobs end, not a need seen to there by a unit whose build,
            // paused under it, is another site's. The crew is valid until the slot: Complete only asks.
            foreach (var holder in _assigning.On(id))
            {
                if (holder.Layer == _buildLayer && _assigning.Holds<BuildJob>(holder.Unit))
                    _assigning.Complete<BuildJob>(holder.Unit);
            }
            _spawning.Remove<Construction>(id); // built: a placed building holding none
            _built.Publish(new SiteBuilt(id, building));
        }
        _done.Clear();
        _working.Clear();
    }

    // The builders of `site` at their spot this tick: how many, and their builder.rate summed. Linear: the tick's
    // builders at work are few.
    private (int Count, long Rates) Working(SimId site)
    {
        var (count, rates) = (0, 0L);
        foreach (var (at, _, rate) in _working)
        {
            if (at == site)
                (count, rates) = (count + 1, rates + rate);
        }
        return (count, rates);
    }

    // The families of the `count` builders of `site` at their spot, for its quota: read only before it starts.
    private ReadOnlySpan<Ref<FamilyEntry>> Families(SimId site, int count)
    {
        if (_families.Length < count)
            _families = new Ref<FamilyEntry>[Math.Max(count, _families.Length * 2)];
        var filled = 0;
        foreach (var (at, unit, _) in _working)
        {
            if (at == site)
                _families[filled++] = FamilyOf(unit);
        }
        return _families.AsSpan(0, filled);
    }

    // The family of the unit `id`: none (default) for an entity spawned from no unit entry, which counts toward `any`
    // alone.
    private Ref<FamilyEntry> FamilyOf(SimId id) =>
        _spawning.EntryOf<UnitEntry>(id) is { } entry && _units.NumberOf(entry.AsRef) is >= 0 and var number
            ? _familyOf[number]
            : default;

    // The families a site waits for before it starts, its building's requires.families; null for none.
    private IdQuota<FamilyEntry>? Quota(SimId site) =>
        NumberOf(site) is { } number ? _buildings.Families(number) : null;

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
        var site = _spawning.Spawn<BuildingEntry, Position>(_buildings.Index.IdOf(number), at);
        // Decision 510: its construction is play's, taken off once it's built (#282); one of no points is built as
        // it's placed. Applied at the slot with its spawn, after it.
        if (_buildings.Points(number) is > 0 and var points)
            _spawning.Add(site, new Construction(points, 0, 0, false));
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
        // An id whose removal is asked already this tick still stands until SpawnSystem's slot: refused before its
        // point finds a building of its key placed there since, on the same tick. Its map object is the one at its
        // point of its own building: two buildings may share a point, one's free centre tile under the other (decision
        // 500), but never of one key, whose covered tiles would overlap.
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

    // The number of the building the entity `id` was spawned from, SpawnSystem's mirror of its spawn; null when no
    // entity alive has that id, or it isn't a building's.
    private int? NumberOf(SimId id) =>
        _spawning.EntryOf<BuildingEntry>(id) is { } entry
        && _buildings.Index.NumberOf(entry.AsRef) is >= 0 and var number
            ? number
            : null;

    // Where the entity `id` stands, if it stands and doesn't walk; null when no such entity is alive.
    private Position? StandingAt(SimId id)
    {
        foreach (var chunk in _standing.Chunks)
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

    /// <inheritdoc/>
    public void Handle(in Tick tick, in Command<AssignBuilder> command)
    {
        var (unit, site) = (command.Value.Unit, command.Value.Site);
        // Alive, not only asked: CanTake reads the traits of a living unit alone, so one spawned this tick is no unit yet.
        if (!_spawning.IsAlive(unit) || _spawning.DespawnAsked(unit))
        {
            _rejections.Reject(command.Stamp, (int)BuilderRefusal.NoSuchUnit);
            return;
        }
        if (!_assigning.CanTake<BuildJob>(unit))
        {
            _rejections.Reject(command.Stamp, (int)BuilderRefusal.NotABuilder);
            return;
        }
        if (_spawning.DespawnAsked(site) || NumberOf(site) is not { } number || StandingAt(site) is not { } at)
        {
            _rejections.Reject(command.Stamp, (int)BuilderRefusal.NoSuchSite);
            return;
        }
        if (IsBuilt(site))
        {
            _rejections.Reject(command.Stamp, (int)BuilderRefusal.AlreadyBuilt);
            return;
        }
        _assigning.Assign(unit, new BuildJob(site, SpotBeside(number, at), 0));
        _orders[unit] = command.Stamp;
    }

    // True when the site `id`, a placed building, is built: it holds no construction any more, or never did (no points).
    private bool IsBuilt(SimId id)
    {
        foreach (var site in _sites)
        {
            if (site.SimId == id)
                return false;
        }
        return true;
    }

    // Where builders of the building `number` standing at `at` stand: the centre of the tile past its footprint's bottom
    // row, in its middle column, or before its top row when that's off the map (`Bounds`).
    private Position SpotBeside(int number, Position at)
    {
        var (x, y) = (at.X / MessyMap.TileSize, at.Y / MessyMap.TileSize);
        var (dx, dy, width, height) = _buildings.Bounds(number);
        var below = y + dy + height;
        var row = below < _mapping.Map.Size ? below : y + dy - 1;
        return MessyMap.Centre(x + dx + (width / 2), row);
    }
}
