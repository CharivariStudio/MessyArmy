using System.Diagnostics.CodeAnalysis;
using Godot;

namespace Loum.GodotKit;

/// <summary>
/// A scene's services (decision 486): what a node marked <c>[ProvideToScene]</c> offers its scene, and what a node
/// below finds, through <c>[InjectFromScene]</c> or <see cref="TryGetInScene"/>. Each is held as hidden metadata on the
/// scene's root, named after its type, and found by walking up from the node asking: the nearest provider above it,
/// its scene's, a node spawned in play under that scene included. The generated hooks call <see cref="Offer"/> and
/// <see cref="Withdraw"/> as the provider enters and leaves the tree. Godot's main thread only.
/// </summary>
internal static class SceneServices
{
    /// <summary>
    /// Offers <paramref name="service"/> as a <typeparamref name="T"/> to the scene <paramref name="scene"/> is the
    /// root of.
    /// </summary>
    /// <exception cref="ArgumentException">The service isn't a Godot object: metadata holds only those.</exception>
    public static void Offer<T>(Node scene, T service)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (service is not GodotObject held)
        {
            throw new ArgumentException(
                $"A scene's {typeof(T).Name} is a Godot object, its provider node",
                nameof(service)
            );
        }

        var key = Key<T>.Name;
        if (scene.HasMeta(key) && !ReferenceEquals(scene.GetMeta(key).AsGodotObject(), held))
        {
            GD.PushWarning(
                $"[Loum] {scene.Name} is given a second {typeof(T).Name}: the last one offered is kept, one per scene"
            );
        }
        scene.SetMeta(key, held);
    }

    /// <summary>Withdraws <paramref name="service"/> from the scene, if it's still the one offered there.</summary>
    public static void Withdraw<T>(Node scene, T service)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(scene);
        var key = Key<T>.Name;
        if (
            GodotObject.IsInstanceValid(scene)
            && scene.HasMeta(key)
            && ReferenceEquals(scene.GetMeta(key).AsGodotObject(), service)
        )
        {
            scene.RemoveMeta(key);
        }
    }

    /// <summary>
    /// The nearest <typeparamref name="T"/> offered above <paramref name="from"/>, itself included: its scene's.
    /// </summary>
    /// <returns>False when no node above it offers one, or it isn't in a tree.</returns>
    public static bool TryGetInScene<T>(this Node from, [NotNullWhen(true)] out T? service)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(from);
        var key = Key<T>.Name;
        for (var node = from; node is not null; node = node.GetParent())
        {
            if (node.HasMeta(key) && node.GetMeta(key).AsGodotObject() is T found)
            {
                service = found;
                return true;
            }
        }

        service = null;
        return false;
    }

    // One metadata name per type: Godot wants an identifier, and hides one starting with an underscore from the
    // inspector. One to one: an underscore doubled, any other character not a letter or a digit an underscore and its
    // code, so no two types share a name.
    private static class Key<T>
    {
        public static readonly StringName Name = Of(typeof(T).FullName ?? typeof(T).Name);

        private static StringName Of(string type)
        {
            var name = new System.Text.StringBuilder("_loum_scene_", type.Length + 16);
            foreach (var c in type)
            {
                if (char.IsAsciiLetterOrDigit(c))
                    name.Append(c);
                else if (c == '_')
                    name.Append("__");
                else
                    name.Append('_').Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
            }
            return name.ToString();
        }
    }
}
