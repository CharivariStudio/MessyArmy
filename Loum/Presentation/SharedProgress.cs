namespace Loum.Presentation;

/// <summary>
/// One progress made of several, each told from 0 to 1, reporting their average to one place: a loading bar following
/// several loads at once. Make it on the thread that owns what it reports to, the engine's main thread, ask a
/// <see cref="Part"/> for each load and hand it the load's progress. Every report runs there, one at a time, in the
/// order the parts reported, whichever thread a load reports from.
/// </summary>
/// <remarks>
/// It posts each report through the <see cref="SynchronizationContext"/> of the thread that made it (Godot's main
/// thread has one). Made where there's none, a headless test, it reports at once on the part's thread, one report at a
/// time. A lock guards the parts, so <see cref="Part"/> may be asked from any thread; the report runs under it, so it
/// mustn't wait on a thread that asks a part. #359.
/// </remarks>
/// <param name="report">Told the average, from 0 to 1, each time a part moves.</param>
public sealed class SharedProgress(Action<float> report)
{
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private readonly Lock _lock = new(); // guards _parts, and runs one report at a time
    private readonly List<float> _parts = [];

    /// <summary>
    /// A new part, counted in the average from now on, at 0 until it reports: the average drops when a part is asked
    /// after the others have moved, so ask them all before the loads start.
    /// </summary>
    public IProgress<float> Part()
    {
        lock (_lock)
        {
            _parts.Add(0f);
            return new Share(this, _parts.Count - 1);
        }
    }

    /// <summary>Part <paramref name="index"/> at <paramref name="done"/>, reported through the creator's context.</summary>
    private void Move(int index, float done)
    {
        if (_context is null)
            Apply(index, done);
        else
            _context.Post(_ => Apply(index, done), null);
    }

    /// <summary>Part <paramref name="index"/> at <paramref name="done"/>, and the new average reported.</summary>
    private void Apply(int index, float done)
    {
        lock (_lock)
        {
            _parts[index] = done;
            var sum = 0f;
            foreach (var part in _parts)
                sum += part;
            report(sum / _parts.Count);
        }
    }

    /// <summary>One part of <paramref name="owner"/>, its place <paramref name="index"/>.</summary>
    private sealed class Share(SharedProgress owner, int index) : IProgress<float>
    {
        /// <summary>The part's load at <paramref name="value"/>, from 0 to 1.</summary>
        public void Report(float value) => owner.Move(index, value);
    }
}
