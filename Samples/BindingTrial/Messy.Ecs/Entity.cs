using System;

namespace Messy.Ecs
{
    /// <summary>An entity id with its world. Component access returns refs into Flecs memory.</summary>
    public readonly unsafe struct Entity : IEquatable<Entity>
    {
        private readonly World _world;

        internal Entity(World world, ulong id)
        {
            _world = world;
            Id = id;
        }

        public ulong Id { get; }
        public bool IsNull => Id == 0;
        public bool IsAlive => Id != 0 && Native.messy_is_alive(_world.Handle, Id) != 0;

        public Entity Add(ulong id) { Native.messy_add(_world.Handle, Id, id); return this; }
        public Entity Add<T>() where T : unmanaged => Add(_world.Id<T>());
        public Entity Remove(ulong id) { Native.messy_remove(_world.Handle, Id, id); return this; }
        public bool Has(ulong id) => Native.messy_has(_world.Handle, Id, id) != 0;
        public bool Has<T>() where T : unmanaged => Has(_world.Id<T>());
        public bool Owns(ulong id) => Native.messy_owns(_world.Handle, Id, id) != 0;

        public Entity IsA(Entity prefab) => Add(_world.Pair(_world.IsA, prefab.Id));
        public Entity ChildOf(Entity parent) => Add(_world.Pair(_world.ChildOf, parent.Id));

        /// <summary>Sets T, or the pair (T, second) when second is given.</summary>
        public Entity Set<T>(T value, ulong second = 0) where T : unmanaged
        {
            var id = second == 0 ? _world.Component<T>() : _world.Pair(_world.Component<T>(), second);
            Native.messy_set(_world.Handle, Id, id, sizeof(T), &value);
            return this;
        }

        /// <summary>Read access (own or inherited). The entity must have it.</summary>
        public ref readonly T Get<T>(ulong second = 0) where T : unmanaged =>
            ref *(T*)Pointer(Native.messy_get(_world.Handle, Id, IdOf<T>(second)), typeof(T));

        /// <summary>Write access to the entity's own copy. The entity must own it.</summary>
        public ref T GetMut<T>(ulong second = 0) where T : unmanaged =>
            ref *(T*)Pointer(Native.messy_get_mut(_world.Handle, Id, IdOf<T>(second)), typeof(T));

        /// <summary>A pointer to the entity's own T, or null.</summary>
        public T* TryGetMut<T>(ulong second = 0) where T : unmanaged =>
            Owns(IdOf<T>(second)) ? (T*)Native.messy_get_mut(_world.Handle, Id, IdOf<T>(second)) : null;

        public bool Has<T>(ulong second) where T : unmanaged => Has(IdOf<T>(second));
        public bool Owns<T>(ulong second = 0) where T : unmanaged => Owns(IdOf<T>(second));

        /// <summary>The target of a relation (index 0 = first), or a null entity.</summary>
        public Entity Target(ulong relation, int index = 0) =>
            new Entity(_world, Native.messy_target(_world.Handle, Id, relation, index));

        public void Destruct() => Native.messy_delete(_world.Handle, Id);

        public bool Equals(Entity other) => Id == other.Id;
        public override bool Equals(object? obj) => obj is Entity other && Equals(other);
        public override int GetHashCode() => Id.GetHashCode();

        private ulong IdOf<T>(ulong second) where T : unmanaged =>
            second == 0 ? _world.Id<T>() : _world.Pair(_world.Id<T>(), second);

        private static void* Pointer(void* p, Type type)
        {
            if (p == null) throw new InvalidOperationException($"entity has no {type.Name}");
            return p;
        }
    }
}
