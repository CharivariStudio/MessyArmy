namespace Loum.Authoring;

/// <summary>
/// <c>sim:</c>, Loum's own section (decision 80): read before every other, since each duration and
/// rate converts through it. The clock and presenters read it from the loaded data.
/// </summary>
[SectionData("sim", Single = true)]
public partial struct SimSettings
{
    /// <summary>How many ticks make a second: every duration is a whole number of them.</summary>
    [Count(Min = 1, Max = int.MaxValue)]
    public long TicksPerSecond;
}
