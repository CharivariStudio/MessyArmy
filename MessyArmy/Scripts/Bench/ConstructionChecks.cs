using Godot;

namespace MessyArmy;

/// <summary>
/// Construction (#429's step 6, decision 518's S2, S11 and S13): the order <c>PackedScene.Instantiate()</c> constructs a
/// scene's scripted nodes in and sets their exports, the instancing scope seen by the root alone; a script per kind and
/// per type over the generic base, attached, instanced, injected, its exports in the inspector and the base's signal
/// raised for it; and a child added to a hand-placed node as it enters the tree. Checks, not timings: each is what the
/// layer counts on, and fails the run when Godot doesn't hold to it.
/// </summary>
internal sealed class ConstructionChecks(GodotCosts bench, BenchReport report)
{
    private const string Folder = "res://Scenes/Bench/"; // the scenes
    private const string Scripts = "res://Scripts/Bench/"; // their scripts

    /// <summary>Runs the three checks.</summary>
    public async Task Run()
    {
        BenchReport.Line("");
        BenchReport.Line("### Construction: the order Godot builds a scene in, and a script on the generic base");
        BenchReport.Line("");
        await Order();
        await GenericBase();
        await ChildOnEntering();
    }

    private async Task Order()
    {
        ConstructionLog.Clear();
        var scene = GD.Load<PackedScene>(Folder + "Built.tscn");
        Node root;
        using (BenchSpawning.Open(5, null))
            root = scene.Instantiate();
        ConstructionLog.Add("Instantiate() returned");
        bench.AddChild(root);
        ConstructionLog.Add("AddChild() returned");
        await bench.NextFrame();

        var steps = ConstructionLog.Steps;
        BenchReport.Line("`Built.tscn` (a scripted root, a scripted child, an export each), instanced in a scope:");
        BenchReport.Line("");
        for (var i = 0; i < steps.Count; i++)
            BenchReport.Line($"{i + 1}. {steps[i]}");
        BenchReport.Line("");

        var rootBuilt = Find("root constructed");
        var childBuilt = Find("child constructed");
        var rootSet = Find("root's export set");
        var rootEntered = Find("root entered the tree");
        report.Check(
            rootBuilt >= 0 && rootBuilt < childBuilt,
            "Instantiate() constructs the root before the child: the root's constructor runs first"
        );
        report.Check(
            rootBuilt >= 0
                && steps[rootBuilt].Contains("scope's id 5", StringComparison.Ordinal)
                && childBuilt >= 0
                && steps[childBuilt].Contains("scope's id 0", StringComparison.Ordinal),
            "a thread-static scope opened before Instantiate() is seen by the root's constructor, and found empty by "
                + "the child's once the root took it"
        );
        report.Check(
            rootBuilt < rootSet && rootSet < rootEntered,
            "an export is set after its node's constructor and before its _EnterTree (the constructor sees the "
                + "field's own initial value)"
        );
        await bench.Clear(root);
    }

    private static int Find(string start)
    {
        var steps = ConstructionLog.Steps;
        for (var i = 0; i < steps.Count; i++)
        {
            if (steps[i].StartsWith(start, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    private async Task GenericBase()
    {
        ConstructionLog.Clear();
        var look = new BenchUnitLook { Name = "goblin" };
        var scene = GD.Load<PackedScene>(Folder + "BenchGoblin.tscn");
        Node instance;
        using (BenchSpawning.Open(11, look))
            instance = scene.Instantiate();
        report.Check(
            instance is BenchGoblin,
            $"BenchGoblin.tscn instances its script, BenchGoblin : BenchUnit : BenchNode2D<BenchUnitLook> : "
                + $"BenchNode2D (its root is a {instance.GetType().Name})"
        );
        if (instance is not BenchGoblin goblin)
        {
            instance.Free();
            return;
        }

        // A goblin is a BenchNode2D by C#'s own rules: the spawner's `is SimNode2D` test then holds as the type check
        // above did, nothing of Godot's between.
        var built = Find("goblin constructed");
        BenchReport.Line($"- the goblin's constructor saw: {(built >= 0 ? ConstructionLog.Steps[built] : "nothing")}");
        report.Check(
            built >= 0 && ConstructionLog.Steps[built].Contains("id 11, look goblin", StringComparison.Ordinal),
            "the id and the typed look, from the scope, are there in the most derived constructor"
        );
        report.Check(
            goblin.Scenes is not null && goblin.Console is not null,
            "Loum.Godot.Generators' constructor on BenchUnit has the composition fill the inherited [Inject] member and "
                + "the goblin's own, by the runtime type"
        );
        var pet = goblin.GetNode<BenchPet>("Pet");
        report.Check(
            pet.Id == 0 && pet.LookResource is null,
            "a BenchNode2D nested in the prefab takes no id: the root, constructed first, took the scope's"
        );
        report.Check(
            goblin is { FollowsSim: false, PlacedId: 7, Speed: 5, Shout: "grr" },
            "the scene's values for the base's, the kind's and the type's exports are set on the instance"
        );

        var exports = Exports(goblin);
        BenchReport.Line($"- the inspector's script properties: {string.Join(", ", exports)}");
        report.Check(
            exports.Contains("FollowsSim")
                && exports.Contains("PlacedId")
                && exports.Contains("Speed")
                && exports.Contains("Shout"),
            "the inspector shows the base's exports (FollowsSim, PlacedId), the kind's (Speed) and the type's (Shout)"
        );
        BenchReport.Line($"- the script and its bases, as Godot chains them: {Chain(goblin)}");

        bench.AddChild(goblin);
        await bench.NextFrame();
        goblin.RaiseMovingChanged(true);
        report.Check(
            goblin.MovingChanges == 1,
            "a [Signal] declared on the non-generic base, raised for a goblin, reaches the goblin's handler"
        );
        report.Check(
            pet.Heard == "grr",
            "[ProvideToScene] on the goblin, over the generic base: its nested pet finds it through [InjectFromScene]"
        );

        BenchOrc orc;
        using (BenchSpawning.Open(12, look))
            orc = new BenchOrc();
        report.Check(
            orc is { Id: 12, Scenes: not null } && orc.Look == look,
            "a BenchOrc : BenchUnit with nothing of its own gets its id, its look and its inherited [Inject] member"
        );
        orc.Free();
        await bench.Clear(goblin);
    }

    // The properties the inspector lists under the node's scripts, by name.
    private static List<string> Exports(GodotObject node)
    {
        var names = new List<string>();
        foreach (var property in node.GetPropertyList())
        {
            var usage = (PropertyUsageFlags)property["usage"].AsInt64();
            if (usage.HasFlag(PropertyUsageFlags.ScriptVariable) && usage.HasFlag(PropertyUsageFlags.Editor))
                names.Add(property["name"].AsString());
        }
        return names;
    }

    // The node's script, then each base script Godot knows of, by path (a generic level has none).
    private static string Chain(GodotObject node)
    {
        var links = new List<string>();
        for (var script = node.GetScript().As<Script>(); script is not null; script = script.GetBaseScript())
        {
            links.Add(
                script.ResourcePath.Length > 0
                    ? script.ResourcePath.Replace(Scripts, "", StringComparison.Ordinal)
                    : "(a script with no path)"
            );
        }
        return string.Join(" → ", links);
    }

    private async Task ChildOnEntering()
    {
        BoundNode.Entering += OnEntering;
        var bound = GD.Load<PackedScene>(Folder + "Bound.tscn").Instantiate();
        bench.AddChild(bound);
        BoundNode.Entering -= OnEntering;
        await bench.NextFrame();

        var placed = bound.GetNode<BoundNode>("Placed");
        var visual = placed.GetNodeOrNull("Spine");
        BenchReport.Line($"- a hand-placed node's children when it was ready: {placed.ChildrenWhenReady}");
        report.Check(
            visual is not null && visual.IsInsideTree(),
            "a child added to a hand-placed node from its own _EnterTree (the spawner binding it) is accepted then, "
                + "not only deferred, and enters the tree with it"
        );
        await bench.Clear(bound);
    }

    // The spawner's binding, stood in for: the look's visual built under the node as it enters the tree.
    private static void OnEntering(BoundNode node) => node.AddChild(new Node2D { Name = "Spine" });
}
