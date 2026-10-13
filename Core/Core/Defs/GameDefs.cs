namespace Messy.Core.Defs;

/// <summary>Everything baked from one GD.yaml. Lists are in file order; an id is an index.</summary>
public sealed class GameDefs
{
    public required SimDef Sim { get; init; }
    public required StartDef Start { get; init; }
    public required DirectorDef Director { get; init; }
    public required IReadOnlyList<StateDef> States { get; init; }
    public required IReadOnlyList<FamilyDef> Families { get; init; }
    public required IReadOnlyList<FactionDef> Factions { get; init; }
    public required IReadOnlyList<UnitDef> Units { get; init; }
    public required IReadOnlyList<BuildingDef> Buildings { get; init; }
    public required IReadOnlyList<MapObjectDef> MapObjects { get; init; }
    public required IReadOnlyList<CategoryDef> Categories { get; init; }
    public required IReadOnlyList<ResourceDef> Resources { get; init; }
    public required IReadOnlyList<RequestDef> Requests { get; init; }

    public T Get<T>(Id<T> id) where T : Def => List<T>()[id.Index];

    /// <summary>Finds a definition by its GD.yaml id; null if there is none.</summary>
    public T? Find<T>(string key) where T : Def => List<T>().FirstOrDefault(d => d.Key == key);

    public LevelDef Get(LevelRef level) => States[level.State].Levels[level.Level];

    public IReadOnlyList<T> List<T>() where T : Def => (IReadOnlyList<T>)(object)(typeof(T).Name switch
    {
        nameof(StateDef) => States,
        nameof(FamilyDef) => Families,
        nameof(FactionDef) => Factions,
        nameof(UnitDef) => Units,
        nameof(BuildingDef) => Buildings,
        nameof(MapObjectDef) => MapObjects,
        nameof(CategoryDef) => Categories,
        nameof(ResourceDef) => Resources,
        nameof(RequestDef) => Requests,
        _ => throw new ArgumentException($"no section holds {typeof(T).Name}"),
    });
}
