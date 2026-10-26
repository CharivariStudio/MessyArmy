using System;
using System.Collections.Generic;

namespace Messy.Ecs
{
    /// <summary>
    /// A cached Flecs query over a fixed list of terms. Iterate it with foreach: one
    /// <see cref="Chunk"/> per table, disposed by the compiler even on break or exception.
    /// </summary>
    public sealed unsafe class Query : IDisposable
    {
        private readonly World _world;
        private IntPtr _query;

        internal Query(World world, ulong[] terms)
        {
            _world = world;
            fixed (ulong* t = terms) _query = Native.messy_query_new(world.Handle, t, terms.Length);
        }

        public int Count() => Native.messy_query_count(_query);

        public Enumerator GetEnumerator() => new Enumerator(_world, Native.messy_query_iter(_world.Handle, _query));

        /// <summary>Every matched entity, in the query's own order.</summary>
        public List<Entity> Entities()
        {
            var list = new List<Entity>();
            foreach (var chunk in this)
                for (int i = 0; i < chunk.Count; i++)
                    list.Add(chunk.Entity(i));
            return list;
        }

        public void Dispose()
        {
            if (_query == IntPtr.Zero) return;
            Native.messy_query_free(_query);
            _query = IntPtr.Zero;
        }

        /// <summary>
        /// A ref struct, so neither it nor the chunks it hands out can escape the foreach. foreach
        /// keeps it in a writable hidden local and calls Dispose, which frees the native iterator.
        /// </summary>
        public ref struct Enumerator
        {
            private readonly World _world;
            private IntPtr _iter;
            private Chunk _current;

            internal Enumerator(World world, IntPtr iter)
            {
                _world = world;
                _iter = iter;
                _current = default;
            }

            public Chunk Current => _current;

            public bool MoveNext()
            {
                int count;
                ulong* entities;
                if (Native.messy_iter_next(_iter, &count, &entities) == 0) return false;
                _current = new Chunk(_world, _iter, count, entities);
                return true;
            }

            public void Dispose()
            {
                if (_iter == IntPtr.Zero) return;
                Native.messy_iter_free(_iter);
                _iter = IntPtr.Zero;
            }
        }
    }

    /// <summary>
    /// One table: Count entities, and each term as a span straight into Flecs memory. A ref struct,
    /// so the compiler forbids keeping it, or its spans, past the iteration that produced them.
    /// </summary>
    public readonly unsafe ref struct Chunk
    {
        private readonly World _world;
        private readonly IntPtr _iter;
        private readonly ulong* _entities;

        internal Chunk(World world, IntPtr iter, int count, ulong* entities)
        {
            _world = world;
            _iter = iter;
            _entities = entities;
            Count = count;
        }

        public int Count { get; }

        public Entity Entity(int index) => _world.Wrap(_entities[index]);

        /// <summary>Term `index` as a span; it must be owned by the entities (not inherited).</summary>
        public Span<T> Field<T>(int index) where T : unmanaged
        {
            if (Native.messy_iter_field_is_self(_iter, index) == 0)
                throw new InvalidOperationException($"term {index} is inherited, not one value per entity");
            return new Span<T>(Native.messy_iter_field(_iter, index, sizeof(T)), Count);
        }

        /// <summary>
        /// Term `index` when it's inherited (through IsA, from the prefab): one value shared by the
        /// whole block, read once instead of once per entity.
        /// </summary>
        public ref readonly T Shared<T>(int index) where T : unmanaged
        {
            if (Native.messy_iter_field_is_self(_iter, index) != 0)
                throw new InvalidOperationException($"term {index} is owned by each entity: use Field");
            return ref *(T*)Native.messy_iter_field(_iter, index, sizeof(T));
        }
    }

    /// <summary>The C++ kernels, called with blocks of component memory.</summary>
    public static unsafe class Kernels
    {
        /// <summary>One step toward the goal on each axis; pos and goal hold (x, y) int pairs.</summary>
        public static void Walk(Span<int> pos, Span<int> goal)
        {
            if (goal.Length < pos.Length) throw new ArgumentException("goal is shorter than pos");
            fixed (int* p = pos)
            fixed (int* g = goal)
                Native.messy_kernel_walk(pos.Length / 2, p, g);
        }

        /// <summary>Trial kernel: decrement and clamp raw values against limits shared by the block.</summary>
        public static void DecayLean(Span<long> raw, long min, long max)
        {
            fixed (long* r = raw) Native.messy_kernel_decay_lean(raw.Length, r, min, max);
        }

        /// <summary>Trial kernel: decrement and clamp, on blocks of a 32-byte stat struct.</summary>
        public static void Decay<T>(Span<T> stats) where T : unmanaged
        {
            fixed (T* s = stats) Native.messy_kernel_decay(stats.Length, s);
        }
    }
}
