using SoftwareBrewer.Traits;

namespace Messy.Core.Traits;

// Capabilities are what gameplay code queries. Traits implement them; any number of traits on a
// host (or inherited from its faction/family) can contribute to the same capability.

/// <summary>Contributes to an entity's attack. Bonuses are summed, so stacking is order-independent.</summary>
public interface ICombatModifier
{
    int AttackBonusPercent { get; }
}

/// <summary>The entity can explore (reveal map around it).</summary>
public interface IExplorer
{
    int RevealRadius { get; }
}

/// <summary>Unlocks bonuses, identified by their data id.</summary>
public interface IUnlockProvider
{
    IReadOnlyCollection<ushort> Unlocks { get; }
}

public static class CapabilityQueries
{
    public static int AttackBonusPercent(this TraitContainer traits)
    {
        var sum = 0;
        foreach (var modifier in traits.All<ICombatModifier>())
            sum += modifier.AttackBonusPercent;
        return sum;
    }

    /// <summary>Integer math so the sim stays deterministic across platforms.</summary>
    public static int ModifiedAttack(this TraitContainer traits, int baseAttack)
        => baseAttack + baseAttack * traits.AttackBonusPercent() / 100;

    public static bool CanExplore(this TraitContainer traits) => traits.Has<IExplorer>();

    /// <summary>Largest radius among all explorer traits, 0 if none.</summary>
    public static int RevealRadius(this TraitContainer traits)
    {
        var radius = 0;
        foreach (var explorer in traits.All<IExplorer>())
            radius = Math.Max(radius, explorer.RevealRadius);
        return radius;
    }

    public static bool IsUnlocked(this TraitContainer traits, ushort bonusId)
    {
        foreach (var provider in traits.All<IUnlockProvider>())
            if (provider.Unlocks.Contains(bonusId))
                return true;
        return false;
    }
}
