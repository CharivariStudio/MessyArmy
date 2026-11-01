namespace Messy.Authoring;

public enum HostLevel
{
    /// <summary>One trait container per entity: may carry stateful traits.</summary>
    Instance,

    /// <summary>One container shared by everything that uses it: stateless traits only.</summary>
    TypeLevel,

    /// <summary>Not a trait host (requests, templates, states).</summary>
    None,
}

/// <summary>A section holding definitions keyed by id, and the fields its entries may have.</summary>
public sealed record SectionSchema(
    string Name,
    HostLevel Host,
    IReadOnlyList<string> Required,
    IReadOnlyList<string> Optional,
    string? IsTarget = null,
    bool AllowsEvents = false);

/// <summary>The shape of GD.yaml's top level, following the header's "Definition fields".</summary>
public static class Schema
{
    public const string Sim = "sim";
    public const string Start = "start";
    public const string Director = "director";
    public const string States = "states";
    public const string Families = "families";
    public const string Factions = "factions";
    public const string Units = "units";
    public const string Buildings = "buildings";
    public const string MapObjects = "map_objects";
    public const string Categories = "categories";
    public const string Resources = "resources";
    public const string Templates = "templates";
    public const string Requests = "requests";

    private static readonly string[] RequestFields =
    [
        "is", "from", "tone", "trigger", "only_if", "goal", "deadline", "competes_for", "ends_if", "forced",
        "options",
    ];

    public static readonly IReadOnlyList<SectionSchema> Definitions =
    [
        new(Families, HostLevel.TypeLevel, ["name", "description", "color", "traits"], ["icon"]),   // icon: the artist's now (decision 100)
        new(Factions, HostLevel.TypeLevel, ["name", "description", "color", "is", "traits"], ["icon", "recruits"],   // the new loader checks recruits (decision 98)
            IsTarget: Families),
        new(Units, HostLevel.Instance, ["name", "description", "is", "traits"], ["icon", "unlock_when"],
            IsTarget: Factions),
        new(Buildings, HostLevel.Instance, ["name", "description", "icon", "traits"], ["faction", "unlock_when"]),
        new(MapObjects, HostLevel.Instance, ["name", "description", "icon", "traits"], []),
        new(Categories, HostLevel.TypeLevel, ["name", "description", "icon"], ["traits"]),
        new(Resources, HostLevel.TypeLevel, ["name", "description", "icon", "is", "weight", "rarity"], ["traits"],
            IsTarget: Categories),
        new(Templates, HostLevel.None, [], ["name", "description", .. RequestFields], IsTarget: Templates,
            AllowsEvents: true),
        new(Requests, HostLevel.None, ["name", "description"], RequestFields, IsTarget: Templates,
            AllowsEvents: true),
    ];

    public static readonly IReadOnlyList<string> TopLevel =
        [Sim, Start, Director, States, .. Definitions.Select(d => d.Name)];

    public static SectionSchema Definition(string name) => Definitions.Single(d => d.Name == name);

    /// <summary>Sections whose ids can appear in a unit's or resource's `is` chain.</summary>
    public static readonly IReadOnlyList<string> ChainSections = [Families, Factions, Units, Categories, Resources];
}
