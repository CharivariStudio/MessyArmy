using Loum.Authoring;

namespace Loum.Presentation.Looks;

/// <summary>
/// An entry's look by its section and its key (decision 504): <c>buildings</c> and <c>warehouse</c>, whose resource is
/// <c>buildings/warehouse</c> in the game's looks folder. A presenter names one from the bake's handle,
/// <see cref="Of{T}(EntryKey{T})"/>, never by a string it types.
/// </summary>
/// <param name="Section">The section's key in the data: <c>buildings</c>.</param>
/// <param name="Key">The entry's key: <c>warehouse</c>.</param>
public readonly record struct LookId(string Section, string Key)
{
    /// <summary>False for <c>default</c>: no look named.</summary>
    public bool IsValid => !string.IsNullOrEmpty(Section) && !string.IsNullOrEmpty(Key);

    /// <summary>The look of the entry <paramref name="entry"/> names: <c>LookId.Of(Buildings.Warehouse)</c>.</summary>
    public static LookId Of<T>(EntryKey<T> entry)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new(T.Shape.Key, entry.Key);
    }

    /// <summary>The look as the data names its entry: <c>buildings.warehouse</c>.</summary>
    public override string ToString() => $"{Section}.{Key}";
}
