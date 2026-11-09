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
BenchmarkSwitcher.FromAssembly(typeof(Loum.Benchmarks.Units).Assembly).Run(args);
return 0;
