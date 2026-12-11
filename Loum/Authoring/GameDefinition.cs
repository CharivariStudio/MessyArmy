using System.ComponentModel;
using Loum.Ecs;

namespace Loum.Authoring;

/// <summary>
/// What a game's assembly brings to Loum, written by the generator as its
/// <c>LoumGame.Definition</c> (decision 111): its data declarations (<c>LoumData.Shapes</c>,
/// decision 89) and its components (<c>LoumComponents.Register</c>, decision 42), together, so
/// the data and the components always come from the same game. Loading takes it and the loaded
/// data keeps it: <c>GameData.LoadFolder("Messy/Data", Messy.Game.LoumGame.Definition, ...)</c>,
/// then <c>new Sim(seed, data, start)</c>.
/// </summary>
/// <remarks>
/// The generator writes <c>LoumGame</c> in an assembly with at least one data declaration that
/// compiles; a part of a game with components only builds its own with this constructor, for
/// <see cref="Combine"/>.
/// </remarks>
public sealed class GameDefinition
{
    private readonly Action<World> _registerComponents;
    private readonly Action<World> _describeComponents;

    /// <summary>One assembly's declarations and components; built by generated code.</summary>
    /// <param name="origin">The generated class holding this definition (<c>LoumGame</c>), which baked content names; null when combined.</param>
    /// <param name="describeComponents">Describes the components' fields for the Explorer (decision 360): <c>LoumComponents.Describe</c>; none when null.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public GameDefinition(
        DataShapes shapes,
        Action<World> registerComponents,
        Type? origin = null,
        Action<World>? describeComponents = null
    )
    {
        ArgumentNullException.ThrowIfNull(shapes);
        ArgumentNullException.ThrowIfNull(registerComponents);
        Shapes = shapes;
        _registerComponents = registerComponents;
        _describeComponents = describeComponents ?? (static _ => { });
        Origin = origin;
        Origins = origin is null ? [] : [origin];
    }

    /// <summary>The class whose <c>Definition</c> this is, for the bake to name in the code it writes (decision 114).</summary>
    internal Type? Origin { get; }

    /// <summary>The classes of every part of this definition, for a save to name the build it came from (decision 376).</summary>
    internal IReadOnlyList<Type> Origins { get; private init; }

    /// <summary>The game's sections and traits.</summary>
    public DataShapes Shapes { get; }

    /// <summary>
    /// The game's overrides of named traits' storage (decision 511), <c>[assembly: TraitStorage&lt;T&gt;(...)]</c>, as
    /// generated code lists them: the data's rule settles the rest.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public IReadOnlyList<TraitStorageOverride> TraitStorages { get; init; } = [];

    /// <summary>Registers the game's components in a sim's world, once, before its prefabs are built.</summary>
    internal void RegisterComponents(World world) => _registerComponents(world);

    /// <summary>Describes the game's components' fields to a world's reflection, once, when it starts serving the Explorer (decision 360).</summary>
    internal void DescribeComponents(World world) => _describeComponents(world);

    /// <summary>A game spread over several assemblies: their declarations combined, their components registered in order.</summary>
    /// <exception cref="ArgumentException">Two declarations share a key (see <see cref="DataShapes.Combine"/>).</exception>
    public static GameDefinition Combine(params GameDefinition[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        GameDefinition[] all = [.. parts];
        foreach (var part in all)
            ArgumentNullException.ThrowIfNull(part, nameof(parts));
        return new GameDefinition(
            DataShapes.Combine([.. all.AsValueEnumerable().Select(static part => part.Shapes)]),
            world =>
            {
                foreach (var part in all)
                    part.RegisterComponents(world);
            },
            null,
            world =>
            {
                foreach (var part in all)
                    part.DescribeComponents(world);
            }
        )
        {
            Origins = [.. all.AsValueEnumerable().SelectMany(static part => part.Origins)],
            TraitStorages = [.. all.AsValueEnumerable().SelectMany(static part => part.TraitStorages)],
        };
    }
}
