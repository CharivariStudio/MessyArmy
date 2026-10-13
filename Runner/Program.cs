using Messy.Authoring;

return args switch
{
    ["check", var path] => Check(path),
    ["bake", var path] => Bake(path),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("usage: Runner check|bake <path to GD.yaml>");
    return 2;
}

// Checks a data file: prints every problem, then the planned words it uses (developer backlog).
// Exit code 1 when there are errors.
static int Check(string path)
{
    if (!File.Exists(path))
    {
        Console.Error.WriteLine($"{path}: file not found");
        return 2;
    }

    var result = Checker.Check(File.ReadAllText(path));
    foreach (var diagnostic in result.Diagnostics.Items.OrderBy(d => d.Line).ThenBy(d => d.Column))
        Console.WriteLine($"{path}:{diagnostic}");

    var planned = result.PlannedWords.ToList();
    if (planned.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine($"Planned, not implemented yet ({planned.Count}):");
        foreach (var group in planned.GroupBy(w => w.Kind))
            Console.WriteLine($"  {group.Key.ToString().ToLowerInvariant()}s: {string.Join(", ", group.Select(w => w.Name))}");
    }

    var errors = result.Diagnostics.Errors.Count();
    var warnings = result.Diagnostics.Warnings.Count();
    Console.WriteLine();
    Console.WriteLine($"{errors} error(s), {warnings} warning(s)");
    return errors > 0 ? 1 : 0;
}

// Bakes a data file into Core definitions and prints what came out.
static int Bake(string path)
{
    if (!File.Exists(path))
    {
        Console.Error.WriteLine($"{path}: file not found");
        return 2;
    }

    var result = Baker.Bake(File.ReadAllText(path));
    foreach (var diagnostic in result.Diagnostics.Errors)
        Console.WriteLine($"{path}:{diagnostic}");
    if (result.Defs is not { } defs)
    {
        Console.WriteLine("not baked: fix the errors above (run `check` for warnings too)");
        return 1;
    }

    Console.WriteLine($"baked at {defs.Sim.TicksPerSecond} ticks per second:");
    Section("states", defs.States);
    Section("families", defs.Families);
    Section("factions", defs.Factions);
    Section("units", defs.Units);
    Section("buildings", defs.Buildings);
    Section("map objects", defs.MapObjects);
    Section("categories", defs.Categories);
    Section("resources", defs.Resources);
    Section("requests", defs.Requests);
    return 0;

    static void Section<T>(string name, IReadOnlyList<T> items) where T : Messy.Core.Defs.Def =>
        Console.WriteLine($"  {name,-12} {items.Count,3}  {string.Join(", ", items.Select(d => d.Key))}");
}
