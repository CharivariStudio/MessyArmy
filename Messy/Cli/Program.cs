// Messy's commands: Loum's data commands with Messy's declarations and its assets root (decision 93),
// the folder Messy.Content's bake also watches (`LoumBakeAssets`): the two name the same folder; and
// Messy's own `run` (decision 157).
const string Assets = "Messy/Art";
return args is ["run", .. var rest]
    ? Messy.Cli.RunCommand.Run(rest, Assets, Console.Out)
    : Loum.Authoring.DataCommands.Run(args, Messy.Game.LoumGame.Definition, Assets, Messy.Cli.RunCommand.Command);
