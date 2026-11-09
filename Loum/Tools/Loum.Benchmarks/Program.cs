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
if (args is ["save-targets", var targets])
{
    return Loum.Benchmarks.SavePeak.RunTargets(
        int.Parse(targets, System.Globalization.CultureInfo.InvariantCulture),
        Console.Out
    );
}
BenchmarkSwitcher.FromAssembly(typeof(Loum.Benchmarks.Units).Assembly).Run(args);
return 0;
