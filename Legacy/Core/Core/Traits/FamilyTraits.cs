using SoftwareBrewer.Traits;

namespace Messy.Core.Traits;

/// <summary>Brutes are better at fighting.</summary>
public sealed class BruteTrait : Trait, ICombatModifier
{
    public BruteTrait(int attackBonusPercent) => AttackBonusPercent = attackBonusPercent;

    public int AttackBonusPercent { get; }
}

/// <summary>Scouts can explore.</summary>
public sealed class ScoutTrait : Trait, IExplorer
{
    public ScoutTrait(int revealRadius) => RevealRadius = revealRadius;

    public int RevealRadius { get; }
}

/// <summary>Mages unlock bonuses.</summary>
public sealed class MageTrait : Trait, IUnlockProvider
{
    private readonly HashSet<ushort> _unlocks;

    public MageTrait(IEnumerable<ushort> unlocks) => _unlocks = new HashSet<ushort>(unlocks);

    public IReadOnlyCollection<ushort> Unlocks => _unlocks;
}
