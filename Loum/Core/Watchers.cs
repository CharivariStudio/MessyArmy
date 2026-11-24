using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// A watcher (decision 406): a reporter beside the sim, as <c>run</c>'s census or a presenter's log, never part of
/// it. It runs after each tick's systems and only reads: it has no random stream and publishes nothing, so a sim
/// ticks the same with it or without it, and no save or checksum holds anything of it. After a load its readers
/// start from there. Unlike a system's, its fields may keep what it likes: nothing loads them.
/// </summary>
public interface IWatcher
{
    /// <summary>
    /// Reads what tick <paramref name="tick"/> left, after its systems, through its <see cref="WatchSetup.View"/>: read
    /// only, by what compiles (decision 417).
    /// </summary>
    void Watch(in Tick tick);
}

/// <summary>
/// What a watcher gets when it's made (decision 406): the world for its queries, the entities of the data's keys
/// and entries, and readers of the sim's events. No random stream and no publisher: a watcher changes nothing.
/// </summary>
/// <remarks>
/// Its view, keys and readers are the factory's alone (decision 417): once the watcher is made, they're refused, so a
/// setup kept, or leaked to another object, reaches nothing more; the names of companions and effects stay readable.
/// </remarks>
public sealed class WatchSetup
{
    private readonly SimContent _content;
    private readonly SimEvents _events;
    private readonly WorldView _view;
    private bool _ended;

    internal WatchSetup(World world, SimContent content, SimEvents events)
    {
        _view = new WorldView(world);
        _content = content;
        _events = events;
    }

    /// <summary>Ends the setup: what only a factory may use is refused from now on, the view's building included.</summary>
    internal void End()
    {
        _ended = true;
        _view.EndSetup();
    }

    private void Open()
    {
        if (_ended)
        {
            throw new InvalidOperationException(
                "A WatchSetup is the watcher's factory's (decision 417): take its view, keys and readers there."
            );
        }
    }

    /// <summary>
    /// The sim's world, read only (decision 417): a query with no write term builds from it, <c>UnitsQuery.Build(view)</c>,
    /// and so does <see cref="WorldView.IsAlive"/>. A query that writes, a call that changes the world, or freeing it
    /// doesn't compile; built by hand through generated code's door, a query of the view refuses to write when run.
    /// Queries are built in the factory only, and the view refuses to build one after it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The watcher is made: setup has ended.</exception>
    public WorldView View
    {
        get
        {
            Open();
            return _view;
        }
    }

    /// <summary>The entity of a keyed trait's key (<c>hunger</c>), as <see cref="SystemSetup.KeyOf{T}"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The key comes from another load of the data.</exception>
    public Entity KeyOf<T>(TraitKey<T> key)
        where T : struct, ITraitData<T>
    {
        ArgumentNullException.ThrowIfNull(key);
        Open();
        return _content.KeyOf(key);
    }

    /// <summary>The entity of a gauge, a stat with zones, as <see cref="SystemSetup.GaugeOf"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="stat"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The key comes from another load of the data.</exception>
    /// <exception cref="ArgumentException">The stat has no zones.</exception>
    public Entity GaugeOf(TraitKey<StatData> stat)
    {
        ArgumentNullException.ThrowIfNull(stat);
        Open();
        return _content.GaugeOf(stat);
    }

    /// <summary>The entry a companion is of, as the data names it, <c>factions.skeleton</c>; null for another entity.</summary>
    public string? CompanionName(Entity companion) => _content.CompanionName(companion);

    /// <summary>An effect as the data writes it, by its number in an <see cref="EffectApplied"/>, as <see cref="SystemSetup.EffectText"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">No effect of the data has that number.</exception>
    public string EffectText(EffectRef effect) => _content.EffectText(effect);

    /// <summary>True for an effect that changes a stat's value by an amount, as <see cref="SystemSetup.EffectHasAmount"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">No effect of the data has that number.</exception>
    public bool EffectHasAmount(EffectRef effect) => _content.EffectHasAmount(effect);

    /// <summary>
    /// Whether the sim has events of kind <typeparamref name="T"/> to read (#226): a <see cref="CommandRejected"/> only
    /// once a system has asked for <see cref="SystemSetup.Rejections"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">Setup has ended.</exception>
    internal bool Publishes<T>()
        where T : unmanaged
    {
        Open();
        return _events.Has<T>();
    }

    /// <summary>
    /// A reader of the sim's events of kind <typeparamref name="T"/>, seeing what's published from now on, each event
    /// once. It's no system's, so no save holds where it is.
    /// </summary>
    /// <exception cref="InvalidOperationException">The sim has no events of that kind, or setup has ended.</exception>
    public WatchReader<T> Events<T>()
        where T : unmanaged
    {
        Open();
        return new(_events.Of<T>());
    }
}

/// <summary>
/// A watcher's reader of one kind of event (decision 406): each <see cref="Read"/> gives what was published since the
/// last, as it was published. It never sorts (decision 405): a watcher changes nothing, so no order can matter to the
/// sim, and a stream only a watcher reads never pays for one.
/// </summary>
public sealed class WatchReader<T>
    where T : unmanaged
{
    private readonly Events<T> _stream;
    private long _seen; // S1: a watcher's, never the sim's: a load starts it from there
    private T[] _sorted = []; // ReadSorted's copy, grown once

    internal WatchReader(Events<T> stream)
    {
        _stream = stream;
        _seen = stream.End;
    }

    /// <summary>
    /// The events published since the last call, as published, valid until the next tick, so read them within the
    /// watcher's <see cref="IWatcher.Watch"/>. Events older than the last tick are gone.
    /// </summary>
    public ReadOnlySpan<T> Read()
    {
        var events = _stream.From(_seen);
        _seen = _stream.End;
        return events;
    }

    /// <summary>
    /// What <see cref="Read"/> gives, in the order a system's read gives it, a pass over rows by <see cref="SimId"/>
    /// (decision 405): for a report people read, which reads alike in any history. Sorted in a copy of the reader's
    /// own, so the stream stays as published; valid until the next call.
    /// </summary>
    public ReadOnlySpan<T> ReadSorted()
    {
        var events = _stream.SortedCopyFrom(_seen, ref _sorted);
        _seen = _stream.End;
        return events;
    }
}
