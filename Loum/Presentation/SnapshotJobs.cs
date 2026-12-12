using Loum.Core;
using Loum.Ecs;

namespace Loum.Presentation;

/// <summary>
/// A unit's job as the snapshot holds it (decision 512), in a presenter's terms: its kind, the job's place among the
/// data's <c>jobs:</c> entries (<see cref="ContentLooks.JobKind"/>, <see cref="ContentLooks.JobLook"/>), and its target's
/// slot, which <see cref="Snapshot.IdOf"/> turns back into what a command names.
/// </summary>
/// <param name="Kind">The job's kind: its entry's place in <c>jobs:</c>.</param>
/// <param name="Target">The slot of what it works on; <see cref="Snapshot.NoSlot"/> when no snapshot has held it (a target that never existed, or made and removed within a frame); a removed target keeps its slot.</param>
public readonly record struct UnitJob(int Kind, int Target);

/// <summary>How a <see cref="JobMoment"/> came: a job started, or how one ended (decision 512).</summary>
public enum JobHow
{
    /// <summary>The unit started the job.</summary>
    Started,

    /// <summary>Its system saw it done.</summary>
    Completed,

    /// <summary>The player's order took it away.</summary>
    Cancelled,

    /// <summary>A new job took its place.</summary>
    Replaced,
}

/// <summary>
/// A job starting or ending (decision 512's <c>JobStarted</c> and <c>JobEnded</c>), a presentation event: the moment, for
/// a log line, a sound, a notification; what a unit holds is <see cref="Snapshot.Jobs"/>.
/// </summary>
/// <param name="Unit">The unit's slot; <see cref="Snapshot.NoSlot"/> for one no snapshot held, made and removed within a frame.</param>
/// <param name="Kind">The job's kind: its entry's place in <c>jobs:</c>.</param>
/// <param name="Target">The slot of what it works on; <see cref="Snapshot.NoSlot"/> when no snapshot held it.</param>
/// <param name="How">Started, or how it ended.</param>
/// <param name="Layer">The layer the job is held on (decision 513), its place in <c>jobs.layers</c> from 0, the top one.</param>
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
