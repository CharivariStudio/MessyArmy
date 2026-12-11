// Loum's trait components' tool (decision 511, amended by #327): `<data folder> <file> <namespace> write|refuse`, the
// game's committed file of trait components written from the data before the game's assembly compiles; and
// `wait-for-writes <lock file>`, which TraitComponents.targets runs first, waiting for an editor's writes into the data
// (decision 448) as the bake does.
using System.Text;

if (args is ["wait-for-writes", .. var held])
    return Loum.Presentation.WriteLock.Run(held, Console.Out);

// MSBuild reads it as UTF-8 (decision 125): a message may hold `→` or a key's own letters, which Windows' code page
// would turn into `?`.
using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
return Loum.Authoring.TraitComponentsCommand.Run(args, output);
