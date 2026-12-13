using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

internal sealed partial class SimContent
{
    /// <summary>
    /// The data's jobs (decision 512), each tied to the game's component: by its place among the <c>jobs:</c> entries,
    /// its kind's number. Empty when the data and the game have none.
    /// </summary>
    public IReadOnlyList<JobKind> Jobs { get; private set; } = [];

    /// <summary>
    /// The data's job layers (decision 513), top first, each tied to the game's bit tag: its key, its type and its
    /// ComponentIndex. Empty when the data and the game have none.
    /// </summary>
    public IReadOnlyList<(string Key, Type Type, int Index)> JobLayers { get; private set; } = [];

    // Decision 512: each job's component and its entry, both ways, refused when either lacks the other; each kind told
    // its entry, what it requires and its component's id.
    private static JobKind[] LinkJobs(World world, GameData data)
    {
        var table =
            (SectionTable<JobEntry>)data.Tables.AsValueEnumerable().First(static t => t.Shape.Type == typeof(JobEntry));
        var kinds = new JobKind?[table.Keys.Count];
        foreach (var (_, id, key, kind) in world.Jobs)
        {
            var job = (JobKind)kind;
            if (!table.TryIndex(key, out var entry))
            {
                throw new InvalidOperationException(
                    $"{job.Type.Name} is the component of jobs.{key}, which this data has no entry of: write `{key}` under `jobs:`'s `types:`, or take [Job] off the component (decision 512)."
                );
            }
            var written = table.Entries[entry];
            job.Entry = entry;
            job.Ref = new Ref<JobEntry>(entry);
            job.Component = id;
            job.Layer = Layer(data, key, written.Layer);
            job.Requires = written.Requires is { } requires
                ? [.. requires.Items.ToArray().AsValueEnumerable().Select(static trait => trait.Index)]
                : [];
            kinds[entry] = job;
        }
        for (var entry = 0; entry < kinds.Length; entry++)
        {
            if (kinds[entry] is null)
            {
                throw new InvalidOperationException(
                    $"jobs.{table.Keys[entry]} has no component in the game's code: tie one to it, [State, Job(Jobs.{DataKeys.Pascal(table.Keys[entry])})] on a struct implementing IJob, or take the entry out of the data (decision 512)."
                );
            }
        }
        return kinds!; // !: each refused above when null
    }

    // Decision 513: the layer a job is held on, by its place in `jobs.layers`; the data's check refused any other.
    private static int Layer(GameData data, string job, string layer)
    {
        for (var l = 0; l < data.JobLayers.Count; l++)
        {
            if (data.JobLayers[l] == layer)
                return l;
        }
        throw new InvalidOperationException(
            $"jobs.{job} is held on the layer `{layer}`, which `jobs.layers` doesn't declare (decision 513)."
        );
    }

    // Decision 513: each layer of the data tied to the game's bit tag, both ways, refused when either lacks the other;
    // in the data's order, top first.
    private static (string Key, Type Type, int Index)[] LinkLayers(World world, GameData data)
    {
        var layers = new (string Key, Type Type, int Index)[data.JobLayers.Count];
        var tied = new bool[layers.Length];
        foreach (var (index, key, type) in world.JobLayers)
        {
            var at = -1;
            for (var l = 0; l < layers.Length; l++)
            {
                if (data.JobLayers[l] == key)
                    at = l;
            }
            if (at < 0)
            {
                throw new InvalidOperationException(
                    $"{type.Name} is the bit of the job layer `{key}`, which this data's `jobs.layers` doesn't declare: add it, top first, or take [JobLayer] off the tag (decision 513)."
                );
            }
            layers[at] = (key, type, index);
            tied[at] = true;
        }
        for (var l = 0; l < layers.Length; l++)
        {
            if (!tied[l])
            {
                throw new InvalidOperationException(
                    $"The job layer `{data.JobLayers[l]}` has no bit in the game's code: tie one to it, [Tag(Storage = Storage.Bits), JobLayer(\"{data.JobLayers[l]}\")] (Active.{DataKeys.Pascal(data.JobLayers[l])}, which the bake writes), or take the layer out of the data (decision 513)."
                );
            }
        }
        return layers;
    }

    // Decision 512: whether a job's component grants a trait, its entry's `grants`, so the unit's granted words are made.
    private static bool JobsGrant(World world, GameData data)
    {
        var table =
            (SectionTable<JobEntry>)data.Tables.AsValueEnumerable().First(static t => t.Shape.Type == typeof(JobEntry));
        foreach (var (_, _, key, _) in world.Jobs)
        {
            if (table.TryIndex(key, out var entry) && table.Entries[entry].Grants is not null)
                return true;
        }
        return false;
    }

    // Decision 512: each job granting a trait, its component the granter, its entry's `grants` the trait's bit: given
    // and taken with the job at SpawnSystem's slot as a [Grants] is (decision 511). By the jobs' entries' order.
    private void AddJobGrants(List<(ulong Granter, int TagBit, int Trait, string Name)> grants)
    {
        var table = (SectionTable<JobEntry>)_tables[typeof(JobEntry)];
        foreach (var job in Jobs)
        {
            if (table.Entries[job.Entry].Grants is not { } granted)
                continue;
            // A trait with stats granted is refused by the data's check, at its line (JobEntry's): a job's grant is the data's.
            grants.Add((job.Component, -1, granted.Index, SavedLayout.NameOf(job.Type)));
        }
    }

    /// <summary>
    /// True when <paramref name="unit"/> holds the named trait <paramref name="trait"/> as conditions read it (decision
    /// 331): its own bits, its template's, or what its type passes down. Allocation-free, a few native calls: a command
    /// handler's check (<see cref="Assigning.CanTake{T}"/>), never a pass over every unit.
    /// </summary>
    internal bool Holds(World world, Entity unit, int trait)
    {
        Span<ulong> own = stackalloc ulong[Bits.Own.Words];
        if (world.HasWords(unit, Bits.Own))
        {
            world.GetWords(unit, Bits.Own, own);
            if (TraitBits.Test(own, trait))
                return true;
        }
        Span<ulong> template = stackalloc ulong[Bits.Template.Words];
        if (world.HasWords(unit, Bits.Template))
        {
            world.GetWords(unit, Bits.Template, template);
            if (TraitBits.Test(template, trait))
                return true;
        }
        if (!TryEntryOf(world, unit, out var entry) || !_companions.TryGetValue(entry.Section, out var made))
            return false;
        Span<ulong> passed = stackalloc ulong[Companions.Passed.Words];
        world.GetWords(made[entry.Index], Companions.Passed, passed);
        return TraitBits.Test(passed[..TraitBits.WordsFor(Bits.TraitCount)], trait);
    }
}
