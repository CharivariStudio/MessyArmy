using System;
using System.Runtime.InteropServices;

namespace Messy.Ecs
{
    /// <summary>P/Invoke over messy_ecs.h. Blittable arguments only; no delegates cross the boundary.</summary>
    internal static unsafe class Native
    {
        private const string Lib = "messy_native";

        [DllImport(Lib)] public static extern IntPtr messy_world_new();
        [DllImport(Lib)] public static extern void messy_world_free(IntPtr world);
        [DllImport(Lib)] public static extern ulong messy_builtin(int which);
        [DllImport(Lib)] public static extern ulong messy_component(IntPtr world, byte* name, int size, int alignment);
        [DllImport(Lib)] public static extern ulong messy_entity(IntPtr world, byte* name);
        [DllImport(Lib)] public static extern ulong messy_prefab(IntPtr world, byte* name);
        [DllImport(Lib)] public static extern ulong messy_lookup(IntPtr world, byte* name);
        [DllImport(Lib)] public static extern void messy_delete(IntPtr world, ulong entity);
        [DllImport(Lib)] public static extern int messy_is_alive(IntPtr world, ulong entity);
        [DllImport(Lib)] public static extern ulong messy_pair(ulong first, ulong second);
        [DllImport(Lib)] public static extern void messy_add(IntPtr world, ulong entity, ulong id);
        [DllImport(Lib)] public static extern void messy_remove(IntPtr world, ulong entity, ulong id);
        [DllImport(Lib)] public static extern int messy_has(IntPtr world, ulong entity, ulong id);
        [DllImport(Lib)] public static extern int messy_owns(IntPtr world, ulong entity, ulong id);
        [DllImport(Lib)] public static extern void* messy_get(IntPtr world, ulong entity, ulong id);
        [DllImport(Lib)] public static extern void* messy_get_mut(IntPtr world, ulong entity, ulong id);
        [DllImport(Lib)] public static extern void messy_set(IntPtr world, ulong entity, ulong id, int size, void* value);
        [DllImport(Lib)] public static extern ulong messy_target(IntPtr world, ulong entity, ulong relation, int index);
        [DllImport(Lib)] public static extern void messy_defer_begin(IntPtr world);
        [DllImport(Lib)] public static extern void messy_defer_end(IntPtr world);
        [DllImport(Lib)] public static extern IntPtr messy_query_new(IntPtr world, ulong* terms, int count);
        [DllImport(Lib)] public static extern void messy_query_free(IntPtr query);
        [DllImport(Lib)] public static extern int messy_query_count(IntPtr query);
        [DllImport(Lib)] public static extern IntPtr messy_query_iter(IntPtr world, IntPtr query);
        [DllImport(Lib)] public static extern int messy_iter_next(IntPtr iter, int* count, ulong** entities);
        [DllImport(Lib)] public static extern void* messy_iter_field(IntPtr iter, int index, int size);
        [DllImport(Lib)] public static extern int messy_iter_field_is_self(IntPtr iter, int index);
        [DllImport(Lib)] public static extern void messy_iter_free(IntPtr iter);
        [DllImport(Lib)] public static extern void messy_kernel_walk(int count, int* pos, int* goal);
        [DllImport(Lib)] public static extern void messy_kernel_decay(int count, void* stats);
        [DllImport(Lib)] public static extern void messy_kernel_decay_lean(int count, long* raw, long min, long max);

        /// <summary>A null-terminated UTF-8 copy for a native call; null stays null.</summary>
        public static byte[]? Utf8(string? text) =>
            text == null ? null : System.Text.Encoding.UTF8.GetBytes(text + "\0");
    }
}
