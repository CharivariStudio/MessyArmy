using Loum.Interop;

namespace Loum.Ecs;

/// <summary>
/// A word set a presence held as bits is read from (decision 511), and where: on the entity itself, on its prefab
/// (inherited), or on a type's companion, the target of the unit's pair with <see cref="Held.Up"/>; <see cref="Offset"/> words in.
/// </summary>
internal readonly record struct BitSource(WordsComponent Component, int Offset);

/// <summary>
/// How a query reads a presence of decision 511, a named trait's component or a code tag, as its world holds it: a tag in
/// the tables, or a bit in the union of word sets; and a trait's stats, their columns taken once a chunk. A trait's is
/// set when its sim is built, from the data then; a code tag's when the world's components are sealed.
/// </summary>
internal sealed class Held
{
    /// <summary>What the query names it by in a message: <c>traits.builder</c>, <c>Asleep</c>.</summary>
    public required string Name { get; init; }

    /// <summary>How it's stored.</summary>
    public required Storage Storage { get; init; }

    /// <summary>Stored as a table: the tag a query matches, the component's own id.</summary>
    public ulong Tag { get; init; }

    /// <summary>Stored as bits: its bit, in each of <see cref="Sources"/> at its offset.</summary>
    public int Bit { get; init; }

    /// <summary>Stored as bits: the word sets whose union holds it, the first one on the entity itself.</summary>
    public IReadOnlyList<BitSource> Sources { get; init; } = [];

    /// <summary>A trait's stats, five ids each, as a stat term reads them (<see cref="QueryBuilder.Stat(Entity, Access)"/>).</summary>
    public IReadOnlyList<ulong> Stats { get; init; } = [];

    /// <summary>Why its stats can't be read, a stat the component names and the data doesn't declare; null when they can.</summary>
    public string? Missing { get; init; }

    /// <summary>
    /// The relationship from a unit to its type's companion (decision 334): where its bit is, when stored as bits, among
    /// what its type passes down; null on a world without types.
    /// </summary>
    public Relationship? Up { get; init; }

    /// <summary>The component each prefab holds naming itself, read once a chunk: which prefab's type holds the trait's stats.</summary>
    public ulong Prefab { get; init; }

    /// <summary>
    /// By prefab id: the companion whose columns hold the trait's stats for its units, the nearest type of its chain
    /// holding the trait through <c>shared</c> (decisions 332 and 334), for a prefab whose own table doesn't.
    /// </summary>
    public IReadOnlyDictionary<ulong, ulong> Owners { get; init; } = new Dictionary<ulong, ulong>();
}

public sealed partial class World
{
    // Decision 511: what's registered of named traits' components, code tags held as bits and grants; then how each is
    // held, by its ComponentIndex, set when the world is sealed (a code tag) or its sim built (a trait). Looked up only (D2).
    private readonly List<(int Index, ulong Id, Type Type, string Key, IReadOnlyList<string> Stats)> _traitComponents =
    [];
    private readonly List<(int Index, ulong Id, string Name)> _bitsTags = [];
    private readonly List<(ulong Granter, int GranterIndex, string GranterName, int Trait)> _grants = [];
    private readonly Dictionary<int, Held> _held = [];
    private readonly HashSet<int> _bitsIndexes = [];
    private readonly HashSet<int> _traitIndexes = []; // looked up only (D2)

    // Decision 512: each job's component, by its ComponentIndex too.
    private readonly List<(int Index, ulong Id, string Key, object Kind)> _jobs = [];
    private readonly HashSet<int> _jobIndexes = []; // looked up only (D2)

    // Decision 513: each job layer's bit tag, by its ComponentIndex too.
    private readonly List<(int Index, string Key, Type Type)> _jobLayers = [];
    private readonly HashSet<int> _jobLayerIndexes = []; // looked up only (D2)

    /// <summary>
    /// The word set of code tags held as bits (decision 511), <c>Loum::Tags</c>, a bit per tag in the order of their
    /// saved names: registered when the components are sealed, null when no tag is held as bits.
    /// </summary>
    internal WordsComponent? TagWords { get; private set; }

    /// <summary>The code tags held as bits, by their saved names, in their bits' order.</summary>
    internal IReadOnlyList<string> BitsTagNames { get; private set; } = [];

    /// <summary>Every named trait's component registered (decision 511): its index, id, type, trait key and stats' names.</summary>
    internal IReadOnlyList<(int Index, ulong Id, Type Type, string Key, IReadOnlyList<string> Stats)> TraitComponents =>
        _traitComponents;

    /// <summary>Every grant registered (decision 511): the granting component's id, index and saved name, then the granted trait's component index.</summary>
    internal IReadOnlyList<(ulong Granter, int GranterIndex, string GranterName, int Trait)> Grants => _grants;

    /// <summary>Registers <typeparamref name="T"/>, the component of the named trait <paramref name="key"/> with its stats' names: a tag never saved, its bit the truth.</summary>
    internal void RegisterTrait<T>(string key, IReadOnlyList<string> stats)
        where T : unmanaged
    {
        Register<T>(ComponentKind.Tag, savedTag: false);
        foreach (var (_, _, type, other, _) in _traitComponents)
        {
            if (other == key)
            {
                throw new InvalidOperationException(
                    $"{typeof(T).Name} and {type.Name} are both the component of traits.{key}: a trait has one."
                );
            }
        }
        _traitComponents.Add((ComponentIndex<T>.Value, Id<T>(), typeof(T), key, stats));
        _traitIndexes.Add(ComponentIndex<T>.Value);
    }

    /// <summary>Registers <typeparamref name="T"/>, a code tag held as bits (decision 511): its bit in <see cref="TagWords"/>.</summary>
    internal void RegisterBitsTag<T>()
        where T : unmanaged
    {
        Register<T>(ComponentKind.Tag, savedTag: false);
        _bitsTags.Add((ComponentIndex<T>.Value, Id<T>(), SavedLayout.NameOf(typeof(T))));
        _bitsIndexes.Add(ComponentIndex<T>.Value);
    }

    /// <summary>Registers that holding <typeparamref name="T"/> grants the named trait whose component is <typeparamref name="TTrait"/>.</summary>
    /// <exception cref="InvalidOperationException">Either isn't registered, <typeparamref name="TTrait"/> isn't a trait's component, or <typeparamref name="T"/> is neither a tag nor a state.</exception>
    internal void RegisterGrant<T, TTrait>()
        where T : unmanaged
        where TTrait : unmanaged
    {
        var trait = ComponentIndex<TTrait>.Value;
        _ = Id<TTrait>();
        if (!_traitIndexes.Contains(trait))
        {
            throw new InvalidOperationException(
                $"{typeof(TTrait).Name} isn't a named trait's component: [Grants] names one the bake writes."
            );
        }
        if (KindOf<T>() is not (ComponentKind.Tag or ComponentKind.State))
            throw new InvalidOperationException($"{typeof(T).Name}: only a [Tag] or a [State] grants a trait.");
        _grants.Add((Id<T>(), ComponentIndex<T>.Value, SavedLayout.NameOf(typeof(T)), trait));
    }

    /// <summary>
    /// Every job's component registered (decision 512): its index, id, the job's key, and what Loum.Core keeps of it, a
    /// typed object this namespace doesn't name. In the order registered, the game's components' full names'.
    /// </summary>
    internal IReadOnlyList<(int Index, ulong Id, string Key, object Kind)> Jobs => _jobs;

    /// <summary>Registers <typeparamref name="T"/>, a registered [State], as the component of the job <paramref name="key"/>, <paramref name="kind"/> Loum.Core's.</summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't a [State], or another component is the job's, or it's registered as a job already.</exception>
    internal void RegisterJob<T>(string key, object kind)
        where T : unmanaged
    {
        if (KindOf<T>() != ComponentKind.State)
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} isn't a [State]: a job's component is one, its fields the job's own (decision 512)."
            );
        }
        var index = ComponentIndex<T>.Value;
        foreach (var (other, _, job, _) in _jobs)
        {
            if (job == key || other == index)
            {
                throw new InvalidOperationException(
                    job == key
                        ? $"{typeof(T).Name} and another component are both the component of jobs.{key}: a job has one (decision 512)."
                        : $"{typeof(T).Name} is the component of a job already: one job a component (decision 512)."
                );
            }
        }
        _jobs.Add((index, Id<T>(), key, kind));
        _jobIndexes.Add(index);
    }

    /// <summary>
    /// Every job layer's bit tag registered (decision 513): its index, the layer's key and its type. In the order
    /// registered, the game's components' full names'.
    /// </summary>
    internal IReadOnlyList<(int Index, string Key, Type Type)> JobLayers => _jobLayers;

    /// <summary>Registers <typeparamref name="T"/>, a registered code tag held as bits, as the bit of the job layer <paramref name="key"/>.</summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't a [Tag] held as bits, or another tag is the layer's, or it's a layer's already.</exception>
    internal void RegisterJobLayer<T>(string key)
        where T : unmanaged
    {
        if (!IsBitsTag<T>())
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} isn't a [Tag] held as bits: a job layer's bit is one, [Tag(Storage = Storage.Bits)] (decision 513)."
            );
        }
        var index = ComponentIndex<T>.Value;
        foreach (var (other, layer, _) in _jobLayers)
        {
            if (layer == key || other == index)
            {
                throw new InvalidOperationException(
                    layer == key
                        ? $"{typeof(T).Name} and another tag are both the bit of the job layer `{key}`: a layer has one (decision 513)."
                        : $"{typeof(T).Name} is the bit of a job layer already: one layer a tag (decision 513)."
                );
            }
        }
        _jobLayers.Add((index, key, typeof(T)));
        _jobLayerIndexes.Add(index);
    }

    /// <summary>True when <typeparamref name="T"/> is a job layer's bit (decision 513).</summary>
    internal bool IsJobLayer<T>()
        where T : unmanaged => _jobLayerIndexes.Contains(ComponentIndex<T>.Value);

    /// <summary>True when <typeparamref name="T"/> is a job's component (decision 512).</summary>
    internal bool IsJob<T>()
        where T : unmanaged => _jobIndexes.Contains(ComponentIndex<T>.Value);

    /// <summary>True when <typeparamref name="T"/> is a code tag held as bits.</summary>
    internal bool IsBitsTag<T>()
        where T : unmanaged => _bitsIndexes.Contains(ComponentIndex<T>.Value);

    /// <summary>True when the component at <paramref name="index"/> (its ComponentIndex) is a code tag held as bits.</summary>
    internal bool IsBitsTag(int index) => _bitsIndexes.Contains(index);

    /// <summary>The bit in <see cref="TagWords"/> of the code tag held as bits at <paramref name="index"/> (its ComponentIndex), once the components are sealed.</summary>
    internal int BitsTagBitOf(int index) => _held[index].Bit;

    /// <summary>True when <typeparamref name="T"/> is a named trait's component.</summary>
    internal bool IsTraitComponent<T>()
        where T : unmanaged
    {
        var index = ComponentIndex<T>.Value;
        return _traitIndexes.Contains(index);
    }

    /// <summary>True when <paramref name="entity"/> holds the component, tag or pair <paramref name="id"/>, its own or its prefab's.</summary>
    internal bool HasId(Entity entity, ulong id)
    {
        Status.Check(Native.loum_ecs_has(Handle, entity.Id, id, out var has), "Checking an id");
        return has;
    }

    /// <summary>The one int a component or pair <paramref name="id"/> of four bytes holds on <paramref name="entity"/>: a stat's part.</summary>
    internal int ReadInt(Entity entity, ulong id) => GetId<int>(entity, id);

    /// <summary>Sets how the named trait's component at <paramref name="index"/> is held: its sim's, from the data.</summary>
    internal void Hold(int index, Held held) => _held[index] = held;

    /// <summary>How <typeparamref name="T"/>, a named trait's component or a code tag, is held; null for any other component.</summary>
    /// <exception cref="InvalidOperationException">It's a named trait's component whose trait this world's data lacks.</exception>
    internal Held? HeldOf<T>()
        where T : unmanaged
    {
        var index = ComponentIndex<T>.Value;
        _ = Id<T>(); // throws for an unregistered type
        if (_held.TryGetValue(index, out var held))
            return held;
        foreach (var (registered, _, _, key, _) in _traitComponents)
        {
            if (registered == index)
            {
                throw new InvalidOperationException(
                    $"{typeof(T).Name} is the component of traits.{key}, which this sim's data has no trait of: a trait gone from the data, its component still the game's (decision 511)."
                );
            }
        }
        return null;
    }

    // Decision 511: the code tags held as bits get their word set as the components are sealed, a bit each in the order
    // of their saved names, so a save names them as the trait words' bits are named.
    private void SealBitsTags()
    {
        if (_bitsTags.Count == 0)
            return;
        var ordered = _bitsTags.AsValueEnumerable().OrderBy(static t => t.Name, StringComparer.Ordinal).ToArray(); // D5: a saved name is one type's
        var words = RegisterWords("Loum::Tags", Math.Max(1, (ordered.Length + 63) / 64), ComponentKind.State);
        TagWords = words;
        BitsTagNames = [.. ordered.AsValueEnumerable().Select(static t => t.Name)];
        for (var bit = 0; bit < ordered.Length; bit++)
        {
            _held[ordered[bit].Index] = new Held
            {
                Name = ordered[bit].Name,
                Storage = Storage.Bits,
                Bit = bit,
                Sources = [new BitSource(words, 0)],
            };
        }
    }
}
