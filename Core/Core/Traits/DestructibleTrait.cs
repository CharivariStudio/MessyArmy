using SoftwareBrewer.Properties;
using SoftwareBrewer.Traits;

namespace Messy.Core.Traits;

/// <summary>The entity has health and can be destroyed.</summary>
public sealed class DestructibleTrait : Trait
{
    public DestructibleTrait(int maxHealth)
    {
        if (maxHealth <= 0) throw new ArgumentOutOfRangeException(nameof(maxHealth));
        Health = new MinMaxProp<int>();
        Health.MinLimit.Value = 0;
        Health.MaxLimit.Value = maxHealth;
        Health.Value = maxHealth;
    }

    public IPropertyMinMax<int> Health { get; }

    public bool IsDestroyed => Health.Value <= 0;

    public event Action<DestructibleTrait>? Destroyed;

    public void ApplyDamage(int amount)
    {
        if (amount <= 0 || IsDestroyed) return;
        Health.Value -= amount;
        if (IsDestroyed)
            Destroyed?.Invoke(this);
    }

    public void Repair(int amount)
    {
        if (amount <= 0 || IsDestroyed) return;
        Health.Value += amount;
    }
}
