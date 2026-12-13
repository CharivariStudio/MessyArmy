using System.ComponentModel;
using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// A job's component (decision 512): what a unit holds while on one job, at most one at a time, a [State] tied to its
/// entry in the data's <c>jobs:</c> section by <see cref="JobAttribute"/>. Its fields are the job's own, written by its
/// system as the job's steps go (a spot, a step); <see cref="Target"/> is what it works on, a site or a building, which
/// the events, the snapshot and <see cref="Assigning.On"/> carry: fixed for the job's life, another target being another
/// <see cref="Assigning.Assign{T}"/> (a dev build refuses a target changed behind it). Given and taken through
/// <see cref="Assigning"/> only.
/// </summary>
public interface IJob
{
    /// <summary>What the job works on: a site, a building. Fixed for the job's life.</summary>
    SimId Target { get; }
}

/// <summary>
/// Ties a job's component to its entry in the data's <c>jobs:</c> section (decision 512), by the entry's key:
/// <c>[State, Job(Jobs.Build)]</c>, <c>Jobs.Build</c> the constant the bake writes into the game's committed file beside
/// the trait components. On a [State] implementing <see cref="IJob"/>; the entry gives the job its kind, its look, who
/// may take it and what it grants. A component without its entry, or an entry without its component, is refused when
/// the sim is built.
/// </summary>
/// <param name="key">The job's key in the data, <c>build</c>.</param>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class JobAttribute(string key) : Attribute
{
    /// <summary>The job's key in the data.</summary>
    public string Key { get; } = key;
}

/// <summary>
/// Ties a job layer's bit to its layer in the data's <c>jobs.layers</c> (decision 513), by the layer's key: on a
/// <c>[Tag(Storage = Storage.Bits)]</c>, which the bake writes into the game's committed file beside the job handles,
/// <c>Active.Task</c>. Loum sets the bit of its active layer on each unit holding a job, and no other, so a job
/// system's query takes it, <c>[Read&lt;BuildJob&gt;, With&lt;Active.Task&gt;]</c>, and runs the active jobs only. A layer
/// without its tag, or a tag without its layer, is refused when the sim is built.
/// </summary>
/// <param name="key">The layer's key in the data, <c>task</c>.</param>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class JobLayerAttribute(string key) : Attribute
{
    /// <summary>The layer's key in the data.</summary>
    public string Key { get; } = key;
}

/// <summary>
/// On a job's handle, the constant <c>[Job]</c> names (<c>Jobs.Build</c>), the bit of the layer the job's entry is held
/// on (decision 513): what the bake writes beside the handle, <c>[HeldOn(typeof(Active.Task))]</c>, so a query's
/// <c>[Active&lt;BuildJob&gt;]</c> takes that bit without naming it, and a kind moved to another layer in the data changes
/// no code.
/// </summary>
/// <param name="layer">The layer's bit, a [Tag] held as bits marked <see cref="JobLayerAttribute"/>.</param>
[AttributeUsage(AttributeTargets.Field, Inherited = false)]
public sealed class HeldOnAttribute(Type layer) : Attribute
{
    /// <summary>The layer's bit.</summary>
    public Type Layer { get; } = layer;
}

/// <summary>How a job ended (decision 512): what <see cref="JobEnded"/> says.</summary>
public enum JobEnd : byte
{
    /// <summary>Its system saw it done: <see cref="Assigning.Complete"/>.</summary>
    Completed,

    /// <summary>The player's order took it away: <see cref="Unassign"/>, a move, <see cref="Assigning.Cancel"/>.</summary>
    Cancelled,

    /// <summary>A new job took its place: <see cref="Assigning.Assign{T}"/>.</summary>
    Replaced,
}

/// <summary>
/// A unit started a job (decision 512): published as SpawnSystem's slot gives it, after the job it replaces ended. The
/// moment; what a unit holds is the snapshot's. A job started under the unit's active one starts paused.
/// </summary>
/// <param name="Unit">The unit.</param>
/// <param name="Kind">The job's entry in <c>jobs:</c>: its kind.</param>
/// <param name="Target">What it works on.</param>
/// <param name="Layer">The layer it's held on (decision 513): its place in <c>jobs.layers</c>, from 0, the top one.</param>
[SavedEvent(Version = 2)] // decision 513 adds the layer
public readonly record struct JobStarted(SimId Unit, Ref<JobEntry> Kind, SimId Target, int Layer);

/// <summary>A unit's job ended (decision 512): published as SpawnSystem's slot takes it, saying how.</summary>
/// <param name="Unit">The unit.</param>
/// <param name="Kind">The job's entry in <c>jobs:</c>: its kind.</param>
/// <param name="Target">What it worked on.</param>
/// <param name="How">Completed, cancelled or replaced.</param>
/// <param name="Layer">The layer it was held on (decision 513): its place in <c>jobs.layers</c>, from 0, the top one.</param>
[SavedEvent(Version = 2)] // decision 513 adds the layer
public readonly record struct JobEnded(SimId Unit, Ref<JobEntry> Kind, SimId Target, JobEnd How, int Layer);

/// <summary>
/// A unit's job as <see cref="Assigning.Of(SimId)"/> says it (decision 512): its kind, its target and its layer
/// (decision 513); <c>default</c> for no job.
/// </summary>
/// <param name="Kind">The job's entry in <c>jobs:</c>, none for no job.</param>
/// <param name="Target">What it works on.</param>
/// <param name="Layer">The layer it's held on, its place in <c>jobs.layers</c> from 0, the top one.</param>
public readonly record struct JobRef(Ref<JobEntry> Kind, SimId Target, int Layer)
{
    /// <summary>True when the unit holds no job.</summary>
    public bool IsNone => Kind.IsNone;
}

/// <summary>
/// One unit holding a job on a target, as <see cref="Assigning.On"/> lists them (decision 513): whether its job is
/// active, so a pass counts the units working (progress) apart from every holder (a crew, which counts one eating too).
/// </summary>
/// <param name="Unit">The unit.</param>
/// <param name="Layer">The layer its job on the target is held on.</param>
/// <param name="Active">True when that job is its active one, the highest it holds; false when a job above pauses it.</param>
public readonly record struct JobHolder(SimId Unit, int Layer, bool Active);

/// <summary>
/// Loum's own command (decision 512): the player takes <paramref name="Unit"/>'s job away, ending it <c>cancelled</c>.
/// Handled by <see cref="Assigning"/> in a sim one of whose systems registered a job; refused, changing nothing, when no
/// living unit has that id or it holds no job.
/// </summary>
/// <param name="Unit">The unit, by its stable id.</param>
[Refusals(typeof(UnassignRefusal))]
public readonly record struct Unassign(SimId Unit);

/// <summary>Why an <see cref="Unassign"/> was rejected: a <see cref="CommandRejected.Reason"/>, as an int.</summary>
public enum UnassignRefusal
{
    /// <summary>No living unit has that id.</summary>
    NoSuchUnit = 1,

    /// <summary>The unit holds no job, as the commands before this one on its tick left it.</summary>
    NoJob = 2,
}

/// <summary>
/// The door generated code registers a job's component through (decision 512): each game's
/// <c>LoumComponents.Register</c>, written by Loum.Generators from the <c>[Job]</c> components, calls it once per job,
/// after the component's own registration. Not for handwritten code.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class JobRegistration
{
    /// <summary>Registers <typeparamref name="T"/>, registered already as a [State], as the component of the job <paramref name="key"/>.</summary>
    /// <exception cref="ArgumentException"><paramref name="key"/> isn't snake_case.</exception>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't a [State], or another component is the job's.</exception>
    public static void Register<T>(World world, string key)
        where T : unmanaged, IJob
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(key);
        if (!DataKeys.IsSnakeCase(key))
            throw new ArgumentException(DataKeys.Refusal(key), nameof(key));
        world.RegisterJob<T>(key, new JobKind<T>(key));
    }

    /// <summary>Registers <typeparamref name="T"/>, registered already as a [Tag] held as bits, as the bit of the job layer <paramref name="key"/> (decision 513).</summary>
    /// <exception cref="ArgumentException"><paramref name="key"/> isn't snake_case.</exception>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't a [Tag] held as bits, or another tag is the layer's.</exception>
    public static void RegisterLayer<T>(World world, string key)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(key);
        if (!DataKeys.IsSnakeCase(key))
            throw new ArgumentException(DataKeys.Refusal(key), nameof(key));
        world.RegisterJobLayer<T>(key);
    }
}

/// <summary>
/// One job's component, as the sim knows it (decision 512): its key, its component, and once the sim is built its
/// entry, what it requires and what it grants. Typed through <see cref="JobKind{T}"/>, so <see cref="Assigning"/> reads
/// a unit's target and takes the job off with no reflection.
/// </summary>
internal abstract class JobKind
{
    private protected JobKind(string key) => Key = key;

    /// <summary>The job's key in the data.</summary>
    public string Key { get; }

    /// <summary>The component's type.</summary>
    public abstract Type Type { get; }

    /// <summary>The job's place among the data's <c>jobs:</c> entries: its kind's number, set when the sim is built.</summary>
    public int Entry { get; set; } = -1;

    /// <summary>The layer it's held on, its place in <c>jobs.layers</c> from 0, the top one, set when the sim is built.</summary>
    public int Layer { get; set; } = -1;

    /// <summary>The kind as an event and a <see cref="JobRef"/> hold it.</summary>
    public Ref<JobEntry> Ref { get; set; }

    /// <summary>The named traits a unit must hold to take it, by their bits: its entry's <c>requires</c>.</summary>
    public int[] Requires { get; set; } = [];

    /// <summary>The component's id in the sim's world.</summary>
    public ulong Component { get; set; }

    /// <summary>True once a system registered it (<see cref="Assigning.Register{T}"/>): only then is it assigned.</summary>
    public bool Registered { get; set; }

    /// <summary>The target of the job <paramref name="unit"/> holds, which must hold it.</summary>
    public abstract SimId TargetOf(World world, Entity unit);

    /// <summary>Adds the component to <paramref name="query"/> as an optional term read: the snapshot's.</summary>
    public abstract QueryBuilder Optional(QueryBuilder query);

    /// <summary>The targets of a chunk's rows, its term <paramref name="term"/> this component's.</summary>
    public abstract void Targets(Query.Chunk chunk, int term, Span<SimId> into);

    /// <summary>Each living unit holding it, with its target: what <see cref="Assigning"/>'s index is filled from after a load.</summary>
    public abstract void Holders(World world, List<(SimId Unit, SimId Target)> into);
}

/// <summary>A job's component <typeparamref name="T"/>, typed.</summary>
internal sealed class JobKind<T>(string key) : JobKind(key)
    where T : unmanaged, IJob
{
    /// <inheritdoc/>
    public override Type Type => typeof(T);

    /// <inheritdoc/>
    public override SimId TargetOf(World world, Entity unit) => world.Get<T>(unit).Target;

    /// <inheritdoc/>
    public override QueryBuilder Optional(QueryBuilder query) => query.Optional<T>(Access.Read, Source.Self);

    /// <inheritdoc/>
    public override void Targets(Query.Chunk chunk, int term, Span<SimId> into)
    {
        var jobs = chunk.ReadField<T>(term);
        for (var row = 0; row < jobs.Length; row++)
            into[row] = jobs[row].Target;
    }

    /// <inheritdoc/>
    public override void Holders(World world, List<(SimId Unit, SimId Target)> into)
    {
        using var holders = world
            .Query()
            .With<SimId>(Access.Read, Source.Self)
            .With<T>(Access.Read, Source.Self)
            .BuildTransient(); // once a load: not cached
        foreach (var chunk in holders)
        {
            var ids = chunk.ReadField<SimId>(0);
            var jobs = chunk.ReadField<T>(1);
            for (var row = 0; row < ids.Length; row++)
                into.Add((ids[row], jobs[row].Target));
        }
    }
}
