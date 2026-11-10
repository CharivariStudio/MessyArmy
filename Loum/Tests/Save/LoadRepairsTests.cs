using Loum.Core;

namespace Loum.Tests.Save;

/// <summary>
/// What a game's <see cref="ILoadRepair"/> systems say of a load: one <see cref="LoadChange.Repaired"/> line per
/// component and what it's of, keyed by the component's name in a save, its count added up. Messy's walk is the one that
/// repairs in play (Messy.Tests, <c>MovementSaveTests</c>).
/// </summary>
public sealed class LoadRepairsTests
{
    [Fact]
    public void A_repair_said_twice_for_the_same_is_one_line_with_both_counts()
    {
        var repairs = new LoadRepairs();

        repairs.Repaired<SimId>("walk", 2);
        repairs.Repaired<SimId>("swim", 1);
        repairs.Repaired<SimId>("walk", 3);
        repairs.Repaired<SimId>(null, 4);

        Assert.Equal(
            [
                new LoadNote(LoadChange.Repaired, LoadItem.Component, "Loum::Core::SimId", "walk", 5),
                new LoadNote(LoadChange.Repaired, LoadItem.Component, "Loum::Core::SimId", "swim", 1),
                new LoadNote(LoadChange.Repaired, LoadItem.Component, "Loum::Core::SimId", null, 4),
            ],
            repairs.Notes
        );
    }

    [Fact]
    public void A_repair_of_no_unit_is_refused()
    {
        var repairs = new LoadRepairs();

        Assert.Throws<ArgumentOutOfRangeException>(() => repairs.Repaired<SimId>("walk", 0));
        Assert.Empty(repairs.Notes);
    }
}
