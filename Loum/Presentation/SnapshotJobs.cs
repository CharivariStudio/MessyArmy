using Loum.Core;
using Loum.Ecs;

namespace Loum.Presentation;

/// <summary>
/// A unit's job as <see cref="Snapshot.Jobs"/> holds it: what kind of job it is, and the slot of what it works on. The
/// session's <see cref="SimSession.Looks"/> turns the kind into the job's look (<see cref="ContentLooks.JobLook"/>, a
/// <see cref="Looks.LookId"/>), whose resource holds its name, description and icon, and <see cref="Snapshot.IdOf"/> turns
/// the target's slot into the id a command names it by.
/// </summary>
/// <remarks>Decision 512.</remarks>
/// <param name="Kind">
/// The job's kind: its entry's place among the data's <c>jobs:</c> entries, which <see cref="ContentLooks.JobKind"/>
/// gives for a job's handle.
/// </param>
/// <param name="Target">
/// The slot of what the job works on, a building to build, say. <see cref="Snapshot.NoSlot"/> when no snapshot has held
/// it: a target that never existed, or one made and removed within a frame. A target removed after a snapshot held it
/// keeps its slot.
/// </param>
public readonly record struct UnitJob(int Kind, int Target);

/// <summary>How a <see cref="JobMoment"/> came about: a job started, or the way one ended.</summary>
/// <remarks>Decision 512.</remarks>
public enum JobHow
{
    /// <summary>The unit started the job.</summary>
    Started,

    /// <summary>The job is done: the game saw its work finished.</summary>
    Completed,

    /// <summary>
    /// The job was dropped before it was done: an order of the player's took the unit off it (a move, say), or the
    /// game dropped it.
    /// </summary>
    Cancelled,

    /// <summary>The unit was given another job on the same layer, which took its place.</summary>
    Replaced,
}

/// <summary>
/// A job starting or ending, for a log line, a sound or a notification: <see cref="Snapshot.JobsStarted"/> and
/// <see cref="Snapshot.JobsEnded"/> list those of the ticks a snapshot covers. What a unit holds now is
/// <see cref="Snapshot.Jobs"/>.
/// </summary>
/// <remarks>
/// Decision 512's <c>JobStarted</c> and <c>JobEnded</c> events, carried to a presenter as presentation events; the
/// layer, decision 513.
/// </remarks>
/// <param name="Unit">
/// The unit's slot; <see cref="Snapshot.NoSlot"/> for a unit no snapshot held, made and removed within a frame.
/// </param>
/// <param name="Kind">
/// The job's kind: its entry's place among the data's <c>jobs:</c> entries, as in <see cref="UnitJob.Kind"/>.
/// </param>
/// <param name="Target">
/// The slot of what the job works on; <see cref="Snapshot.NoSlot"/> when no snapshot held it.
/// </param>
/// <param name="How">Whether the job started, or how it ended.</param>
/// <param name="Layer">
/// The layer the job is held on: its place in the data's <c>jobs.layers</c>, from 0, the top one, as
/// <see cref="Snapshot.Jobs"/> takes it.
/// </param>
public readonly record struct JobMoment(int Unit, int Kind, int Target, JobHow How, int Layer);

/// <summary>
/// Each unit's job on one layer (decisions 512 and 513), read from the job components: the query has one optional term
/// per job of that layer, and a chunk holding none is skipped, so a unit without a job there has no value. A unit holds
/// one job a layer, so a chunk one term. Its target turned into a slot.
/// </summary>
internal sealed class JobSource(IReadOnlyList<JobKind> kinds, SnapshotSlots slots) : IChannelSource<UnitJob>
{
    private SimId[] _targets = [];

    /// <summary>The most jobs the channel reads: a query's terms, the SimId's first (decision 511's wall).</summary>
    public const int MostKinds = 15;

    /// <inheritdoc/>
    public QueryBuilder Terms(QueryBuilder query)
    {
        if (kinds.Count > MostKinds)
        {
            throw new InvalidOperationException(
                $"A job layer has {kinds.Count} jobs, and the snapshot reads each unit's job on a layer in one query of at most {MostKinds} job terms (decisions 512 and 513): fewer jobs on that layer, or the channel split."
            );
        }
        foreach (var kind in kinds)
            query = kind.Optional(query);
        return query;
    }

    /// <inheritdoc/>
    public bool Holds(Query.Chunk chunk) => Term(chunk) > 0;

    /// <inheritdoc/>
    public void Read(Query.Chunk chunk, Span<UnitJob> values)
    {
        var term = Term(chunk);
        if (_targets.Length < values.Length)
            _targets = new SimId[values.Length];
        var targets = _targets.AsSpan(0, values.Length);
        var kind = kinds[term - 1];
        kind.Targets(chunk, term, targets);
        for (var row = 0; row < values.Length; row++)
            values[row] = new UnitJob(kind.Entry, Snapshot.SlotOrNone(slots, targets[row]));
    }

    // The chunk's job term, from 1; 0 for a chunk holding none.
    private int Term(Query.Chunk chunk)
    {
        for (var term = 1; term <= kinds.Count; term++)
        {
            if (chunk.IsSet(term))
                return term;
        }
        return 0;
    }
}

/// <summary>
/// The job events of the ticks since the last snapshot (decision 512), kept by a watcher until the snapshot is built: a
/// sim none of whose systems registers a job publishes none.
/// </summary>
internal sealed class JobMoments : IWatcher
{
    private readonly WatchReader<JobStarted>? _started;
    private readonly WatchReader<JobEnded>? _ended;
    private readonly List<JobStarted> _startedSince = [];
    private readonly List<JobEnded> _endedSince = [];
    private JobMoment[] _starts = new JobMoment[8];
    private JobMoment[] _ends = new JobMoment[8];
    private int _startedCount;
    private int _endedCount;

    /// <summary>The job events of the sim <paramref name="setup"/> watches, none when no system registers a job.</summary>
    public JobMoments(WatchSetup setup)
    {
        _started = setup.Publishes<JobStarted>() ? setup.Events<JobStarted>() : null;
        _ended = setup.Publishes<JobEnded>() ? setup.Events<JobEnded>() : null;
    }

    /// <summary>The jobs started in the ticks the last snapshot covers, in the order they started.</summary>
    public ReadOnlySpan<JobMoment> Started => _starts.AsSpan(0, _startedCount);

    /// <summary>The jobs ended in the ticks the last snapshot covers, in the order they ended.</summary>
    public ReadOnlySpan<JobMoment> Ended => _ends.AsSpan(0, _endedCount);

    /// <inheritdoc/>
    public void Watch(in Tick tick)
    {
        if (_started is not null)
        {
            foreach (var started in _started.Read())
                _startedSince.Add(started);
        }
        if (_ended is not null)
        {
            foreach (var ended in _ended.Read())
                _endedSince.Add(ended);
        }
    }

    /// <summary>The events kept since the last snapshot, as the snapshot's, their units and targets slots.</summary>
    public void Take(SnapshotSlots slots)
    {
        _startedCount = _startedSince.Count;
        _endedCount = _endedSince.Count;
        Grow(ref _starts, _startedCount);
        Grow(ref _ends, _endedCount);
        for (var i = 0; i < _startedCount; i++)
        {
            var (unit, kind, target, layer) = _startedSince[i];
            _starts[i] = new JobMoment(
                Snapshot.SlotOrNone(slots, unit),
                kind.Index,
                Snapshot.SlotOrNone(slots, target),
                JobHow.Started,
                layer
            );
        }
        for (var i = 0; i < _endedCount; i++)
        {
            var (unit, kind, target, how, layer) = _endedSince[i];
            _ends[i] = new JobMoment(
                Snapshot.SlotOrNone(slots, unit),
                kind.Index,
                Snapshot.SlotOrNone(slots, target),
                HowOf(how),
                layer
            );
        }
        _startedSince.Clear();
        _endedSince.Clear();
    }

    /// <summary>None: a frame that ran no tick.</summary>
    public void Clear()
    {
        _startedCount = 0;
        _endedCount = 0;
    }

    private static JobHow HowOf(JobEnd how) =>
        how switch
        {
            JobEnd.Completed => JobHow.Completed,
            JobEnd.Cancelled => JobHow.Cancelled,
            JobEnd.Replaced => JobHow.Replaced,
            _ => throw new ArgumentOutOfRangeException(
                nameof(how),
                how,
                "A job ends completed, cancelled or replaced."
            ),
        };

    private static void Grow(ref JobMoment[] moments, int count)
    {
        if (moments.Length < count)
            Array.Resize(ref moments, Math.Max(count, moments.Length * 2));
    }
}
