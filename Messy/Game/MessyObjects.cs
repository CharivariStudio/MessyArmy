using Loum.Authoring;
using Loum.Values;

namespace Messy.Game;

/// <summary>
/// The data's map objects as the map reads them (decision 437): each by its place, the order of the data's keys, with
/// its footprint when it has one. A presenter draws a placed object by its key (<see cref="Keys"/>). Read-only once
/// made.
/// </summary>
public sealed class MessyObjects
{
    private readonly string[] _keys;
    private readonly Footprint?[] _footprints;

    /// <summary>Map objects with their footprints, by place: a test's exact table, and what <see cref="Of"/> makes from the data.</summary>
    internal MessyObjects((string Key, Footprint? Footprint)[] objects)
    {
        _keys = [.. objects.AsValueEnumerable().Select(static o => o.Key)];
        _footprints = [.. objects.AsValueEnumerable().Select(static o => o.Footprint)];
    }

    /// <summary>No map object: a map that has none.</summary>
    internal static MessyObjects None { get; } = new([]);

    /// <summary>The map objects of <paramref name="data"/>, each with its footprint, from <c>footprints:</c> (decision 441).</summary>
    internal static MessyObjects Of(GameData data)
    {
        var ids = data.Ids<MapObjectEntry>();
        var objects = new (string, Footprint?)[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            var footprint =
                data.TryFind<FootprintEntry>(data.Key(ids[i]), out var at) && data.Entry(at) is var written
                    ? new Footprint(written.From ?? default, written.Rows)
                    : null;
            objects[i] = (data.Key(ids[i]), footprint);
        }
        return new MessyObjects(objects);
    }

    /// <summary>How many map objects there are.</summary>
    public int Count => _keys.Length;

    /// <summary>Each map object's key, by its place.</summary>
    public IReadOnlyList<string> Keys => _keys;

    /// <summary>The place of the map object keyed <paramref name="key"/>; -1 when there's none.</summary>
    public int Place(string key) => Array.IndexOf(_keys, key);

    /// <summary>
    /// The place of a map object named by its handle (decision 117), <c>objects.Place(MapObjects.Tree)</c>: how a
    /// presenter names one, so one renamed in the data stops its build; -1 when the data has it no more.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="mapObject"/> is null.</exception>
    public int Place(EntryKey<MapObjectEntry> mapObject)
    {
        ArgumentNullException.ThrowIfNull(mapObject);
        return Place(mapObject.Key);
    }

    /// <summary>
    /// How the data names a map object, <c>map_objects.tree</c>, from its handle: the name an editor tool writes its
    /// footprint under (#143), which a presenter can't read off the handle itself.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="mapObject"/> is null.</exception>
    public static string Element(EntryKey<MapObjectEntry> mapObject)
    {
        ArgumentNullException.ThrowIfNull(mapObject);
        return mapObject.ToString();
    }

    /// <summary>The footprint of the map object at <paramref name="place"/>; null when it blocks nothing, or isn't one.</summary>
    public Footprint? Footprint(int place) => (uint)place < (uint)_footprints.Length ? _footprints[place] : null;
}

/// <summary>A map object placed on the map (decision 437): its tile, and its place among <see cref="MessyMap.Objects"/>.</summary>
/// <param name="X">Its tile along x.</param>
/// <param name="Y">Its tile along y.</param>
/// <param name="Entry">Its place among the map's <see cref="MessyObjects"/>.</param>
public readonly record struct PlacedObject(int X, int Y, int Entry);
