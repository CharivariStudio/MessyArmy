using SoftwareBrewer.Traits;

namespace Messy.Core.Traits;

/// <summary>The entity stores resources (by resource data id) up to a shared capacity.</summary>
public sealed class StorageTrait : Trait
{
    private readonly Dictionary<ushort, int> _amounts = new();

    public StorageTrait(int capacity)
    {
        if (capacity < 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
    }

    public int Capacity { get; }
    public int Used { get; private set; }
    public int Free => Capacity - Used;

    public event Action<StorageTrait, ushort>? Changed;

    public int Amount(ushort resourceId) => _amounts.GetValueOrDefault(resourceId);

    /// <summary>Stores as much as fits; returns the amount actually stored.</summary>
    public int Store(ushort resourceId, int amount)
    {
        var stored = Math.Min(Math.Max(amount, 0), Free);
        if (stored == 0) return 0;
        _amounts[resourceId] = Amount(resourceId) + stored;
        Used += stored;
        Changed?.Invoke(this, resourceId);
        return stored;
    }

    /// <summary>Takes up to <paramref name="amount"/>; returns the amount actually taken.</summary>
    public int Take(ushort resourceId, int amount)
    {
        var taken = Math.Min(Math.Max(amount, 0), Amount(resourceId));
        if (taken == 0) return 0;
        var left = Amount(resourceId) - taken;
        if (left == 0) _amounts.Remove(resourceId);
        else _amounts[resourceId] = left;
        Used -= taken;
        Changed?.Invoke(this, resourceId);
        return taken;
    }
}
