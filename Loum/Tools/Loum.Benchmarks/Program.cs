using BenchmarkDotNet.Running;

// Pick benchmarks with --filter ('*' for all, '*Query*' for some); see the project file.
if (args is ["save-peak", var count, var outOfOrder])
{
    return Loum.Benchmarks.SavePeak.Run(
        int.Parse(count, System.Globalization.CultureInfo.InvariantCulture),
        outOfOrder == "true",
        Console.Out
    );
}
if (args is ["load-save", var saveCount, var saveOutOfOrder, var savePath])
{
    return Loum.Benchmarks.SavePeak.SaveForLoad(
        int.Parse(saveCount, System.Globalization.CultureInfo.InvariantCulture),
        saveOutOfOrder == "true",
        savePath,
        Console.Out
    );
}
if (args is ["load-save", var shapedCount, var shapedOutOfOrder, var shapedPath, var saveShape])
{
    return Loum.Benchmarks.SavePeak.SaveForLoad(
        int.Parse(shapedCount, System.Globalization.CultureInfo.InvariantCulture),
        shapedOutOfOrder == "true",
        shapedPath,
        Enum.Parse<Loum.Benchmarks.LoadCase>(saveShape, ignoreCase: true),
        Console.Out
    );
}
if (args is ["load-peak", var loadPath])
    return Loum.Benchmarks.SavePeak.RunLoad(loadPath, Console.Out);
if (args is ["load-peak", var shapedLoadPath, var loadShape])
{
    return Loum.Benchmarks.SavePeak.RunLoad(
        shapedLoadPath,
        Enum.Parse<Loum.Benchmarks.LoadCase>(loadShape, ignoreCase: true),
        Console.Out
    );
}
if (args is ["entity-cost", var entities])
{
    return Loum.Benchmarks.SavePeak.RunEntityCost(
        int.Parse(entities, System.Globalization.CultureInfo.InvariantCulture),
        Console.Out
    );
}
if (args is ["zone-order", var units, var percent, var rows, var threads, var reaction])
{
    return Loum.Benchmarks.ZoneOrderCost.Run(
        int.Parse(units, System.Globalization.CultureInfo.InvariantCulture),
        int.Parse(percent, System.Globalization.CultureInfo.InvariantCulture),
        Enum.Parse<Loum.Benchmarks.ZoneOrderRows>(rows),
        int.Parse(threads, System.Globalization.CultureInfo.InvariantCulture),
        Enum.Parse<Loum.Benchmarks.ZoneOrderReaction>(reaction),
        Console.Out
    );
}
if (args is ["save-targets", var targets])
{
    return Loum.Benchmarks.SavePeak.RunTargets(
        int.Parse(targets, System.Globalization.CultureInfo.InvariantCulture),
        Console.Out
    );
}
if (args is ["routes", var search])
{
    return Loum.Benchmarks.RoutesReport.Run(Enum.Parse<Loum.Core.Search>(search, ignoreCase: true), Console.Out);
}
if (args is ["routes", var woodsSearch, "woods"])
{
    return Loum.Benchmarks.RoutesReport.Run(
        Enum.Parse<Loum.Core.Search>(woodsSearch, ignoreCase: true),
        Console.Out,
        wooded: true
    );
}
if (args is ["bodies", .. var bodies])
{
    // Decision 474: `bodies [woods] [radius...]`, the route kinds' radii in milli-tiles: a point beside a body of 400
    // unless said, one radius alone a body beside a point, several each a kind (Messy's: `200 400`, #213).
    var wooded = bodies.Length > 0 && bodies[0] == "woods";
    int[] radii =
    [
        .. bodies
            .AsValueEnumerable()
            .Skip(wooded ? 1 : 0)
            .Select(static r => int.Parse(r, System.Globalization.CultureInfo.InvariantCulture)),
    ];
    radii = radii.Length switch
    {
        0 => [0, 400],
        1 => [0, radii[0]],
        _ => radii,
    };
    return Loum.Benchmarks.BodiesReport.Run(wooded, radii, Console.Out);
}
if (args is ["edits", var editsSearch, var editsSide])
{
    return Loum.Benchmarks.EditsReport.Run(
        Enum.Parse<Loum.Core.Search>(editsSearch, ignoreCase: true),
        int.Parse(editsSide, System.Globalization.CultureInfo.InvariantCulture),
        Console.Out
    );
}
if (args is ["rollback", var rollbackUnits, .. var rollbackThreads] && rollbackThreads.Length <= 1)
{
    // Decision 517 (#405): a rollback through a save in memory, the sim's default threads unless given.
    return Loum.Benchmarks.RollbackReport.Run(
        int.Parse(rollbackUnits, System.Globalization.CultureInfo.InvariantCulture),
        rollbackThreads.Length == 0
            ? 0
            : int.Parse(rollbackThreads[0], System.Globalization.CultureInfo.InvariantCulture),
        Console.Out
    );
}
if (args is ["grid-save", var gridSide])
{
    return Loum.Benchmarks.GridSave.Run(
        int.Parse(gridSide, System.Globalization.CultureInfo.InvariantCulture),
        Console.Out
    );
}
BenchmarkSwitcher.FromAssembly(typeof(Loum.Benchmarks.Units).Assembly).Run(args);
return 0;
