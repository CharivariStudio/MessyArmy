using System.ComponentModel;
using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// The door generated code registers a named trait's component through (decision 511): each game's
/// <c>LoumComponents.Register</c>, written by Loum.Generators from the <c>[TraitComponent]</c> structs of the file the
/// bake writes, calls it once per trait, with its stats' keys made as their handles are, resolved when the sim is built
/// and a query reads them. Not for handwritten code.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class TraitRegistration
{
    /// <summary>Registers <typeparamref name="T"/>, the component of the named trait <paramref name="key"/>, which declares <paramref name="stats"/>.</summary>
    /// <exception cref="ArgumentException">A stat isn't the trait's.</exception>
    /// <exception cref="InvalidOperationException">Another component is the trait's, or <typeparamref name="T"/> is registered already.</exception>
    public static void Register<T>(World world, string key, params StatKey[] stats)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(stats);
        var names = new string[stats.Length];
        var prefix = key + ".";
        for (var s = 0; s < stats.Length; s++)
        {
            var stat = stats[s] ?? throw new ArgumentException("A stat's key is null.", nameof(stats));
            if (!stat.Key.StartsWith(prefix, StringComparison.Ordinal))
                throw new ArgumentException($"`{stat}` isn't a stat of traits.{key}.", nameof(stats));
            names[s] = stat.Key[prefix.Length..];
        }
        world.RegisterTrait<T>(key, names);
    }
}
