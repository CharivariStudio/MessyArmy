using System.Diagnostics;

namespace Messy.Cli;

/// <summary>
/// Watches a data folder for <c>run --watch</c> (decision 422): any file in it written, made, deleted or renamed is a
/// change, and <see cref="TryTake"/> says so once the writes have settled, <see cref="Settle"/> after the last one, so
/// an editor saving a file in several writes, or a designer saving twice, reloads once. Only a dev build asks for one,
/// the reload being a dev build's.
/// </summary>
internal sealed class DataWatch : IDisposable
{
    /// <summary>How long after the last change a reload waits for the writes to settle.</summary>
    internal static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(300);

    private readonly FileSystemWatcher _watcher;
    private readonly Stopwatch _clock = Stopwatch.StartNew(); // the CLI's clock, no part of the sim (D3)
    private readonly Lock _gate = new();
    private long? _changedAt; // when the last change came, in the clock's milliseconds; null for none since the last take

    public DataWatch(string folder)
    {
        _watcher = new FileSystemWatcher(folder, "*.yaml") // what the loader reads (DataSet): not an editor's swap file
        {
            IncludeSubdirectories = true,
            NotifyFilter =
                NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
        };
        _watcher.Changed += Note;
        _watcher.Created += Note;
        _watcher.Deleted += Note;
        _watcher.Renamed += Note;
        _watcher.Error += Note; // too many changes for its buffer: something changed all the same
        _watcher.EnableRaisingEvents = true;
    }

    private void Note(object sender, EventArgs e)
    {
        lock (_gate)
            _changedAt = _clock.ElapsedMilliseconds;
    }

    /// <summary>True once, when a change came and <see cref="Settle"/> has passed since the last one.</summary>
    public bool TryTake()
    {
        lock (_gate)
        {
            if (_changedAt is not { } at || _clock.ElapsedMilliseconds - at < Settle.TotalMilliseconds)
                return false;
            _changedAt = null;
            return true;
        }
    }

    public void Dispose() => _watcher.Dispose();
}
