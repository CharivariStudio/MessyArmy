using Loum.Ecs;
using Loum.Interop;

namespace Loum.Tests.Ecs;

/// <summary>
/// A component whose size the data decides, in 64-bit words (decision 203): registered by size,
/// set and read on an entity, copied to each instance at spawn or inherited from the prefab, and
/// read by a query as each row's words, a part's rows only.
/// </summary>
public sealed class WordsComponentTests
{
    private struct Value
    {
        public int Number;
    }

    private static (World World, WordsComponent Own, WordsComponent Shared, Entity Prefab, Entity[] Units) NewWorld(
        int words,
        int count
    )
    {
        var world = new World();
        world.Register<Value>(ComponentKind.State);
        var own = world.RegisterWords("Tests::Bits", words, ComponentKind.State);
        var shared = world.RegisterWords("Tests::TemplateBits", words, ComponentKind.SharedState);
        var prefab = world.CreatePrefab("units::goblin");
        world.Set(prefab, new Value { Number = 1 });
        var start = new ulong[words];
        start[0] = 0b101;
        world.SetWords(prefab, own, start);
        start[^1] |= 1UL << 63;
        world.SetWords(prefab, shared, start);
        var units = new Entity[count];
        world.Spawn(prefab, units);
        return (world, own, shared, prefab, units);
    }

    [Fact]
    public void Each_instance_gets_a_copy_of_its_prefabs_words_at_spawn()
    {
        var (world, own, _, prefab, units) = NewWorld(words: 3, count: 4);
        using var _ = world;
        var read = new ulong[3];

        world.SetWords(units[1], own, [7, 8, 9]);

        world.GetWords(units[0], own, read);
        Assert.Equal([0b101UL, 0, 0], read);
        world.GetWords(units[1], own, read);
        Assert.Equal([7UL, 8, 9], read);
        world.GetWords(prefab, own, read);
        Assert.Equal([0b101UL, 0, 0], read); // the copy changed, not the prefab's
    }

    [Fact]
    public void TryGetWords_reads_words_held_owned_or_inherited_and_says_false_for_none()
    {
        var (world, own, shared, _, units) = NewWorld(words: 2, count: 1);
        using var _ = world;
        var bare = world.CreateEntity();
        var (read, inherited, none) = (new ulong[2], new ulong[2], new ulong[] { 3, 4 });

        Assert.True(world.TryGetWords(units[0], own, read));
        Assert.True(world.TryGetWords(units[0], shared, inherited));
        Assert.False(world.TryGetWords(bare, own, none));
        Assert.Equal([0b101UL, 0], read);
        Assert.Equal([0b101UL, 1UL << 63], inherited);
        Assert.Equal([3UL, 4], none); // left as it was
    }

    [Fact]
    public void A_query_reads_each_rows_words_one_row_after_another_and_a_shared_value_once()
    {
        var (world, own, shared, _, units) = NewWorld(words: 2, count: 3);
        using var _ = world;
        world.SetWords(units[2], own, [1, 2]);
        using var query = world.Query().With(own, Access.ReadWrite).With(shared, Access.Read).Build();

        foreach (var chunk in query)
        {
            var words = chunk.Words(0, own);
            Assert.Equal(6, words.Length);
            Assert.Equal([0b101UL, 0, 0b101, 0, 1, 2], words.ToArray());
            words[1] = 42; // the first row's second word, written in place
            Assert.Equal([0b101UL, 1UL << 63], chunk.SharedWords(1, shared).ToArray());
        }

        var read = new ulong[2];
        world.GetWords(units[0], own, read);
        Assert.Equal([0b101UL, 42], read);
    }

    [Fact]
    public void A_parts_words_are_its_rows_only()
    {
        var (world, own, _, _, units) = NewWorld(words: 2, count: 5);
        using var _ = world;
        for (var i = 0; i < units.Length; i++)
            world.SetWords(units[i], own, [(ulong)i, (ulong)i * 10]);
        using var query = world.Query().With(own, Access.Read).Build();
        var set = new ChunkSet();

        set.Add(query, 0);
        try
        {
            Assert.Equal([2UL, 20, 3, 30], set.Part(0, 2, 2).Words(0, own).ToArray());
        }
        finally
        {
            set.Clear();
        }
    }

    [Fact]
    public void A_term_is_read_as_the_component_it_is()
    {
        var (world, own, shared, _, _) = NewWorld(words: 1, count: 1);
        using var _ = world;
        using var query = world.Query().With(own, Access.Read).With(shared, Access.Read).With<Value>().Build();
        var chunks = 0;

        foreach (var chunk in query)
        {
            chunks++;
            Assert.Equal("Term 0 isn't that component of words.", Refusal(chunk, 0, own, shared));
            Assert.Equal("Term 1 is shared in this chunk: read it with SharedWords.", Refusal(chunk, 1, own, shared));
            Assert.Equal(
                "Term 0 is owned by these rows, not shared: read it with Words.",
                Refusal(chunk, 2, own, shared)
            );
            Assert.Equal("Term 2 isn't that component of words.", Refusal(chunk, 3, own, shared));
        }

        Assert.Equal(1, chunks);
    }

    // A chunk is a ref struct, so no lambda can hold it: each wrong read tried here, its message returned.
    private static string? Refusal(Query.Chunk chunk, int read, WordsComponent own, WordsComponent shared)
    {
        try
        {
            switch (read)
            {
                case 0:
                    _ = chunk.Words(0, shared);
                    break;
                case 1:
                    _ = chunk.Words(1, shared);
                    break;
                case 2:
                    _ = chunk.SharedWords(0, own);
                    break;
                case 3:
                    _ = chunk.Words(2, own);
                    break;
                case 4:
                    _ = chunk.SharedWords(2, shared);
                    break;
                default:
                    _ = chunk.Words(0, own);
                    break;
            }
        }
        catch (InvalidOperationException error)
        {
            return error.Message;
        }

        return null;
    }

    [Fact]
    public void An_optional_term_that_didnt_match_has_no_words_and_no_shared_value()
    {
        using var world = new World();
        world.Register<Value>(ComponentKind.State);
        var own = world.RegisterWords("Tests::Bits", 1, ComponentKind.State);
        var shared = world.RegisterWords("Tests::TemplateBits", 1, ComponentKind.SharedState);
        var plain = world.CreatePrefab("units::plain"); // a Value, neither component of words
        world.Set(plain, new Value { Number = 1 });
        world.Spawn(plain, new Entity[2]);
        using var query = world.Query().With<Value>().Optional(own, Access.Read).Optional(shared, Access.Read).Build();
        var set = new ChunkSet();
        var chunks = 0;

        foreach (var chunk in query)
        {
            chunks++;
            Assert.True(chunk.Words(1, own).IsEmpty);
            Assert.Equal("Term 2 didn't match this chunk.", Refusal(chunk, 4, own, shared));
        }
        set.Add(query, 0);
        try
        {
            Assert.True(set.Part(0, 1, 1).Words(1, own).IsEmpty); // a part of an unmatched term: nothing to cut
        }
        finally
        {
            set.Clear();
        }

        Assert.Equal(1, chunks);
    }

    [Fact]
    public void Words_kept_past_their_loop_are_refused()
    {
        var (world, own, _, _, _) = NewWorld(words: 1, count: 2);
        using var held = world;
        using var query = world.Query().With(own, Access.Read).Build();
        var set = new ChunkSet();
        set.Add(query, 0);
        var part = set.Part(0, 0, 2);
        set.Clear();

        string? message = null;
        try
        {
            _ = part.Words(0, own);
        }
        catch (InvalidOperationException error)
        {
            message = error.Message;
        }

        Assert.Equal("A chunk is only read inside its loop: this one's loop has ended.", message);
    }

    [Fact]
    public void A_query_takes_only_a_component_of_words_its_world_registered_with_that_size()
    {
        var (world, own, _, _, _) = NewWorld(words: 2, count: 1);
        using var _ = world;
        using var other = new World();
        var foreign = other.RegisterWords("Tests::Bits", 4, ComponentKind.State); // another world's, another size

        Assert.Throws<ArgumentException>(() => world.Query().With(foreign));
        Assert.Throws<ArgumentException>(() => world.Query().Optional(foreign));
        Assert.Throws<ArgumentException>(() => world.Query().With(default(WordsComponent)));
        using var query = world.Query().With(own).Build(); // its own: fine
    }

    [Fact]
    public void Words_are_set_and_read_whole()
    {
        var (world, own, _, prefab, _) = NewWorld(words: 2, count: 1);
        using var _ = world;

        Assert.Throws<ArgumentException>(() => world.SetWords(prefab, own, [1]));
        Assert.Throws<ArgumentException>(() => world.GetWords(prefab, own, new ulong[3]));
    }

    [Fact]
    public void Has_says_whether_an_entity_has_the_words()
    {
        var (world, own, _, prefab, _) = NewWorld(words: 1, count: 1);
        using var _ = world;
        var bare = world.CreateEntity();

        Assert.True(world.HasWords(prefab, own));
        Assert.False(world.HasWords(bare, own));
        Assert.Throws<LoumNativeException>(() => world.GetWords(bare, own, new ulong[1]));
    }

    [Theory]
    [InlineData("Tests::Bits", 0, ComponentKind.State, typeof(ArgumentOutOfRangeException))] // no word
    [InlineData("Tests::Bits", 1, ComponentKind.Tag, typeof(ArgumentException))] // a tag holds nothing
    [InlineData("Tests.Bits", 1, ComponentKind.State, typeof(ArgumentException))] // not a plain name: refused in every build
    [InlineData("Tests::_", 1, ComponentKind.State, typeof(ArgumentException))]
    public void A_component_of_words_has_words_data_and_a_plain_name(
        string name,
        int words,
        ComponentKind kind,
        Type refusal
    )
    {
        using var world = new World();

        Assert.Throws(refusal, () => world.RegisterWords(name, words, kind));
    }

    [Fact]
    public void A_name_is_registered_once_and_before_the_seal()
    {
        using var world = new World();
        world.RegisterWords("Tests::Bits", 1, ComponentKind.State);

        Assert.Throws<InvalidOperationException>(() => world.RegisterWords("Tests::Bits", 2, ComponentKind.State)); // in release too
        world.SealComponents();
        Assert.Throws<InvalidOperationException>(() => world.RegisterWords("Tests::Late", 1, ComponentKind.State));
    }

    [Fact]
    public void A_freed_world_has_no_words_to_give()
    {
        var (world, own, _, prefab, _) = NewWorld(words: 1, count: 1);
        world.Dispose();

        Assert.Throws<ObjectDisposedException>(() => world.GetWords(prefab, own, new ulong[1]));
        Assert.Throws<ObjectDisposedException>(() => world.SetWords(prefab, own, [1]));
    }

    [Fact]
    public void A_chunk_refuses_another_worlds_component_with_the_same_id_and_another_size()
    {
        var (world, own, _, _, _) = NewWorld(words: 1, count: 1);
        using var _ = world;
        using var other = new World();
        other.Register<Value>(ComponentKind.State);
        var twin = other.RegisterWords("Tests::Bits", 3, ComponentKind.State); // registered in the same order
        Assert.Equal(own.Id, twin.Id); // ids are per world: the same here
        using var query = world.Query().With(own, Access.Read).Build();
        var chunks = 0;

        foreach (var chunk in query)
        {
            chunks++;
            Assert.Equal("Term 0 isn't that component of words.", Refusal(chunk, 5, twin, twin));
        }

        Assert.Equal(1, chunks);
    }
}
