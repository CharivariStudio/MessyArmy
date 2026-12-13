using Loum.Authoring;

namespace Loum.Presentation.Looks;

/// <summary>
/// Names the look of one entry of the game's data, by its section and its key: <c>buildings</c> and <c>warehouse</c>.
/// Make one from the entry's generated handle with <see cref="Of{T}(EntryKey{T})"/>, never from a string you type. A
/// game's code seldom needs one: it reads a look by the entry's handle through the kit's <c>ILooks</c>, and preloads
/// the lists of ids its generated looks give, a section's each.
/// </summary>
/// <remarks>
/// Decision 504: the look's resource is <c>buildings/warehouse</c> in the game's looks folder.
/// </remarks>
/// <param name="Section">The section's key in the data: <c>buildings</c>.</param>
/// <param name="Key">The entry's key: <c>warehouse</c>.</param>
public readonly record struct LookId(string Section, string Key)
{
    /// <summary>Whether it names a look: false for <c>default</c>.</summary>
    public bool IsValid => !string.IsNullOrEmpty(Section) && !string.IsNullOrEmpty(Key);

    /// <summary>The look of the entry <paramref name="entry"/> names: <c>LookId.Of(Buildings.Warehouse)</c>.</summary>
    /// <typeparam name="T">The entry's section, which gives the look's section.</typeparam>
    /// <param name="entry">The entry's generated handle.</param>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    public static LookId Of<T>(EntryKey<T> entry)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new(T.Shape.Key, entry.Key);
    }

    /// <summary>The look as the data names its entry: <c>buildings.warehouse</c>.</summary>
    public override string ToString() => $"{Section}.{Key}";
}
