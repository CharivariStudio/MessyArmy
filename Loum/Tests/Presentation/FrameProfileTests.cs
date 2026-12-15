using Loum.Presentation;
using Loum.Tests.Support;

namespace Loum.Tests.Presentation;

/// <summary>
/// A presenter's frame zones (#416): named by the node's type and method in the Profile build, nothing in every other,
/// and never an allocation once a node's zone is made, since every frame opens them.
/// </summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class FrameProfileTests
{
    private sealed class UnitsProbe
    {
        public void Process()
        {
            using var zone = FrameProfile.Zone(this);
            using var inner = FrameProfile.Zone(this, "Inner"); // nested in the one above
        }
    }

    private sealed class MapProbe
    {
        public void Process()
        {
            using var zone = FrameProfile.Zone(this);
        }
    }

    [Fact]
    public void A_frames_zones_allocate_nothing_once_made()
    {
        var (units, map) = (new UnitsProbe(), new MapProbe());
        // A zone found again compares its key for the first time, making .NET's default comparers of the key's types:
        // 88 bytes once a process, in the Profile build, on a node's second frame: this run is the first, the guard's own
        // warm-up the second.
        units.Process();

        AllocationGuard.AssertNone(
            () =>
            {
                units.Process();
                map.Process();
            },
            times: 200
        );
    }

    [Fact]
    public void A_zone_of_no_node_is_refused() =>
        Assert.Throws<ArgumentNullException>(() =>
        {
            using var zone = FrameProfile.Zone(null!); // !: the refusal tested
        });

#if LOUM_PROFILE
    [Fact]
    public void A_zone_is_one_location_for_a_nodes_type_and_method()
    {
        var process = Loum.Core.Tracy.FrameSite(typeof(UnitsProbe), "_Process");

        Assert.Equal(process, Loum.Core.Tracy.FrameSite(typeof(UnitsProbe), "_Process"));
        Assert.NotEqual(process, Loum.Core.Tracy.FrameSite(typeof(UnitsProbe), "_Draw"));
        Assert.NotEqual(process, Loum.Core.Tracy.FrameSite(typeof(MapProbe), "_Process"));
    }
#endif
}
