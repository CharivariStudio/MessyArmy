using Loum.Authoring;

namespace Messy.Game;

/// <summary>How a game starts (<c>start:</c>, decision 120): Messy's own, read by <see cref="MessyStart"/>.</summary>
[SectionData("start", Single = true)]
public partial struct StartSettings
{
    /// <summary>How many factions the player picks, at least 1: each brings its recruits.</summary>
    [Count(Min = 1, Max = int.MaxValue)]
    public long Factions;
}
