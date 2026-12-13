namespace Loum.Presentation;

/// <summary>
/// One progress made of several, each told from 0 to 1, reporting their average to one place: a loading bar following
/// several loads at once. Ask a <see cref="Part"/> for each load and hand it the load's progress. Ask the parts on a
/// thread with a synchronization context, the engine's main thread (Godot's has one): each part reports through the
/// context of the thread that asked for it (.NET's <see cref="Progress{T}"/>), so there.
/// </summary>
/// <remarks>
/// A part asked on a thread with no synchronization context reports on the thread pool, where the parts' reports
/// would run at once with each other and with <see cref="Part"/>: nothing guards the list of parts.
/// </remarks>
/// <param name="report">Told the average, from 0 to 1, each time a part moves.</param>
public sealed class SharedProgress(Action<float> report)
{
    private readonly List<float> _parts = [];

    /// <summary>
    /// A new part, counted in the average from now on, at 0 until it reports: the average drops when a part is asked
    /// after the others have moved, so ask them all before the loads start.
    /// </summary>
    public IProgress<float> Part()
    {
        var index = _parts.Count;
        _parts.Add(0f);
        return new Progress<float>(done =>
        {
            _parts[index] = done;
            var sum = 0f;
            foreach (var part in _parts)
                sum += part;
            report(sum / _parts.Count);
        });
    }
}
