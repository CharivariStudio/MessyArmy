using Messy.Authoring;
using Messy.Core.Defs;
using Messy.Core.Enums;

namespace Messy.Tests.Authoring;

/// <summary>Bakes the real Core/GD.yaml and checks values against what the file says.</summary>
public class BakerTests
{
    private static readonly Lazy<GameDefs> Baked = new(() =>
    {
        var result = Baker.Bake(File.ReadAllText(GameDataFileTests.GdYamlPath));
        Assert.True(result.Defs is not null, string.Join("\n", result.Diagnostics.Errors));
        return result.Defs!;
    });

    private static GameDefs Defs => Baked.Value;

    [Fact]
    public void Data_with_errors_does_not_bake()
    {
        var result = Baker.Bake("sim: { ticks_per_second: 20 }\nwizards: {}");
        Assert.Null(result.Defs);
        Assert.True(result.Diagnostics.HasErrors);
    }

    [Fact]
    public void Ids_are_indexes_in_file_order()
    {
        for (var i = 0; i < Defs.Units.Count; i++) Assert.Equal(i, Defs.Units[i].Index);
        var goblin = Defs.Find<UnitDef>("goblin")!;
        Assert.Same(goblin, Defs.Get(new Id<UnitDef>(goblin.Index)));
    }

    [Fact]
    public void Is_becomes_parent_links()
    {
        var goblinUnit = Defs.Find<UnitDef>("goblin")!;
        var goblin = Defs.Get(goblinUnit.Faction);
        Assert.Equal("goblin", goblin.Key);
        Assert.Equal("scout", Defs.Get(goblin.Family).Key);
        Assert.Equal(FamilyType.Scout, Defs.Get(goblin.Family).FamilyType);
        Assert.Equal("food", Defs.Get(Defs.Find<ResourceDef>("bread")!.Category).Key);
    }

    [Fact]
    public void Values_are_in_sim_units()
    {
        Assert.Equal(20, Defs.Sim.TicksPerSecond);
        var goblin = Defs.Find<UnitDef>("goblin")!.Traits;
        Assert.Equal(125, goblin.Get<MobileDef>()!.Speed); // 2.5 tiles/s = 125 milli-tiles per tick
        var hunger = goblin.Get<NeedsDef>()!.Find("hunger")!;
        Assert.Equal(10000, hunger.Start); // 100 % in basis points
        Assert.Equal(new RateDef(50, 100), hunger.Decay); // 0.5 % every 5 s
        Assert.Equal(9000, Defs.States.Single(s => s.Key == "mood").Levels.Single(l => l.Key == "happy").From);
    }

    [Fact]
    public void Missing_needs_stay_missing()
    {
        var skeleton = Defs.Find<UnitDef>("skeleton")!.Traits.Get<NeedsDef>()!;
        Assert.Null(skeleton.Find("hunger"));
        Assert.Null(skeleton.Find("sleep"));
        Assert.NotNull(skeleton.Find("joy"));
    }

    [Fact]
    public void Storage_and_producers_bake()
    {
        var warehouse = Defs.Find<BuildingDef>("warehouse")!.Traits.Get<StorageDef>()!;
        Assert.True(warehouse.Camp);
        Assert.Equal(1000, warehouse.Capacity);

        var farm = Defs.Find<BuildingDef>("farm")!.Traits;
        var recipe = Assert.Single(farm.Get<ProducerDef>()!.Recipes);
        Assert.True(recipe.Output.IsMapObject);
        Assert.Equal("wheat_crop", Defs.MapObjects[recipe.Output.Index].Key);
        Assert.Equal(1, recipe.Inputs[new Id<ResourceDef>(Defs.Find<ResourceDef>("wheat_seed")!.Index)]);
    }

    [Fact]
    public void Events_are_keyed_by_kind_and_level()
    {
        var skeleton = Defs.Find<FactionDef>("skeleton")!.Traits;
        Assert.Contains(skeleton.Events.Keys, k => k.Kind == EventKind.Die);
        var furious = skeleton.Events.Keys.Single(k => k.Kind == EventKind.FactionEnter);
        Assert.Equal("furious", Defs.Get(furious.Level).Key);
        Assert.IsType<RemoveTarget>(Assert.Single(skeleton.Events[furious]));
    }

    [Fact]
    public void Effects_keep_chance_and_scope()
    {
        var wheat = Defs.Find<ResourceDef>("wheat")!.Traits;
        var drop = Assert.IsType<Drop>(Assert.Single(wheat.Events[new EventKey(EventKind.Harvested)]));
        Assert.Equal(30, drop.Chance);
        Assert.Equal("wheat_seed", Defs.Resources[drop.Thing.Index].Key);

        var orc = Defs.Find<FactionDef>("orc")!.Traits.Events[new EventKey(EventKind.Die)];
        var rage = Assert.IsType<AddModifier>(Assert.Single(orc));
        Assert.Equal(ScopeKind.Faction, rage.Scope.Kind);
    }

    [Fact]
    public void A_named_faction_scope_resolves()
    {
        var idol = Defs.Find<ResourceDef>("goblin_idol")!.Traits.Get<WhileListDef>()!;
        var scope = Assert.Single(idol.Items).Scope;
        Assert.Equal(ScopeKind.NamedFaction, scope.Kind);
        Assert.Equal("goblin", Defs.Factions[scope.Faction].Key);
    }

    [Fact]
    public void Is_conditions_match_every_section_with_that_id()
    {
        var aura = Defs.Find<MapObjectDef>("poop")!.Traits.Get<AuraDef>()!;
        var not = Assert.IsType<Not>(aura.OnlyIf);
        var isGoblin = Assert.IsType<IsInChain>(not.Inner);
        // goblin is both a faction and a unit
        Assert.Contains(isGoblin.AnyOf, r => r.Kind == DefKind.Faction);
        Assert.Contains(isGoblin.AnyOf, r => r.Kind == DefKind.Unit);
    }

    [Fact]
    public void Requests_are_merged_with_their_templates()
    {
        var feedMe = Defs.Find<RequestDef>("feed_me")!;
        Assert.Equal(2 * 60 * 20, feedMe.DeadlineTicks); // from `need`
        Assert.Equal(Tone.Malus, feedMe.Tone); // from `need`
        Assert.Single(feedMe.Events[RequestEvent.Success]); // from `need`
        Assert.Equal(2, feedMe.Events[RequestEvent.Decline].Count); // its own replaces the template's
        var trigger = Assert.IsType<EventTrigger>(feedMe.Trigger);
        Assert.Equal(EventKind.Enter, trigger.Event.Kind);
        Assert.Equal("hungry", Defs.Get(trigger.Event.Level).Key);
        Assert.IsType<ReachGoal>(feedMe.Goal);
    }

    [Fact]
    public void Templates_do_not_become_requests() =>
        Assert.DoesNotContain(Defs.Requests, r => r.Key is "need" or "opportunity");

    [Fact]
    public void Text_keeps_loc_keys_apart_from_literals()
    {
        var market = Defs.Find<BuildingDef>("goblin_market")!;
        Assert.Equal("Market", market.Name.Resolve());
        Assert.True(market.Description.IsKey);
        Assert.Equal("buildings/goblin_market", market.Description.Value);
        Assert.Equal("fallback", market.Description.Resolve("fallback"));
        Assert.Equal("sprite/buildings/goblin_market.sprite", market.Icon.Key);
    }
}
