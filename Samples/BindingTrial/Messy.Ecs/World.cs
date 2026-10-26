using System;
using System.Collections.Generic;

namespace Messy.Ecs
{
    /// <summary>
    /// A Flecs world. Components are C# unmanaged structs registered by size and alignment; ids,
    /// tags and pairs are plain ulongs. Single-threaded, like the sim.
    /// </summary>
    public sealed unsafe class World : IDisposable
    {
        private readonly Dictionary<Type, ulong> _components = new Dictionary<Type, ulong>();
        private IntPtr _world;

        public World()
        {
            _world = Native.messy_world_new();
            IsA = Native.messy_builtin(0);
            ChildOf = Native.messy_builtin(1);
            Wildcard = Native.messy_builtin(2);
            OnInstantiate = Native.messy_builtin(3);
            Inherit = Native.messy_builtin(4);
            OnDeleteTarget = Native.messy_builtin(5);
            Remove = Native.messy_builtin(6);
        }

        internal IntPtr Handle => _world;

        public ulong IsA { get; }
        public ulong ChildOf { get; }
        public ulong Wildcard { get; }
        public ulong OnInstantiate { get; }
        public ulong Inherit { get; }
        public ulong OnDeleteTarget { get; }
        public ulong Remove { get; }

        /// <summary>Registers T once (by its name) and returns its id; later calls return the same id.</summary>
        public ulong Component<T>() where T : unmanaged
        {
            if (_components.TryGetValue(typeof(T), out var id)) return id;
            var name = Native.Utf8(typeof(T).Name)!;
            fixed (byte* n = name) id = Native.messy_component(_world, n, sizeof(T), Alignment<T>());
            _components[typeof(T)] = id;
            return id;
        }

        /// <summary>A tag: a component without data.</summary>
        public ulong Tag<T>() where T : unmanaged
        {
            if (_components.TryGetValue(typeof(T), out var id)) return id;
            var name = Native.Utf8(typeof(T).Name)!;
            fixed (byte* n = name) id = Native.messy_component(_world, n, 0, 0);
            _components[typeof(T)] = id;
            return id;
        }

        public Entity Entity(string? name = null)
        {
            var bytes = Native.Utf8(name);
            fixed (byte* n = bytes) return new Entity(this, Native.messy_entity(_world, n));
        }

        public Entity Prefab(string name)
        {
            var bytes = Native.Utf8(name)!;
            fixed (byte* n = bytes) return new Entity(this, Native.messy_prefab(_world, n));
        }

        /// <summary>The entity with this name, or an entity with id 0.</summary>
        public Entity Lookup(string name)
        {
            var bytes = Native.Utf8(name)!;
            fixed (byte* n = bytes) return new Entity(this, Native.messy_lookup(_world, n));
        }

        public Entity Wrap(ulong id) => new Entity(this, id);

        public ulong Pair(ulong first, ulong second) => Native.messy_pair(first, second);

        public ulong Pair<TFirst>(ulong second) where TFirst : unmanaged => Native.messy_pair(Id<TFirst>(), second);

        /// <summary>The id of a registered component or tag.</summary>
        public ulong Id<T>() where T : unmanaged => _components[typeof(T)];

        public void DeferBegin() => Native.messy_defer_begin(_world);
        public void DeferEnd() => Native.messy_defer_end(_world);

        public Query Query(params ulong[] terms) => new Query(this, terms);

        public void Dispose()
        {
            if (_world == IntPtr.Zero) return;
            Native.messy_world_free(_world);
            _world = IntPtr.Zero;
        }

        private struct AlignOf<T> where T : unmanaged
        {
#pragma warning disable 649
            public byte Pad;
            public T Value;
#pragma warning restore 649
        }

        private static int Alignment<T>() where T : unmanaged
        {
            var probe = default(AlignOf<T>);
            return (int)((byte*)&probe.Value - &probe.Pad);
        }
    }
}
