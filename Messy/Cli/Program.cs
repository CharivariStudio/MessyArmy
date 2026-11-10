// Messy's commands: Loum's data commands with Messy's declarations and its assets root (decision 93),
// the folder Messy.Content's bake also watches (`LoumBakeAssets`): the two name the same folder; and
// Messy's own `run` (decision 157).
const string Assets = "Messy/Art";
if (args is ["save", .. var save])
    return Loum.Core.SaveCommand.Run(save, Messy.Game.LoumGame.Definition, Assets, Console.Out, Console.Error);
if (args is not ["run", .. var rest])
{
    return Loum.Authoring.DataCommands.Run(
        args,
        Messy.Game.LoumGame.Definition,
        Assets,
        Messy.Cli.RunCommand.Command,
        Loum.Core.SaveCommand.Command
    );
}

// `run` stops after its tick on the first Ctrl+C, closing the Explorer it serves (decision 357); a
// second ends it at once.
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += OnCancel;
try
{
    return Messy.Cli.RunCommand.Run(rest, Assets, Console.Out, stop.Token);
}
finally
{
    Console.CancelKeyPress -= OnCancel; // before `stop` is disposed
}

void OnCancel(object? sender, ConsoleCancelEventArgs press)
{
    press.Cancel = !stop.IsCancellationRequested;
    stop.Cancel();
}
