using Loum.Core;
using Loum.Presentation;
using Loum.Tests.Authoring;

namespace Loum.Tests.Presentation;

/// <summary>
/// A channel a restart's new world can't read (#403): emptied, its gone slots listed by the next copy alone, in both
/// modes, whose builds and publishes copy it the same way.
/// </summary>
public sealed class RefusedChannelTests
{
    [Fact]
    public void A_channel_emptied_by_a_restart_lists_its_gone_slots_once_then_none()
    {
        using var sim = new Sim(
            1,
            SimCommandsTests.Loaded,
            SimStart.Empty.Spawn(SimCommandsTests.Loaded.Find<UnitEntry>("walker"), 3),
            threads: 1
        );
        var writer = new ChannelWriter<SimId>(new ComponentSource<SimId>());
        var slots = new SnapshotSlots();
        writer.Open(sim.World);
        writer.Copy(slots, previousTaken: false);
        var columns = writer.Columns;

        writer.Free();
        columns.Empty();
        var refused = new RefusedWriter(writer, emptied: true);
        refused.Copy(slots, previousTaken: false);
        var first = columns.ChangedSlots.ToArray();
        refused.Copy(slots, previousTaken: false);
        var second = columns.ChangedSlots.ToArray();

        Assert.Equal([0, 1, 2], first);
        Assert.Empty(second);
        Assert.False(columns.Has.AsSpan(0, 3).Contains(true));
    }
}
