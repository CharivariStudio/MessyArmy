using Loum.Core;
using Loum.Ecs;

namespace Loum.TestGame;

// Decisions 512 and 513's jobs, as a game writes one: its component tied to its entry in `jobs:`, held on its entry's
// layer, a command assigning it with its refusals, and the system that registers it, handles its commands and runs its
// steps, the active jobs alone; and a mover of the game's own, which the job systems send their beasts with.

/// <summary>
/// The data's jobs by key, each with its layer's bit, as the trait components' tool writes them into a game's committed file
/// beside its trait components.
/// </summary>
public static class Jobs
{
    /// <summary><c>jobs.dig</c>.</summary>
    [HeldOn(typeof(Active.Task))]
    public const string Dig = "dig";

    /// <summary><c>jobs.haul</c>.</summary>
    [HeldOn(typeof(Active.Task))]
    public const string Haul = "haul";

    /// <summary><c>jobs.rest</c>.</summary>
    [HeldOn(typeof(Active.Urge))]
    public const string Rest = "rest";
}

/// <summary>The data's job layers, top first, as the trait components' tool writes them: each one's bit.</summary>
public static class Active
{
    /// <summary><c>jobs.layers</c>' <c>urge</c>, the top one: set on a beast whose active job is on it.</summary>
    [Tag(Storage = Storage.Bits), JobLayer("urge")]
    public struct Urge;

    /// <summary><c>jobs.layers</c>' <c>task</c>, under <c>urge</c>: set on a beast whose active job is on it.</summary>
    [Tag(Storage = Storage.Bits), JobLayer("task")]
    public struct Task;
}

/// <summary>
/// Where a beast stands on the game's line of places, and where it trots to, a place a tick: the test game's mover
/// (decision 513), as a game writes its own. A beast without one stands at 0.
/// </summary>
/// <param name="At">Where it stands.</param>
/// <param name="To">Where it trots to: where it stands once it's there.</param>
[State]
public record struct Trot(int At, int To)
{
    /// <summary>True while it trots: it isn't where it goes.</summary>
    public readonly bool Moving => At != To;

    /// <summary>
    /// Sends <paramref name="unit"/>, standing at <paramref name="at"/>, trotting to <paramref name="to"/>, from a
    /// handler or a pass: its trot given at SpawnSystem's slot, the trot from the next tick.
    /// </summary>
    public static void Send(SpawnSystem spawning, SimId unit, int at, int to)
    {
        ArgumentNullException.ThrowIfNull(spawning);
        spawning.Add(unit, new Trot(at, to));
    }
}

/// <summary>Every beast trotting, a place a tick.</summary>
[Write<Trot>]
internal readonly partial struct TrotQuery;

/// <summary>The test game's mover (decision 513): each tick each beast trotting comes a place nearer where it goes.</summary>
public sealed class Trotting : ISystem
{
    private readonly TrotQuery _trots;

    /// <summary>A system of this game, as <c>sim.Add</c> makes it.</summary>
    public Trotting(SystemSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        _trots = TrotQuery.Build(setup.World);
    }

    /// <inheritdoc/>
    public void Run(in Tick tick)
    {
        foreach (var row in _trots)
        {
            ref var trot = ref row.Trot;
            trot.At += Math.Sign(trot.To - trot.At);
        }
    }
}

/// <summary>A beast digging a place: the job's own fields, and the place it digs, its target.</summary>
/// <param name="Place">What it digs.</param>
/// <param name="Depth">How deep it has dug: the job's step, its system's to write.</param>
/// <param name="Spot">Where it stands to dig, on the game's line of places.</param>
[State, Job(Jobs.Dig)]
public record struct DigJob(SimId Place, int Depth, int Spot = 0) : IJob
{
    /// <inheritdoc/>
    public readonly SimId Target => Place;
}

/// <summary>The player sets <paramref name="Unit"/> digging <paramref name="Place"/>, standing at <paramref name="Spot"/>.</summary>
/// <param name="Unit">The beast.</param>
/// <param name="Place">What it digs, by its stable id.</param>
/// <param name="Spot">Where it stands to dig.</param>
[Refusals(typeof(DigRefusal))]
public readonly record struct AssignDigger(SimId Unit, SimId Place, int Spot = 0);

/// <summary>Why an <see cref="AssignDigger"/> was refused.</summary>
public enum DigRefusal
{
    /// <summary>The beast lacks what <c>jobs.dig</c> requires.</summary>
    CantDig = 1,
}

/// <summary>
/// The player says <paramref name="Unit"/>'s dig is done, completing it from a handler, at SpawnSystem's first slot; a
/// dig deep enough its system completes in its pass, at the second (decision 512).
/// </summary>
/// <param name="Unit">The beast.</param>
public readonly record struct FinishDig(SimId Unit);

/// <summary>The player says every dig of <paramref name="Place"/> is done, each digger's completed, active or paused (decision 513).</summary>
/// <param name="Place">The place dug.</param>
public readonly record struct PlaceDug(SimId Place);

/// <summary>Every digger whose dig is its active job, written as it digs.</summary>
[Active<DigJob>(Write = true), Read<SimId>, Read<Trot>(Optional = true)]
internal readonly partial struct DiggerQuery;

/// <summary>
/// <c>dig</c>'s system: registers <see cref="DigJob"/>, handles <see cref="AssignDigger"/>, assigning it to a beast that
/// can take it, <see cref="FinishDig"/>, completing it, and <see cref="PlaceDug"/>, completing every dig of a place; each
/// tick each digger whose dig is active (decision 513) trots to its spot when it isn't there and isn't trotting, the
/// first walk and the way back alike, and there digs a level deeper, the job's own field, its pass completing a dig
/// <see cref="Deepest"/> deep, applied at SpawnSystem's second slot (decision 512).
/// </summary>
public sealed class Digging
    : ISystem,
        ICommandHandler<AssignDigger>,
        ICommandHandler<FinishDig>,
        ICommandHandler<PlaceDug>
{
    /// <summary>How deep a dig goes: done once dug that deep, its job completed by the pass.</summary>
    public const int Deepest = 40;

    private readonly Assigning _assigning;
    private readonly SpawnSystem _spawning;
    private readonly CommandRejections _rejections;
    private readonly DiggerQuery _diggers;

    /// <summary>A system of this game, as <c>sim.Add</c> makes it.</summary>
    public Digging(SystemSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        _assigning = setup.Assigning();
        _assigning.Register<DigJob>();
        _spawning = setup.SpawnSystem();
        _rejections = setup.Rejections();
        _diggers = DiggerQuery.Build(setup.World);
        setup.Handle<AssignDigger>(this);
        setup.Handle<FinishDig>(this);
        setup.Handle<PlaceDug>(this);
    }

    /// <inheritdoc/>
    public void Handle(in Tick tick, in Command<AssignDigger> command)
    {
        var (unit, place, spot) = command.Value;
        if (!_assigning.CanTake<DigJob>(unit))
        {
            _rejections.Reject(command.Stamp, (int)DigRefusal.CantDig);
            return;
        }
        _assigning.Assign(unit, new DigJob(place, 0, spot));
    }

    /// <inheritdoc/>
    public void Handle(in Tick tick, in Command<FinishDig> command) => _assigning.Complete<DigJob>(command.Value.Unit);

    /// <inheritdoc/>
    public void Handle(in Tick tick, in Command<PlaceDug> command)
    {
        // Every holder, a paused dig among them: a place dug is dug for a beast resting too (decision 513).
        foreach (var holder in _assigning.On(command.Value.Place))
            _assigning.Complete<DigJob>(holder.Unit);
    }

    /// <inheritdoc/>
    public void Run(in Tick tick)
    {
        // In the rows' order, each unit asked of once: what it holds after the slot is the same whatever that order.
        foreach (var row in _diggers)
        {
            var at = row.HasTrot ? row.Trot.At : 0;
            if (at != row.DigJob.Spot)
            {
                if (!row.HasTrot || !row.Trot.Moving)
                    Trot.Send(_spawning, row.SimId, at, row.DigJob.Spot);
                continue;
            }
            if (++row.DigJob.Depth == Deepest)
                _assigning.Complete<DigJob>(row.SimId);
        }
    }
}

/// <summary>A beast hauling for a place: a second job, of another kind, so one replaces the other's component.</summary>
/// <param name="To">Where it hauls to.</param>
[State, Job(Jobs.Haul)]
public record struct HaulJob(SimId To) : IJob
{
    /// <inheritdoc/>
    public readonly SimId Target => To;
}

/// <summary>The player sets <paramref name="Unit"/> hauling for <paramref name="To"/>.</summary>
/// <param name="Unit">The beast.</param>
/// <param name="To">Where it hauls to, by its stable id.</param>
public readonly record struct AssignHauler(SimId Unit, SimId To);

/// <summary><c>haul</c>'s system: registers <see cref="HaulJob"/> and handles <see cref="AssignHauler"/>, assigning it to any beast.</summary>
public sealed class Hauling : ISystem, ICommandHandler<AssignHauler>
{
    private readonly Assigning _assigning;

    /// <summary>A system of this game, as <c>sim.Add</c> makes it.</summary>
    public Hauling(SystemSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        _assigning = setup.Assigning();
        _assigning.Register<HaulJob>();
        setup.Handle<AssignHauler>(this);
    }

    /// <inheritdoc/>
    public void Handle(in Tick tick, in Command<AssignHauler> command) =>
        _assigning.Assign(command.Value.Unit, new HaulJob(command.Value.To));

    /// <inheritdoc/>
    public void Run(in Tick tick) { }
}

/// <summary>
/// A beast resting at a den, on the <c>urge</c> layer above its task (decision 513): its task paused meanwhile, its
/// grant kept, and resumed once it has rested.
/// </summary>
/// <param name="Den">Where it rests.</param>
/// <param name="Spot">Where it lies down, on the game's line of places.</param>
/// <param name="Rested">How many ticks it has rested there: the job's step.</param>
[State, Job(Jobs.Rest)]
public record struct RestJob(SimId Den, int Spot, int Rested = 0) : IJob
{
    /// <inheritdoc/>
    public readonly SimId Target => Den;
}

/// <summary>The beast <paramref name="Unit"/> feels the urge to rest at <paramref name="Den"/>, lying at <paramref name="Spot"/>.</summary>
/// <param name="Unit">The beast.</param>
/// <param name="Den">Where it rests, by its stable id.</param>
/// <param name="Spot">Where it lies down.</param>
public readonly record struct GoRest(SimId Unit, SimId Den, int Spot);

/// <summary>Every beast whose rest is its active job.</summary>
[Active<RestJob>(Write = true), Read<SimId>, Read<Trot>(Optional = true)]
internal readonly partial struct ResterQuery;

/// <summary>
/// <c>rest</c>'s system: registers <see cref="RestJob"/> and handles <see cref="GoRest"/>; each tick each beast resting
/// trots to its spot when it isn't there and isn't trotting, and there rests, its job completed once it has rested
/// <see cref="Restful"/> ticks, its task resuming under it.
/// </summary>
public sealed class Resting : ISystem, ICommandHandler<GoRest>
{
    /// <summary>How many ticks a beast rests at its spot before its rest is done.</summary>
    public const int Restful = 3;

    private readonly Assigning _assigning;
    private readonly SpawnSystem _spawning;
    private readonly ResterQuery _resters;

    /// <summary>A system of this game, as <c>sim.Add</c> makes it.</summary>
    public Resting(SystemSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        _assigning = setup.Assigning();
        _assigning.Register<RestJob>();
        _spawning = setup.SpawnSystem();
        _resters = ResterQuery.Build(setup.World);
        setup.Handle<GoRest>(this);
    }

    /// <inheritdoc/>
    public void Handle(in Tick tick, in Command<GoRest> command) =>
        _assigning.Assign(command.Value.Unit, new RestJob(command.Value.Den, command.Value.Spot));

    /// <inheritdoc/>
    public void Run(in Tick tick)
    {
        foreach (var row in _resters)
        {
            var at = row.HasTrot ? row.Trot.At : 0;
            if (at != row.RestJob.Spot)
            {
                if (!row.HasTrot || !row.Trot.Moving)
                    Trot.Send(_spawning, row.SimId, at, row.RestJob.Spot);
                continue;
            }
            if (++row.RestJob.Rested == Restful)
                _assigning.Complete<RestJob>(row.SimId);
        }
    }
}
