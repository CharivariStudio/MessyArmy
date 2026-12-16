using SoftwareBrewer.Properties;

namespace Messy.Tests.Presenter;

/// <summary>
/// A UI's values are SoftwareBrewer's <see cref="Prop{T}"/> (decision 518), which a system writes as the sim changes,
/// a building site's <c>Prop&lt;bool&gt; UnderConstruction</c> and <c>Prop&lt;int&gt; Progress</c> first (#454).
/// Decision 49: a write that changes one allocates no managed byte, whether 0, 1 or 2 named handlers listen on
/// <c>Changed</c>. <c>Updated</c> is raised on every write, <c>Changed</c> on a change only, so a system writes only
/// what changed. <c>Dispose</c> allocates (its <c>GetInvocationList</c>), once, at the end of the prop's life.
/// </summary>
public sealed class PropAllocationTests
{
    private const int Writes = 100;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void A_write_that_changes_a_Prop_of_int_allocates_nothing(int handlers)
    {
        var progress = new Prop<int>(0);
        var listeners = Listen(progress, handlers);
        progress.Value = 1; // warmed: the setter, its comparer and the handlers compiled

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var value = 2; value < Writes + 2; value++)
            progress.Value = value;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.All(listeners, listener => Assert.Equal(Writes + 1, listener.Changes));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void A_write_that_changes_a_Prop_of_bool_allocates_nothing(int handlers)
    {
        var underConstruction = new Prop<bool>(false);
        var listeners = Listen(underConstruction, handlers);
        underConstruction.Value = !underConstruction.Value; // warmed: the getter, the setter and the handlers

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var write = 0; write < Writes; write++)
            underConstruction.Value = !underConstruction.Value;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.All(listeners, listener => Assert.Equal(Writes + 1, listener.Changes));
    }

    [Fact]
    public void Updated_is_raised_on_every_write_and_Changed_on_a_change_only()
    {
        var progress = new Prop<int>(40);
        var listener = new Listener();
        progress.Changed += listener.OnIntChanged;
        progress.Updated += listener.OnIntUpdated;

        progress.Value = 40;
        progress.Value = 41;
        progress.Value = 41;

        Assert.Equal(3, listener.Updates);
        Assert.Equal(1, listener.Changes);
        Assert.Equal((41, 40), (listener.LastValue, listener.LastOldValue));
    }

    [Fact]
    public void Dispose_lets_every_handler_go()
    {
        var progress = new Prop<int>(0);
        var listener = new Listener();
        progress.Changed += listener.OnIntChanged;
        progress.Updated += listener.OnIntUpdated;

        progress.Dispose();
        progress.Value = 1;

        Assert.Equal((0, 0), (listener.Changes, listener.Updates));
    }

    // `count` listeners, each a named handler on the prop's Changed, as a UI's node is.
    private static Listener[] Listen(Prop<int> prop, int count)
    {
        var listeners = new Listener[count];
        for (var i = 0; i < count; i++)
        {
            listeners[i] = new Listener();
            prop.Changed += listeners[i].OnIntChanged;
        }
        return listeners;
    }

    private static Listener[] Listen(Prop<bool> prop, int count)
    {
        var listeners = new Listener[count];
        for (var i = 0; i < count; i++)
        {
            listeners[i] = new Listener();
            prop.Changed += listeners[i].OnBoolChanged;
        }
        return listeners;
    }

    // What a UI does with a prop's events, counted.
    private sealed class Listener
    {
        public int Changes { get; private set; }

        public int Updates { get; private set; }

        public int LastValue { get; private set; }

        public int LastOldValue { get; private set; }

        public void OnIntChanged(object sender, int value, int oldValue)
        {
            Changes++;
            (LastValue, LastOldValue) = (value, oldValue);
        }

        public void OnIntUpdated(object sender, int value) => Updates++;

        public void OnBoolChanged(object sender, bool value, bool oldValue) => Changes++;
    }
}
