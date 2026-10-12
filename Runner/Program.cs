using Messy.Authoring;

return args switch
{
    ["check", var path] => Check(path),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("usage: Runner check <path to GD.yaml>");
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
