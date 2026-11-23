namespace Loum.Presentation;

/// <summary>
/// A progress made of parts, each told from 0 to 1, reporting their average to one place: a loading bar following
/// several loads at once. Each part reports on the thread that asked for it (.NET's <see cref="Progress{T}"/>), so
/// parts asked on the engine's main thread report there.
/// </summary>
/// <param name="report">Told the average, from 0 to 1, each time a part moves.</param>
public sealed class SharedProgress(Action<float> report)
{
    private readonly List<float> _parts = [];

    /// <summary>A new part, counted in the average from now on, at 0 until it reports.</summary>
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
