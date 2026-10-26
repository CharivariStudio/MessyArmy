using System.Globalization;
using System.Text;
using Messy.Core.Defs;
using Messy.Core.Sim;
using Messy.FlecsTrial;

// Writes what the C++ trial needs, as whitespace-separated tokens (keys and stat paths have no
// spaces): stat paths, unit templates, decay rates, host modifiers, the check 2 oracle from
// SimWorld, and the C# trial's checksum.
if (args is not [var yaml, var output])
{
    Console.Error.WriteLine("usage: CppTrial.Export <GD.yaml> <output file>");
    return 2;
}

var defs = Trial.Bake(yaml);
var oracle = new SimWorld(defs, 1);
var templates = defs.Units.Select(u => oracle.Spawn(u)).ToList();
var paths = templates.SelectMany(t => t.StatIds.Select(id => oracle.StatIds.PathOf(id).ToString()))
    .Distinct().OrderBy(p => p, StringComparer.Ordinal).ToList();
var index = paths.Select((p, i) => (p, i)).ToDictionary(x => x.p, x => x.i);

var o = new StringBuilder();
void Line(params object[] items) => o.AppendLine(string.Join(' ', items.Select(i => Convert.ToString(i, CultureInfo.InvariantCulture))));

Line("stats", paths.Count);
foreach (var p in paths) Line(p, p.StartsWith("needs.", StringComparison.Ordinal) ? 1 : 0);

Line("families", defs.Families.Count);
foreach (var f in defs.Families) Line(f.Key, Mods(f));
Line("factions", defs.Factions.Count);
foreach (var f in defs.Factions) Line(f.Key, f.Family.Index, Mods(f));

Line("units", defs.Units.Count);
for (var u = 0; u < defs.Units.Count; u++)
{
    var def = defs.Units[u];
    var t = templates[u];
    var stats = t.StatIds.Select(id => (Path: oracle.StatIds.PathOf(id).ToString(), V: t.Stat(id)!))
        .OrderBy(s => index[s.Path]).ToList();
    var decay = def.Traits.Get<NeedsDef>()?.Items.Where(n => n.Decay is not null).ToList() ?? [];
    Line(def.Key, def.Faction.Index, Mods(def),
        "stats", stats.Count, string.Join(' ', stats.Select(s => $"{index[s.Path]} {s.V.Raw} {s.V.Min} {s.V.Max} {(s.V.IsGauge ? 1 : 0)}")),
        "decay", decay.Count, string.Join(' ', decay.Select(n => $"{index[$"needs.{n.Need}"]} {n.Decay!.Value.Amount} {n.Decay!.Value.EveryTicks}")));
}

// Check 2: the same steps as the C# trial, on SimWorld; the C++ side must find the same values.
var stat = paths.Contains("combatant.attack") ? "combatant.attack" : paths[0];
var other = paths.Contains("mobile.speed") ? "mobile.speed" : stat;
var faction = defs.Units[0].Faction;
var family = defs.Factions[faction.Index].Family;
Line("check2", faction.Index, family.Index, stat, other);

var instances = new List<SimEntity>();
foreach (var def in defs.Units)
    for (var i = 0; i < 3; i++)
        instances.Add(oracle.Spawn(def));
var steps = new List<string>();
void Step() => steps.Add(string.Join(' ', instances.SelectMany((e, i) =>
    e.StatIds.Select(id => $"{i} {oracle.StatIds.PathOf(id)} {e.Effective(id)}"))));

Step();
oracle.Faction(faction).Modifiers.Add(new Modifier(oracle.StatIds[Parse(stat)], 3, 20, new ModifierSource(ModifierOrigin.Effect, 1)));
Step();
oracle.Families[family.Index].Modifiers.Add(new Modifier(oracle.StatIds[Parse(other)], -1, -150, new ModifierSource(ModifierOrigin.Effect, 2)));
instances[0].Modifiers.Add(new Modifier(oracle.StatIds[Parse(stat)], 7, 0, new ModifierSource(ModifierOrigin.Effect, 3)));
Step();
instances.Add(oracle.Spawn(defs.Units[0]));
Step();
Line("oracle", steps.Count);
foreach (var s in steps) Line(s.Split(' ').Length / 3, s);

// Check 4: the C# trial sim's checksum, which the C++ ports must reproduce.
Check4SaveLoad.Run(defs);
Line("checksum", Check4SaveLoad.Checksum.ToString("X16"));

File.WriteAllText(output, o.ToString());
Console.WriteLine($"wrote {output}: {paths.Count} stats, {defs.Units.Count} units, checksum {Check4SaveLoad.Checksum:X16}");
return 0;

static string Mods(HostDef def)
{
    var items = def.Traits.Get<ModifiersDef>()?.Items ?? [];
    return $"mods {items.Count}" + string.Concat(items.Select(m => $" {m.Stat} {m.Flat} {m.Percent}"));
}

static StatPath Parse(string path)
{
    var dot = path.IndexOf('.');
    return new StatPath(path[..dot], path[(dot + 1)..]);
}
