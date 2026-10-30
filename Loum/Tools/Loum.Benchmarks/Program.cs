using BenchmarkDotNet.Running;

// Pick benchmarks with --filter ('*' for all, '*Query*' for some); see the project file.
BenchmarkSwitcher.FromAssembly(typeof(Loum.Benchmarks.Units).Assembly).Run(args);
