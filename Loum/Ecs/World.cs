using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Loum.Interop;
using Loum.Values;

namespace Loum.Ecs;

/// <summary>
/// A Flecs world: holds every component of a simulation. <c>Sim</c> owns one and disposes it;
/// gameplay never creates or frees a world. Every call is checked on the native side too: a dead
/// entity or a wrong size throws <see cref="LoumNativeException"/>, in every build.
/// </summary>
public sealed partial class World : IDisposable
{
    private ulong _handle; // a checked handle; 0 once disposed
    private int _runningLoops; // query loops started and not yet ended: Dispose waits for them
    private readonly int _maxLoops; // how many may run at once
    private bool _ownedBySim; // a Sim's world: only the Sim frees it, and its components are fixed once its systems exist
    private bool _componentsSealed;
    private bool _watching; // decision 417: a watcher of the Sim is made or watches, and sees a WorldView only

    // This world's Flecs id and kind for each component, indexed by ComponentIndex<T>.Value; id 0 =
    // not registered.
    private ulong[] _ids = new ulong[Math.Max(16, ComponentIndex.Count)];
    private ComponentKind[] _kinds = new ComponentKind[Math.Max(16, ComponentIndex.Count)];

    // Decision 387: what a save holds of what's registered here, in registration order, and the event
    // kinds' lists, looked up only (D2).
    private readonly List<SavedLayout> _saved = [];
    private readonly List<(string Name, ulong Id)> _tags = [];
    private readonly List<(string Name, Relationship Relationship)> _relationships = [];
    private readonly Dictionary<ulong, string> _componentNames = []; // looked up only (D2)
    private readonly List<(string Name, ulong Id, ComponentKind Kind, bool IsWords)> _registered = [];
    private readonly Dictionary<ulong, ComponentKind> _kindOfId = []; // looked up only (D2)
    private readonly Dictionary<ulong, Type> _typeOfId = []; // looked up only (D2)
    private readonly Dictionary<Type, SavedLayout> _savedEvents = [];
    private readonly Dictionary<Type, SavedLayout> _savedTables = []; // decision 449: a table's row, looked up only (D2)
    private readonly Dictionary<string, (Type Type, SavedLayout Layout)> _savedTableNames = new(StringComparer.Ordinal); // looked up only (D2)
    private readonly Dictionary<Type, SavedLayout> _savedCommands = []; // decision 414: a command kind's, looked up only (D2)
    private readonly Dictionary<string, (Type Type, SavedLayout Layout)> _savedCommandNames = new(
        StringComparer.Ordinal
    ); // looked up only (D2)

    // The components of words (decision 203): each name's id, each id's size in words; looked up only (D2).
    private readonly Dictionary<string, ulong> _wordNames = new(StringComparer.Ordinal);
    private readonly Dictionary<ulong, int> _wordSizes = [];
    private readonly List<(string Name, WordsComponent Component)> _wordsInOrder = [];

    /// <param name="maxLoops">
    /// How many query loops may run at once, nested, from 1 to 256. Their memory is reserved now,
    /// so looping never allocates; one loop too many throws.
    /// </param>
    /// <param name="maxPendingDeletes">
    /// How many deletes may wait for the running loops to end, from 1 to 65536 (every unit that
    /// dies in a tick). Reserved now too; one more throws: delete after the loop.
    /// </param>
    internal World(int maxLoops = Native.DefaultLoops, int maxPendingDeletes = Native.DefaultPendingDeletes)
    {
        LoumNative.EnsureCompatible();
        Status.Check(Native.loum_ecs_world_new(maxLoops, maxPendingDeletes, out var handle), "Creating a world");
        _handle = handle;
        _maxLoops = maxLoops == 0 ? Native.DefaultLoops : maxLoops; // 0 is the native default
        _madeOnThread = Environment.CurrentManagedThreadId;
        MadeOnThisThread++;
        AliveOnThisThread++;
    }

    private readonly int _madeOnThread; // whose AliveOnThisThread it counts in

    /// <summary>How many worlds this thread has made: a test sees a load refused before anything is built make none.</summary>
    // S1: diagnostics, not sim state: a test reads it before and after a load (decision 383), the sim never does.
    [field: ThreadStatic]
    internal static long MadeOnThisThread { get; private set; }

    /// <summary>
    /// How many worlds this thread made that are still alive, as freed on this thread: a test sees a load refused partway
    /// free what it built. One a finalizer frees, as one nobody disposed is, stays counted here.
    /// </summary>
    // S1: as above.
    [field: ThreadStatic]
    internal static long AliveOnThisThread { get; private set; }

    /// <summary>How many more query loops may start now: a pass gathering several queries' chunks groups them by it (decision 189).</summary>
    internal int FreeLoops => _maxLoops - _runningLoops;

    /// <summary>The native world, for the binding's calls. Throws once the world is disposed.</summary>
    internal ulong Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(_handle == 0, this);
            return _handle;
        }
    }

    /// <summary>True once the world is freed.</summary>
    public bool IsDisposed => _handle == 0;

    /// <summary>
    /// Registers <typeparamref name="T"/> in this world as <paramref name="kind"/> (decision 42):
    /// shared kinds live on prefabs and are read from them, the others are copied into each
    /// instance at spawn, and a tag has no data. Games register through their generated
    /// <c>LoumComponents.Register</c>, which calls <see cref="ComponentRegistration"/>.
    /// </summary>
    internal void Register<T>(ComponentKind kind, bool savedTag = true)
        where T : unmanaged
    {
        if (_componentsSealed)
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name}: a sim's components are registered once, before its systems are made."
            );
        }

        var index = ComponentIndex<T>.Value;
        if (index >= _ids.Length)
        {
            var length = Math.Max(index + 1, _ids.Length * 2);
            Array.Resize(ref _ids, length);
            Array.Resize(ref _kinds, length);
        }
        if (_ids[index] != 0)
            throw new InvalidOperationException($"{typeof(T).Name} is already registered in this world.");

        var tag = kind == ComponentKind.Tag;
        var shared = kind is ComponentKind.SharedFixed or ComponentKind.SharedState;
        Status.Check(
            Native.ComponentNew(
                Handle,
                NameBytes(NameOf(typeof(T))),
                tag ? 0 : Unsafe.SizeOf<T>(),
                tag ? 0 : AlignmentOf<T>(),
                shared ? Native.InstantiateInherit : Native.InstantiateOverride,
                out var id
            ),
            "Registering",
            typeof(T)
        );
        if (kind == ComponentKind.Sparse)
            Status.Check(Native.loum_ecs_component_sparse(Handle, id), "Making sparse", typeof(T)); // decision 259
        _ids[index] = id;
        _kinds[index] = kind;
        var name = SavedLayout.NameOf(typeof(T));
        _componentNames.Add(id, name);
        _registered.Add((name, id, kind, false));
        _kindOfId.Add(id, kind);
        _typeOfId.Add(id, typeof(T));
        if (tag && savedTag) // decision 511: a trait's tag is derived from its bit, a bits tag saved as its bit
            _tags.Add((name, id));
    }

    /// <summary>Every component registered here, a tag and a component of words among them, as registered.</summary>
    internal IReadOnlyList<(string Name, ulong Id, ComponentKind Kind, bool IsWords)> Registered => _registered;

    /// <summary>The kind the component <paramref name="id"/> was registered as, null for an id no registration made.</summary>
    internal ComponentKind? KindOfId(ulong id) => _kindOfId.TryGetValue(id, out var kind) ? kind : null;

    /// <summary>The struct the component <paramref name="id"/> was registered from, null for a component of words or an id no registration made: a test reads its fields.</summary>
    internal Type? TypeOfId(ulong id) => _typeOfId.GetValueOrDefault(id);

    /// <summary>Every tag, by its name in a save (decision 392), as registered.</summary>
    internal IReadOnlyList<(string Name, ulong Id)> Tags => _tags;

    /// <summary>Every relationship, by the name it was made with (decision 392), as made.</summary>
    internal IReadOnlyList<(string Name, Relationship Relationship)> Relationships => _relationships;

    /// <summary>A component's name in a save, a tag's or a component of words' too; null for an id no registration made.</summary>
    internal string? ComponentName(ulong id) => _componentNames.GetValueOrDefault(id);

    /// <summary>What <paramref name="entity"/> itself holds, as <c>loum_ecs_entity_type</c> says: never a tick's work.</summary>
    /// <exception cref="LoumNativeException">The entity is dead.</exception>
    internal (ulong First, ulong Second, int Size)[] TypeOf(Entity entity)
    {
        Status.Check(Native.EntityType(Handle, entity.Id, [], [], [], out var count), "Reading an entity's type");
        var firsts = new ulong[count];
        var seconds = new ulong[count];
        var sizes = new int[count];
        Status.Check(Native.EntityType(Handle, entity.Id, firsts, seconds, sizes, out _), "Reading an entity's type");
        var type = new (ulong, ulong, int)[count];
        for (var i = 0; i < count; i++)
            type[i] = (firsts[i], seconds[i], sizes[i]);
        return type;
    }

    /// <summary>
    /// Reads <typeparamref name="T"/> off <paramref name="entity"/> in one native call: true and its value when
    /// it holds one; false when it doesn't, <paramref name="dead"/> saying whether that's because it's dead, and
    /// not an id that was never an entity of ours, or one of Flecs' own. What a save's cells ask of every entity
    /// they name.
    /// </summary>
    internal bool TryLookup<T>(Entity entity, out T value, out bool dead)
        where T : unmanaged
    {
        value = default;
        var status = Native.Get(Handle, entity.Id, Id<T>(), MemoryMarshal.AsBytes(new Span<T>(ref value)));
        dead = false;
        if (status == LoumStatus.DeadEntity)
            Status.Check(Native.loum_ecs_is_gone(Handle, entity.Id, out dead), "Asking if an entity is gone");
        if (status is LoumStatus.NotFound or LoumStatus.DeadEntity)
            return false;
        Status.Check(status, "Reading a component", typeof(T));
        return true;
    }

    /// <summary>Copies the value of component <paramref name="first"/>, or of its pair with <paramref name="second"/>, as bytes: owned, or inherited from a prefab.</summary>
    /// <exception cref="LoumNativeException">The entity is dead, or holds none, or <paramref name="value"/> isn't its size.</exception>
    internal void GetBytes(Entity entity, ulong first, ulong second, Span<byte> value)
    {
        var id = first;
        if (second != 0)
            Status.Check(Native.loum_ecs_pair(Handle, first, second, out id), "Pairing a component");
        Status.Check(Native.Get(Handle, entity.Id, id, value), "Reading a component's bytes");
    }

    /// <summary>As <see cref="GetBytes"/>, false when the entity holds none, owned or inherited: what a test reads of what a unit may inherit.</summary>
    /// <exception cref="LoumNativeException">The entity is dead, or <paramref name="value"/> isn't the component's size.</exception>
    internal bool TryGetBytes(Entity entity, ulong first, ulong second, Span<byte> value)
    {
        var status = Native.Get(Handle, entity.Id, PairOf(first, second), value);
        if (status == LoumStatus.NotFound)
            return false;
        Status.Check(status, "Reading a component's bytes");
        return true;
    }

    /// <summary>
    /// Sets the value of component <paramref name="first"/>, or of its pair with <paramref name="second"/>, from its
    /// bytes, adding it when the entity has none: what a load writes by a save's list (decision 383).
    /// </summary>
    /// <exception cref="LoumNativeException">The entity is dead, or <paramref name="value"/> isn't the component's size.</exception>
    internal void SetBytes(Entity entity, ulong first, ulong second, ReadOnlySpan<byte> value) =>
        Status.Check(Native.Set(Handle, entity.Id, PairOf(first, second), value), "Setting a component's bytes");

    /// <summary>Adds the tag, or the pair, <paramref name="id"/> to <paramref name="entity"/>: what a load gives a row its save's group says.</summary>
    /// <exception cref="LoumNativeException">The entity is dead, or the native side refuses the id.</exception>
    internal void AddId(Entity entity, ulong id) =>
        Status.Check(Native.loum_ecs_add(Handle, entity.Id, id), "Adding an id");

    /// <summary>Removes the component, tag or pair <paramref name="id"/> from <paramref name="entity"/>: what a load takes off a row its save's group doesn't hold.</summary>
    /// <exception cref="LoumNativeException">The entity is dead, or the native side refuses the id.</exception>
    internal void RemoveId(Entity entity, ulong id) =>
        Status.Check(Native.loum_ecs_remove(Handle, entity.Id, id), "Removing an id");

    /// <summary>The id of <paramref name="first"/>, or of its pair with <paramref name="second"/> when that isn't 0.</summary>
    internal ulong PairOf(ulong first, ulong second)
    {
        if (second == 0)
            return first;
        Status.Check(Native.loum_ecs_pair(Handle, first, second, out var id), "Pairing a component");
        return id;
    }

    /// <summary>
    /// Gives back what every spawn counted (<see cref="Spawned"/>) as a save says it was (decision 386): a load spawns
    /// its units again, and the passes watching the count must not see them as new.
    /// </summary>
    internal void RestoreSpawned(long spawned) => Spawned = spawned;

    /// <summary>
    /// Every holder of the sparse component <paramref name="component"/>, or of its pair with
    /// <paramref name="target"/>: each one, its value in <c>Values</c> at <paramref name="size"/> bytes a
    /// row, in no promised order. Never a tick's work.
    /// </summary>
    /// <exception cref="OverflowException">Its values are past 2 GB, more than one array holds: splitting them is the load's work (s4).</exception>
    internal (ulong[] Holders, byte[] Values) SparseHolders(ulong component, Entity target, int size)
    {
        var id = component;
        if (!target.IsNone)
            Status.Check(Native.loum_ecs_pair(Handle, component, target.Id, out id), "Pairing a component");
        Status.Check(Native.SparseHolders(Handle, id, [], [], size, out var count), "Listing a sparse id's holders");
        var holders = new ulong[count];
        var values = new byte[checked(count * size)];
        Status.Check(Native.SparseHolders(Handle, id, holders, values, size, out _), "Listing a sparse id's holders");
        return (holders, values);
    }

    /// <summary>The id of the sparse component <paramref name="component"/>, or of its pair with <paramref name="target"/>, to ask <see cref="SparseHolders(ulong, int, Span{ulong}, Span{byte})"/> of.</summary>
    internal ulong SparseId(ulong component, Entity target)
    {
        var id = component;
        if (!target.IsNone)
            Status.Check(Native.loum_ecs_pair(Handle, component, target.Id, out id), "Pairing a component");
        return id;
    }

    /// <summary>
    /// Every holder of the sparse id <paramref name="id"/> that fits <paramref name="holders"/>, and its value at
    /// <paramref name="size"/> bytes a row, <paramref name="values"/> being that many times as long: how many there
    /// are, which past what fits means asking again with more room. Never a tick's work.
    /// </summary>
    internal int SparseHolders(ulong id, int size, Span<ulong> holders, Span<byte> values)
    {
        Status.Check(
            Native.SparseHolders(Handle, id, holders, values, size, out var count),
            "Listing a sparse id's holders"
        );
        return count;
    }

    /// <summary>
    /// Whatever to ask <see cref="SparseHolders(ulong, Entity, int)"/> of for the sparse component
    /// <paramref name="component"/>, in no promised order: the id alive at each index a pair's target was at, by any
    /// route, since Flecs' own walk over a component's pairs stops at the first with no holders left, which outlives
    /// its last one. So every pair's target is here, and something that took a dead one's index may be, with no holder.
    /// Never a tick's work.
    /// </summary>
    internal Entity[] SparseTargets(ulong component)
    {
        Status.Check(
            Native.SparseTargets(Handle, component, [], out var count),
            "Listing a sparse component's targets"
        );
        var targets = new ulong[count];
        Status.Check(Native.SparseTargets(Handle, component, targets, out _), "Listing a sparse component's targets");
        return Array.ConvertAll(targets, static target => new Entity(target));
    }

    /// <summary>Notes a target of the sparse component <typeparamref name="T"/> ahead of its first pair, so that pair takes no memory of ours in a tick.</summary>
    internal void NoteSparseTarget<T>(Entity target)
        where T : unmanaged =>
        Status.Check(Native.loum_ecs_sparse_target_note(Handle, Id<T>(), target.Id), "Noting a sparse target");

    /// <summary>Every typed component a save holds (decision 387), as its assembly's generated code registered it.</summary>
    internal IReadOnlyList<SavedLayout> Saved => _saved;

    /// <summary>Notes the field list of a component just registered.</summary>
    internal void AddSaved(SavedLayout layout) => _saved.Add(layout);

    /// <summary>Notes the field list of an event kind (decision 392).</summary>
    /// <exception cref="InvalidOperationException">It's noted already.</exception>
    internal void AddSavedEvent(Type type, SavedLayout layout)
    {
        if (!_savedEvents.TryAdd(type, layout))
            throw new InvalidOperationException($"{layout.Name}'s field list is noted already: once a world.");
    }

    /// <summary>The field list of event kind <paramref name="type"/>, null when no generated code noted one.</summary>
    internal SavedLayout? SavedEventOf(Type type) => _savedEvents.GetValueOrDefault(type);

    /// <summary>Notes the field list of a saved table's row (decision 449).</summary>
    /// <exception cref="InvalidOperationException">It's noted already.</exception>
    internal void AddSavedTable(Type type, SavedLayout layout)
    {
        if (_savedTableNames.TryGetValue(layout.Name, out var other))
        {
            throw new InvalidOperationException(
                $"{type.FullName} and {other.Type.FullName} are both saved as {layout.Name}: a table's row is named once in a save."
            );
        }
        if (!_savedTables.TryAdd(type, layout))
            throw new InvalidOperationException($"{layout.Name}'s field list is noted already: once a world.");
        _savedTableNames.Add(layout.Name, (type, layout));
    }

    /// <summary>
    /// Notes the field list of a command kind (decision 414, #304), by which the command log writes it; a kind noted
    /// already under the same name, its handlers in two assemblies, is left as it is.
    /// </summary>
    /// <exception cref="InvalidOperationException">Another kind is noted by its name, or it's noted by another name.</exception>
    internal void AddSavedCommand(Type type, SavedLayout layout)
    {
        if (_savedCommands.TryGetValue(type, out var noted))
        {
            if (noted.Name == layout.Name)
                return;
            throw new InvalidOperationException(
                $"{type.FullName} is noted as the command {noted.Name} and as {layout.Name}: a command kind has one name."
            );
        }
        if (_savedCommandNames.TryGetValue(layout.Name, out var other))
        {
            throw new InvalidOperationException(
                $"{type.FullName} and {other.Type.FullName} are both the command {layout.Name}: a command log names each kind once. Rename one with [ConsoleName]."
            );
        }
        _savedCommands.Add(type, layout);
        _savedCommandNames.Add(layout.Name, (type, layout));
    }

    /// <summary>The field list of the command kind <paramref name="type"/>, null when no generated code noted one.</summary>
    internal SavedLayout? SavedCommandOf(Type type) => _savedCommands.GetValueOrDefault(type);

    /// <summary>The field list of the command kind named <paramref name="name"/> (decision 414), null when none is noted.</summary>
    internal SavedLayout? SavedCommandNamed(string name) =>
        _savedCommandNames.TryGetValue(name, out var noted) ? noted.Layout : null;

    /// <summary>The field list of the table row <paramref name="type"/>, null when no generated code noted one.</summary>
    internal SavedLayout? SavedTableOf(Type type) => _savedTables.GetValueOrDefault(type);

    /// <summary>The field list of the table row saved as <paramref name="name"/> (decision 449), null when none is noted.</summary>
    internal SavedLayout? SavedTableNamed(string name) =>
        _savedTableNames.TryGetValue(name, out var noted) ? noted.Layout : null;

    /// <summary>The kind <typeparamref name="T"/> was registered as; throws if it never was.</summary>
    internal ComponentKind KindOf<T>()
        where T : unmanaged
    {
        Id<T>(); // throws for an unregistered type
        return _kinds[ComponentIndex<T>.Value];
    }

    /// <summary>This world's id for <typeparamref name="T"/>; throws if it was never registered.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ulong Id<T>()
        where T : unmanaged
    {
        var index = ComponentIndex<T>.Value;
        var id = index < _ids.Length ? _ids[index] : 0;
        if (id == 0)
            NotRegistered<T>();
        return id;
    }

    internal Entity CreateEntity()
    {
        Status.Check(Native.loum_ecs_entity_new(Handle, out var entity), "Creating an entity");
        return new Entity(entity);
    }

    /// <summary>
    /// An entity named <paramref name="name"/>, a "::" path kept in dev builds only, for the
    /// Explorer (decision 361); anonymous in release builds, as every name is, and when another
    /// entity has the name already: a name is for debugging, so it never fails a dev build where
    /// a release build runs.
    /// </summary>
    /// <exception cref="ArgumentException">The name isn't a "::" path, or "" for none.</exception>
    internal Entity CreateEntity(string name)
    {
        CheckName(name, "an entity's");
        var bytes = NameBytes(name);
        if (bytes.Length == 0)
            return CreateEntity();
        var status = Native.EntityNewNamed(Handle, bytes, out var entity);
        if (status == LoumStatus.AlreadyExists)
            return CreateEntity();
        Status.Check(status, $"Creating entity {name}");
        return new Entity(entity);
    }

    /// <summary>
    /// A prefab: a template that queries skip and <see cref="Spawn(Entity)"/> copies. <paramref name="base"/>
    /// is the prefab it inherits from (its <c>is</c>), or <see cref="Entity.None"/>. The name is a
    /// "::" path, kept in dev builds only.
    /// </summary>
    /// <exception cref="ArgumentException">The name isn't a "::" path, or "" for none.</exception>
    /// <exception cref="LoumNativeException">
    /// <paramref name="base"/> has <see cref="Native.MaxChain"/> bases above it already.
    /// </exception>
    internal Entity CreatePrefab(string name, Entity @base = default)
    {
        CheckName(name, "a prefab's");
        var status = Native.PrefabNew(Handle, NameBytes(name), @base.Id, out var prefab);
        if (status == LoumStatus.BadArgument)
        {
            throw new LoumNativeException(
                $"Creating prefab {name}: its base has {Native.MaxChain} bases above it already (decision 255): "
                    + "derive from a prefab higher up."
            );
        }
        Status.Check(status, $"Creating prefab {name}");
        return new Entity(prefab);
    }

    /// <summary>
    /// A relationship (decision 255): its pairs are read up by a query's term and grouped by. The
    /// name is a "::" path, kept in dev builds only; <paramref name="traits"/> are its Flecs traits
    /// (decision 269), none by default.
    /// </summary>
    /// <exception cref="ArgumentException">The name isn't a "::" path, or "" for none; or a trait isn't one of <see cref="RelationshipTraits"/>.</exception>
    internal Relationship CreateRelationship(string name, RelationshipTraits traits = RelationshipTraits.None)
    {
        CheckName(name, "a relationship's");
        // Here, not only by Flecs: names are dropped in release builds, where a repeated one would pass, and a save
        // knows each by its name.
        if (name.Length > 0 && _relationships.AsValueEnumerable().Any(r => r.Name == name))
        {
            throw new InvalidOperationException(
                $"{name} is a relationship of this world already: give each its own name."
            );
        }
        if ((traits & ~RelationshipTraits.Exclusive) != 0)
        {
            throw new ArgumentException(
                $"{traits} holds a trait Loum doesn't know: give RelationshipTraits.None or Exclusive (decision 269).",
                nameof(traits)
            );
        }
        Status.Check(
            Native.RelationshipNew(Handle, NameBytes(name), (int)traits, out var relationship),
            $"Creating relationship {name}"
        );
        var made = new Relationship(new Entity(relationship));
        _relationships.Add((name, made));
        return made;
    }

    /// <summary>The pair (<paramref name="relationship"/>, <paramref name="target"/>)'s id.</summary>
    internal ulong Pair(Relationship relationship, Entity target)
    {
        Status.Check(
            Native.loum_ecs_pair(Handle, relationship.Entity.Id, target.Id, out var pair),
            "Pairing a relationship"
        );
        return pair;
    }

    /// <summary>
    /// Adds the pair (<paramref name="relationship"/>, <paramref name="target"/>) to <paramref name="entity"/>:
    /// on a prefab before it spawns, each instance gets its own copy. An exclusive relationship's
    /// replaces the pair the entity had (decision 266).
    /// </summary>
    /// <exception cref="LoumNativeException">
    /// The pair would loop back to <paramref name="entity"/>, or make a chain longer than
    /// <see cref="Native.MaxChain"/> links; or <paramref name="entity"/> is a query's, or a prefab
    /// that has spawned; or a loop is running.
    /// </exception>
    internal void Add(Entity entity, Relationship relationship, Entity target)
    {
        var status = Native.loum_ecs_add(Handle, entity.Id, Pair(relationship, target));
        if (status == LoumStatus.BadArgument)
        {
            throw new LoumNativeException(
                "Adding a relationship's pair: it would loop back to the entity, or make a chain longer than "
                    + $"{Native.MaxChain} links, prefabs' bases counted (decision 255); or the entity is a query's."
            );
        }
        Status.Check(status, "Adding a relationship's pair");
    }

    /// <summary>Whether <paramref name="entity"/> has the pair (<paramref name="relationship"/>, <paramref name="target"/>).</summary>
    internal bool Has(Entity entity, Relationship relationship, Entity target)
    {
        Status.Check(
            Native.loum_ecs_has(Handle, entity.Id, Pair(relationship, target), out var has),
            "Checking a relationship's pair"
        );
        return has;
    }

    /// <summary>
    /// Spawns one instance of <paramref name="prefab"/> per element of <paramref name="into"/>, in one
    /// native call. Each instance gets its own copy of the chain's per-entity components and reads
    /// the shared ones from the prefabs.
    /// </summary>
    internal void Spawn(Entity prefab, Span<Entity> into)
    {
        if (into.IsEmpty)
            return;
        Status.Check(Native.Spawn(Handle, prefab.Id, into), "Spawning"); // an Entity is exactly its ulong id
        Spawned += into.Length;
    }

    /// <summary>
    /// How many instances every spawn so far made: the stats system recomputes when it moves, so
    /// no spawner has to tell it (decision 146).
    /// </summary>
    internal long Spawned { get; private set; }

    /// <summary>
    /// Spawns as <see cref="Spawn(Entity, Span{Entity})"/> does, each instance also getting its own
    /// value of <typeparamref name="T"/>, the one at its place in <paramref name="values"/>, set as
    /// it's made: no instance moves to another table afterwards (decision 140).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="values"/> doesn't hold one value per instance.</exception>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't a registered per-unit component with data.</exception>
    internal void Spawn<T>(Entity prefab, Span<Entity> into, ReadOnlySpan<T> values)
        where T : unmanaged
    {
        CheckSpawnValues(into, values);
        if (into.IsEmpty)
            return;
        Status.Check(
            Native.Spawn(Handle, prefab.Id, into, Id<T>(), Unsafe.SizeOf<T>(), MemoryMarshal.AsBytes(values)),
            "Spawning with",
            typeof(T)
        );
        Spawned += into.Length;
    }

    /// <summary>
    /// Spawns as <see cref="Spawn{T}(Entity, Span{Entity}, ReadOnlySpan{T})"/> does, each instance made in its final
    /// table at once (#94): without the ids of <paramref name="removes"/>, each one an instance holds, and with those of
    /// <paramref name="adds"/>, tags, pairs (<see cref="PairOf"/>) or per-unit columns, each one it doesn't, an added
    /// column's value zeros. The table and the columns' values a spawn then <see cref="RemoveId"/>, <see cref="AddId"/>
    /// or a set of zeros on every instance give, without moving one: a load builds a group of units changed in play so.
    /// Not the rest of a spawn: Flecs' instantiate doesn't run, so a sparse value the chain's prefabs hold isn't copied
    /// to an instance (a load writes every sparse value from its file anyway) and no OnSet is forwarded (Loum sets no
    /// hook or observer); a prefab with children, which none of ours has, is refused.
    /// </summary>
    /// <returns>
    /// False, nothing spawned, for a shape the native side refuses: an id to remove an instance doesn't hold, one to add
    /// it holds, or that's shared, sparse or not a component, tag or relationship, a pair making too long a chain, a
    /// prefab with children. A load then spawns that group as a plain spawn and moves it, which refuses it if it must.
    /// The native side refuses a bad count or column with the same status: the values were checked here first.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="values"/> doesn't hold one value per instance.</exception>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't a registered per-unit component with data.</exception>
    /// <exception cref="LoumNativeException">Refused for another reason than its shape (not a prefab, an unknown id, during a loop).</exception>
    internal bool TrySpawnShaped<T>(
        Entity prefab,
        Span<Entity> into,
        ReadOnlySpan<T> values,
        ReadOnlySpan<ulong> removes,
        ReadOnlySpan<ulong> adds
    )
        where T : unmanaged
    {
        CheckSpawnValues(into, values);
        if (into.IsEmpty)
            return true;
        var status = Native.SpawnShaped(
            Handle,
            prefab.Id,
            into,
            Id<T>(),
            Unsafe.SizeOf<T>(),
            MemoryMarshal.AsBytes(values),
            removes,
            adds
        );
        if (status == LoumStatus.BadArgument)
            return false;
        Status.Check(status, "Spawning shaped with", typeof(T));
        Spawned += into.Length;
        return true;
    }

    // One value of a per-unit component an instance: what a spawn with values takes.
    private void CheckSpawnValues<T>(ReadOnlySpan<Entity> into, ReadOnlySpan<T> values)
        where T : unmanaged
    {
        if (values.Length != into.Length)
        {
            throw new ArgumentException(
                $"{into.Length} instances need {into.Length} values of {typeof(T).Name}, not {values.Length}: give one per instance.",
                nameof(values)
            );
        }
        if (KindOf<T>() is not (ComponentKind.State or ComponentKind.Derived or ComponentKind.Fixed))
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} isn't a [State], a [Derived] or a [Fixed]: a spawn gives each instance its own value, which a shared component or a tag doesn't have. Spawn with a per-unit component; set a shared value on the prefab."
            );
        }
    }

    internal Entity Spawn(Entity prefab)
    {
        Entity entity = default;
        Spawn(prefab, new Span<Entity>(ref entity));
        return entity;
    }

    /// <summary>Starts a query of this world; see <see cref="QueryBuilder"/>.</summary>
    /// <exception cref="InvalidOperationException">A watcher of the world's Sim is made or watches (decision 417).</exception>
    internal QueryBuilder Query()
    {
        RefuseWhileWatching(); // decision 417: a watcher's queries are its view's, Loum's own code included
        return new(this);
    }

    internal void Delete(Entity entity) =>
        Status.Check(Native.loum_ecs_entity_delete(Handle, entity.Id), "Deleting an entity");

    /// <summary>
    /// Whether <paramref name="entity"/> is alive (decision 410): what a game asks of a reference it keeps in a field,
    /// as a wolf's <c>Mate</c>, which nothing clears when its target dies, so <c>IsNone</c> stays false on purpose.
    /// <see cref="Entity.None"/> isn't alive. A handle reads as dead until its id's generation comes round again,
    /// after 65,536 reuses of that id (decision 400). One native call.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    public bool IsAlive(Entity entity)
    {
        Status.Check(Native.loum_ecs_is_alive(Handle, entity.Id, out var alive), "Checking an entity");
        return alive;
    }

    /// <summary>
    /// Marks the time a watcher is made or watches (decision 417, #90): from <paramref name="on"/> until it's turned
    /// off, a query of the whole world neither builds, loops nor is freed, since only a watcher runs then, and a
    /// watcher sees a <see cref="WorldView"/>. What it catches is a <see cref="World"/>, or a query built from one, that a system's
    /// factory took and handed to a watcher on purpose (CSharpRules D3).
    /// </summary>
    internal void Watching(bool on) => _watching = on;

    /// <summary>Refuses building, looping over or freeing a query of the whole world while a watcher runs (<see cref="Watching"/>).</summary>
    /// <exception cref="InvalidOperationException">A watcher is made or watches.</exception>
    internal void RefuseWhileWatching()
    {
        if (_watching)
        {
            throw new InvalidOperationException(
                "A watcher sees the world through its WorldView (decision 417): a World, or a query built from one, taken "
                    + "from a system's setup and handed to a watcher can't build, loop or be freed while it runs. Build the "
                    + "watcher's queries from its WatchSetup.View."
            );
        }
    }

    /// <summary>
    /// The id of the pair (<typeparamref name="T"/>, <paramref name="target"/>), such as
    /// (NeedValue, hunger). Built natively and checked; systems build theirs once and keep them.
    /// </summary>
    internal ulong Pair<T>(Entity target)
        where T : unmanaged
    {
        Status.Check(Native.loum_ecs_pair(Handle, Id<T>(), target.Id, out var pair), "Pairing", typeof(T));
        return pair;
    }

    internal void Set<T>(Entity entity, in T value)
        where T : unmanaged => SetId(entity, Id<T>(), value);

    internal void Set<T>(Entity entity, Entity target, in T value)
        where T : unmanaged => SetId(entity, Pair<T>(target), value);

    /// <summary>Adds the tag <typeparamref name="T"/> (a <see cref="TagAttribute"/> struct: no data).</summary>
    internal void Add<T>(Entity entity)
        where T : unmanaged
    {
        if (KindOf<T>() != ComponentKind.Tag)
            throw new InvalidOperationException($"{typeof(T).Name} holds data: set it with its value.");
        Status.Check(Native.loum_ecs_add(Handle, entity.Id, Id<T>()), "Adding", typeof(T));
    }

    /// <summary>
    /// Changes a <see cref="SharedStateAttribute"/> value on <paramref name="prefab"/>: every unit of
    /// the prefab, and of the prefabs below it, sees it at once. The only way to write a shared
    /// value: never from a query, where one prefab value would be rewritten per unit.
    /// </summary>
    internal void SetShared<T>(Entity prefab, in T value)
        where T : unmanaged
    {
        if (KindOf<T>() != ComponentKind.SharedState)
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} isn't [SharedState]: only a shared state changes during play (decision 42)."
            );
        }

        SetId(prefab, Id<T>(), value);
    }

    /// <summary>The value on the entity, owned or inherited from its prefab; throws if it has none.</summary>
    internal T Get<T>(Entity entity)
        where T : unmanaged => GetId<T>(entity, Id<T>());

    internal T Get<T>(Entity entity, Entity target)
        where T : unmanaged => GetId<T>(entity, Pair<T>(target));

    /// <summary>The value paired with <paramref name="target"/> on the entity, when it has one: one native call where <c>Has</c> then <c>Get</c> are two.</summary>
    internal bool TryGet<T>(Entity entity, Entity target, out T value)
        where T : unmanaged
    {
        var status = ReadId(entity, Pair<T>(target), out value);
        if (status == LoumStatus.NotFound)
            return false;
        Status.Check(status, "Getting", typeof(T));
        return true;
    }

    /// <summary>The stat (decision 150) paired with <paramref name="target"/> on the entity, copied; throws if it has none.</summary>
    internal Bounded GetStat(Entity entity, Entity target)
    {
        var (value, min, max) = (
            Get<StatValue>(entity, target).Value,
            Get<StatMin>(entity, target).Value,
            Get<StatMax>(entity, target).Value
        );
        var read = Bounded.Read(
            value,
            Get<StatFlat>(entity, target).Value,
            Get<StatPercent>(entity, target).Value,
            min,
            max
        );
        return new(read, min, max, value);
    }

    internal bool Has<T>(Entity entity)
        where T : unmanaged => HasId<T>(entity, Id<T>());

    internal bool Has<T>(Entity entity, Entity target)
        where T : unmanaged => HasId<T>(entity, Pair<T>(target));

    internal void Remove<T>(Entity entity)
        where T : unmanaged => RemoveId<T>(entity, Id<T>());

    internal void Remove<T>(Entity entity, Entity target)
        where T : unmanaged => RemoveId<T>(entity, Pair<T>(target));

    /// <summary>
    /// Registers a component of <paramref name="words"/> 64-bit words, its size known only at
    /// load (decision 203): <paramref name="name"/> for debugging, <paramref name="kind"/> as
    /// <see cref="Register{T}"/>'s, never a tag.
    /// </summary>
    internal WordsComponent RegisterWords(string name, int words, ComponentKind kind)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentOutOfRangeException.ThrowIfLessThan(words, 1);
        if (kind == ComponentKind.Tag)
            throw new ArgumentException("A component of words holds data: not a tag.", nameof(kind));
        // Checked here, not only by Flecs: names are dropped in release builds, where a bad or
        // repeated one would pass silently.
        if (!IsPlainName(name))
        {
            throw new ArgumentException(
                $"`{name}` isn't a component's name: `::`-separated segments of letters, digits, `_` and `-`.",
                nameof(name)
            );
        }
        if (_componentsSealed)
        {
            throw new InvalidOperationException(
                $"{name}: a sim's components are registered once, before its systems are made."
            );
        }
        if (_wordNames.ContainsKey(name))
            throw new InvalidOperationException($"{name} is already registered in this world.");
        var shared = kind is ComponentKind.SharedFixed or ComponentKind.SharedState;
        var component = new WordsComponent(0, words, kind);
        Status.Check(
            Native.ComponentNew(
                Handle,
                NameBytes(name),
                component.Bytes,
                sizeof(ulong),
                shared ? Native.InstantiateInherit : Native.InstantiateOverride,
                out var id
            ),
            $"Registering {name}"
        );
        component = new WordsComponent(id, words, kind);
        _componentNames.Add(id, name);
        _registered.Add((name, id, kind, true));
        _kindOfId.Add(id, kind);
        _wordNames.Add(name, id);
        _wordSizes.Add(id, words);
        _wordsInOrder.Add((name, component));
        return component;
    }

    /// <summary>Every component of words registered, in that order, with what a save calls it: its name, in every build, Flecs' being a dev build's.</summary>
    internal IReadOnlyList<(string Name, WordsComponent Component)> WordsRegistered => _wordsInOrder;

    /// <summary>What <paramref name="component"/> was registered as: its name in a save.</summary>
    /// <exception cref="ArgumentException">It isn't this world's.</exception>
    internal string NameOf(WordsComponent component)
    {
        foreach (var (name, registered) in _wordsInOrder)
        {
            if (registered.Id == component.Id)
                return name;
        }
        throw new ArgumentException(
            "That component of words isn't this world's: take it from RegisterWords.",
            nameof(component)
        );
    }

    /// <summary>
    /// Throws unless <paramref name="component"/> was registered in this world with its size: a
    /// query reads as many words a row as it says, so it must be what Flecs holds.
    /// </summary>
    internal void CheckWords(WordsComponent component)
    {
        if (!_wordSizes.TryGetValue(component.Id, out var words) || words != component.Words)
        {
            throw new ArgumentException(
                "That component of words isn't this world's, as registered: take it from RegisterWords.",
                nameof(component)
            );
        }
    }

    // Checked here, not only by Flecs: names are dropped in release builds, where a bad one would
    // pass silently. "" is no name.
    private static void CheckName(string name, string whose)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length > 0 && !IsPlainName(name))
        {
            throw new ArgumentException(
                $"`{name}` isn't {whose} name: `::`-separated segments of ASCII letters, digits, `_` and `-`, "
                    + "none empty, `_` or `this`; or \"\" for none.",
                nameof(name)
            );
        }
    }

    // The native side's rule for a name (is_plain_segment in loum_ecs.cpp), segment by segment.
    private static bool IsPlainName(string name) =>
        name.Split("::")
            .AsValueEnumerable()
            .All(static segment =>
                segment.Length > 0
                && segment is not ("_" or "this")
                && segment.AsValueEnumerable().All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')
            );

    /// <summary>Sets <paramref name="component"/> on <paramref name="entity"/> to <paramref name="value"/>, one word each.</summary>
    internal void SetWords(Entity entity, WordsComponent component, ReadOnlySpan<ulong> value)
    {
        if (value.Length != component.Words)
        {
            throw new ArgumentException(
                $"The component holds {component.Words} words, not {value.Length}.",
                nameof(value)
            );
        }
        Status.Check(Native.Set(Handle, entity.Id, component.Id, MemoryMarshal.AsBytes(value)), "Setting words");
    }

    /// <summary>Reads <paramref name="component"/> of <paramref name="entity"/>, owned or inherited, into <paramref name="value"/>.</summary>
    internal void GetWords(Entity entity, WordsComponent component, Span<ulong> value)
    {
        if (value.Length != component.Words)
        {
            throw new ArgumentException(
                $"The component holds {component.Words} words, not {value.Length}.",
                nameof(value)
            );
        }
        Status.Check(Native.Get(Handle, entity.Id, component.Id, MemoryMarshal.AsBytes(value)), "Getting words");
    }

    /// <summary>
    /// As <see cref="GetWords"/>, false when <paramref name="entity"/> holds none, owned or inherited: one native call
    /// where <see cref="HasWords"/> then <see cref="GetWords"/> make two, for the slot's changes of each unit.
    /// </summary>
    internal bool TryGetWords(Entity entity, WordsComponent component, Span<ulong> value)
    {
        if (value.Length != component.Words)
        {
            throw new ArgumentException(
                $"The component holds {component.Words} words, not {value.Length}.",
                nameof(value)
            );
        }
        var status = Native.Get(Handle, entity.Id, component.Id, MemoryMarshal.AsBytes(value));
        if (status == LoumStatus.NotFound)
            return false;
        Status.Check(status, "Getting words");
        return true;
    }

    /// <summary>True when <paramref name="entity"/> has <paramref name="component"/>, owned or inherited.</summary>
    internal bool HasWords(Entity entity, WordsComponent component)
    {
        Status.Check(Native.loum_ecs_has(Handle, entity.Id, component.Id, out var has), "Checking words");
        return has;
    }

    // `id` is T's component or a pair whose first is T; the native side checks the size against
    // it. A value crosses as its bytes, the span's length being T's size.
    private void SetId<T>(Entity entity, ulong id, in T value)
        where T : unmanaged =>
        Status.Check(
            Native.Set(Handle, entity.Id, id, MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value))),
            "Setting",
            typeof(T)
        );

    private T GetId<T>(Entity entity, ulong id)
        where T : unmanaged
    {
        Status.Check(ReadId<T>(entity, id, out var value), "Getting", typeof(T));
        return value;
    }

    private LoumStatus ReadId<T>(Entity entity, ulong id, out T value)
        where T : unmanaged
    {
        value = default;
        return Native.Get(Handle, entity.Id, id, MemoryMarshal.AsBytes(new Span<T>(ref value)));
    }

    private bool HasId<T>(Entity entity, ulong id)
        where T : unmanaged
    {
        Status.Check(Native.loum_ecs_has(Handle, entity.Id, id, out var has), "Checking", typeof(T));
        return has;
    }

    private void RemoveId<T>(Entity entity, ulong id)
        where T : unmanaged => Status.Check(Native.loum_ecs_remove(Handle, entity.Id, id), "Removing", typeof(T));

    /// <summary>Frees the world and everything in it. Refused for a Sim's world, and during one of its loops (decision 55).</summary>
    public void Dispose()
    {
        if (_ownedBySim)
        {
            throw new InvalidOperationException(
                "This world belongs to a Sim: dispose the Sim, which frees its world after its last tick."
            );
        }

        FreeAfterLoops();
        GC.SuppressFinalize(this);
    }

    /// <summary>Marks the world as a Sim's: its own Dispose is refused, the Sim calls <see cref="Release"/>.</summary>
    internal void OwnBySim() => _ownedBySim = true;

    /// <summary>No component is registered after this: the Sim's systems are being made.</summary>
    internal void SealComponents()
    {
        SealBitsTags(); // decision 511: the code tags held as bits get their word set now
        _componentsSealed = true;
    }

    /// <summary>Frees the world (World.Dispose's work, without the Sim check): for the Sim.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Usage",
        "CA1816",
        Justification = "Dispose's work, for the Sim, which calls it in place of Dispose."
    )]
    internal void Release()
    {
        FreeAfterLoops();
        GC.SuppressFinalize(this);
    }

    // Refused while a loop runs, so nothing is freed under a chunk (decision 55).
    private void FreeAfterLoops()
    {
        if (_runningLoops > 0)
        {
            throw new InvalidOperationException(
                "A World can't be disposed while one of its query loops runs: the loop's chunks point into the "
                    + "world's memory. Dispose it after the loop, and end a loop written by hand with its enumerator's "
                    + "Dispose, in a finally (decision 55)."
            );
        }

        _front?.Dispose(); // decision 362: its threads stop before the world they hand requests to goes
        _front = null;
        Free();
    }

    /// <summary>
    /// A world nobody disposed is still freed, but in debug builds it's reported: every world has
    /// an owner that should have disposed it.
    /// </summary>
    ~World()
    {
#if DEBUG
        // .NET finalizes an object whose constructor threw too: no handle, no world to report.
        if (_handle != 0)
            Console.Error.WriteLine("Loum: a World was never disposed. Dispose it (`using var world = ...`).");
#endif
        Free();
    }

    /// <summary>A query loop of this world started: Dispose waits for it (decision 55).</summary>
    internal void LoopStarted() => _runningLoops++;

    /// <summary>A query loop of this world ended.</summary>
    internal void LoopEnded() => _runningLoops--;

    private void Free()
    {
        if (_handle == 0)
            return;
        _ = Native.loum_ecs_world_free(_handle); // can only fail on a handle that's already gone
        _handle = 0;
        if (Environment.CurrentManagedThreadId == _madeOnThread)
            AliveOnThisThread--;
    }

    // A type's path as its Flecs name, `Messy::Game::NeedValue`, or none when Flecs' paths refuse
    // it (a letter outside ASCII, `Santé`): names exist in dev builds only and can't change
    // behaviour, so a name release would drop never fails a dev build (as SimContent.Name).
    private static string NameOf(Type type)
    {
        var path =
            type.FullName! // !: a registered component is a declared type, which has one
                .Replace(".", "::", StringComparison.Ordinal)
                .Replace("+", "::", StringComparison.Ordinal);
        return IsPlainName(path) ? path : "";
    }

    // Flecs names exist in dev builds only (Messy::Game::NeedValue); release entities are anonymous.
    private static byte[] NameBytes(string name)
    {
#if LOUM_NAMES
        return System.Text.Encoding.UTF8.GetBytes(name); // named in full: a using would be unused in release
#else
        return [];
#endif
    }

    private static int AlignmentOf<T>()
        where T : unmanaged => Unsafe.SizeOf<AlignmentProbe<T>>() - Unsafe.SizeOf<T>();

    [StructLayout(LayoutKind.Sequential)]
    private struct AlignmentProbe<T>
        where T : unmanaged
    {
        private readonly byte _first;
        private readonly T _value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void NotRegistered<T>() =>
        throw new InvalidOperationException($"{typeof(T).Name} isn't registered in this world.");
}
