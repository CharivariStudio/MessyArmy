using Messy.FlecsTrial;

if (args is not [var path])
{
    Console.Error.WriteLine("usage: FlecsTrial.Cli <path to GD.yaml>");
    return 2;
}

return Trial.RunAll(Trial.Bake(path), Console.WriteLine) ? 0 : 1;
