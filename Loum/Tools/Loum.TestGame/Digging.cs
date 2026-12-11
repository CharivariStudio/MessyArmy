using Loum.Core;
using Loum.Ecs;

namespace Loum.TestGame;

// Decision 512's jobs, as a game writes one: its component tied to its entry in `jobs:`, a command assigning it with
// its refusals, and the system that registers it, handles its commands and runs its steps.

/// <summary>The data's jobs by key, as the trait components' tool writes them into a game's committed file beside its trait components.</summary>
public static class Jobs
{
    /// <summary><c>jobs.dig</c>.</summary>
    public const string Dig = "dig";

    /// <summary><c>jobs.haul</c>.</summary>
    public const string Haul = "haul";
}

/// <summary>A beast digging a place: the job's own fields, and the place it digs, its target.</summary>
/// <param name="Place">What it digs.</param>
/// <param name="Depth">How deep it has dug: the job's step, its system's to write.</param>
[State, Job(Jobs.Dig)]
public record struct DigJob(SimId Place, int Depth) : IJob
{
    /// <inheritdoc/>
    public readonly SimId Target => Place;
}

/// <summary>The player sets <paramref name="Unit"/> digging <paramref name="Place"/>.</summary>
/// <param name="Unit">The beast.</param>
/// <param name="Place">What it digs, by its stable id.</param>
[Refusals(typeof(DigRefusal))]
public readonly record struct AssignDigger(SimId Unit, SimId Place);

/// <summary>Why an <see cref="AssignDigger"/> was refused.</summary>
public enum DigRefusal
{
    /// <summary>The beast lacks what <c>jobs.dig</c> requires.</summary>
    CantDig = 1,
}

/// <summary>
/// The player says <paramref name="Unit"/>'s dig is done, completing it from a handler, at Spawning's first slot; a dig
/// deep enough its system completes in its pass, at the second (decision 512).
/// </summary>
/// <param name="Unit">The beast.</param>
public readonly record struct FinishDig(SimId Unit);

/// <summary>Every digger's job, written as it digs.</summary>
[Write<DigJob>, Read<SimId>]
internal readonly partial struct DiggerQuery;

/// <summary>
/// <c>dig</c>'s system: registers <see cref="DigJob"/>, handles <see cref="AssignDigger"/>, assigning it to a beast that
/// can take it, and <see cref="FinishDig"/>, completing it; each tick each digger digs a level deeper, the job's own field,
/// and its pass completes a dig <see cref="Deepest"/> deep, applied at Spawning's second slot (decision 512).
/// </summary>
public sealed class Digging : ISystem, ICommandHandler<AssignDigger>, ICommandHandler<FinishDig>
{
    /// <summary>How deep a dig goes: done once dug that deep, its job completed by the pass.</summary>
    public const int Deepest = 40;

    private readonly Assigning _assigning;
    private readonly CommandRejections _rejections;
    private readonly DiggerQuery _diggers;

    /// <summary>A system of this game, as <c>sim.Add</c> makes it.</summary>
    public Digging(SystemSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        _assigning = setup.Assigning();
        _assigning.Register<DigJob>();
        _rejections = setup.Rejections();
        _diggers = DiggerQuery.Build(setup.World);
        setup.Handle<AssignDigger>(this);
        setup.Handle<FinishDig>(this);
    }

    /// <inheritdoc/>
    public void Handle(in Tick tick, in Command<AssignDigger> command)
    {
        var (unit, place) = command.Value;
        if (!_assigning.CanTake<DigJob>(unit))
        {
            _rejections.Reject(command.Stamp, (int)DigRefusal.CantDig);
            return;
        }
        _assigning.Assign(unit, new DigJob(place, 0));
    }

    /// <inheritdoc/>
    public void Handle(in Tick tick, in Command<FinishDig> command) => _assigning.Complete(command.Value.Unit);

    /// <inheritdoc/>
    public void Run(in Tick tick)
    {
        // In the rows' order, each unit asked of once: what it holds after the slot is the same whatever that order.
        foreach (var row in _diggers)
        {
            if (++row.DigJob.Depth == Deepest)
                _assigning.Complete(row.SimId);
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
