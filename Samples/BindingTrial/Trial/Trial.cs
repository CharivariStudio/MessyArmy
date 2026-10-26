using Messy.Authoring;
using Messy.Core.Defs;

namespace Messy.BindingTrial;

/// <summary>Runs checks 1-4; the CLI and the Godot project both call this.</summary>
public static class Trial
{
    public static GameDefs Bake(string yamlPath)
    {
        var result = Baker.Bake(File.ReadAllText(yamlPath));
        return result.Defs ?? throw new InvalidOperationException(
            $"{yamlPath} doesn't bake: " + string.Join("; ", result.Diagnostics.Errors));
    }

    public static bool RunAll(GameDefs defs, Action<string> log)
    {
        var checks = new Func<GameDefs, Report>[] { Checks.Stats, Checks.Chain, Checks.Relations, Checks.SaveLoad };
        var all = true;
        foreach (var check in checks)
        {
            Report report;
            try
            {
                report = check(defs);
            }
            catch (Exception e)
            {
                report = new Report(check.Method.Name);
                report.Fail("crashed", e);
            }
            all &= report.Passed;
            log($"{(report.Passed ? "PASS" : "FAIL")}  {report.Name}");
            foreach (var note in report.Notes) log($"      {note}");
        }
        log($"checksum {Checks.Checksum:X16}  runtime {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
        return all;
    }
}
