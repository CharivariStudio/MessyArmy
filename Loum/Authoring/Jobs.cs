namespace Loum.Authoring;

/// <summary>
/// A job (decision 512): what a unit holds while the player has it build a site or work a building, one at a time.
/// Loum's own section, as <c>traits:</c> is, its entries keyed by the job's kind, which the events and the snapshot
/// carry: <c>jobs: { look_schema: {...}, types: { build: { look: {...}, requires: [ builder ], grants: building } } }</c>.
/// The game's code ties a component to its entry, <c>[State, Job(Jobs.Build)] record struct BuildJob(...) : IJob</c>,
/// the handle a constant the bake writes into the game's committed file beside the trait components (decision 511); a
/// component without its entry, or an entry without its component, is refused when the sim is built. A job's entry
/// has no prefab and no traits of its own: nothing spawns from it.
/// </summary>
[SectionData("jobs")]
public partial struct JobEntry
{
    /// <summary>The section's shape, for Loum's own code.</summary>
    internal static SectionShape Section => Of<JobEntry>();

    private static SectionShape<T> Of<T>()
        where T : struct, ISectionData<T> => T.Shape;

    /// <summary>
    /// The named traits a unit must hold to take the job (<c>requires: [ builder ]</c>): what the sim's
    /// <c>CanTake</c> asks, and what a presenter narrows its list of available units by. None when unwritten: any
    /// unit may take it.
    /// </summary>
    public IdList<TraitEntry>? Requires;

    /// <summary>
    /// The named trait a unit holds while on the job (<c>grants: building</c>): its modifiers, and
    /// <c>when: { has: building }</c>, with it, given and taken with the job as a component's <c>[Grants]</c> is
    /// (decision 511). Two jobs may grant the same one. A trait with stats, or one including such a trait, isn't
    /// granted for now: its columns would come and go in play.
    /// </summary>
    public Id<TraitEntry>? Grants;

    /// <summary>
    /// The layer the job is held on (decision 513), one of <c>jobs.layers</c> (<c>layer: task</c>): a unit holds at most
    /// one job per layer, the highest it holds active, those under it paused; an assignment replaces the job on its own
    /// layer only.
    /// </summary>
    public string Layer;

    // Decision 511's rule for a granted trait, said at the data's line: the data's own rule, which the sim doesn't check
    // again (decision 512).
    private static void Check(in JobEntry job, Id<JobEntry> self, DataCheck check)
    {
        var data = check.Data;
        // Decision 513: a job is held on one of the layers `jobs.layers` declares.
        if (!data.JobLayers.AsValueEnumerable().Contains(job.Layer))
        {
            check.Error(
                nameof(Layer),
                data.JobLayers.Count == 0
                    ? $"`jobs.{data.Key(self)}` is held on the layer `{job.Layer}`, but `jobs:` declares no layers: write them beside `types:`, top first, `jobs: {{ layers: [ need, task ] }}` (decision 513)."
                    : $"`jobs.{data.Key(self)}` is held on the layer `{job.Layer}`, which `jobs.layers` doesn't declare: one of {data.JobLayers.AsValueEnumerable().Select(static l => $"`{l}`").JoinToString(", ")} (decision 513)."
            );
        }
        if (job.Grants is not { } granted)
            return;
        foreach (var trait in data.Reached(granted.Index))
        {
            if (data.DeclaredStats(trait).Count == 0)
                continue;
            var name = data.Key(granted);
            var with = data.KeyAt(typeof(TraitEntry), trait);
            check.Error(
                nameof(Grants),
                trait == granted.Index
                    ? $"`jobs.{data.Key(self)}` grants `{name}`, a trait with stats: a granted trait's columns would come and go in play, so a trait with stats isn't granted for now (decision 511). Grant a trait without stats, or give `{name}` to the units that need it through their template."
                    : $"`jobs.{data.Key(self)}` grants `{name}`, which includes `{with}`, a trait with stats: a granted trait's columns would come and go in play, so a trait with stats isn't granted for now (decision 511). Take `{with}` out of what `{name}` includes, or give it to the units that need it through their template."
            );
            return;
        }
    }
}

/// <summary>
/// The job layers (decision 513): <c>jobs: { layers: [ need, task ] }</c>, each a layer a unit holds at most one job
/// on, top first, the highest it holds active. Each game orders its own; the handles' tool writes a bit tag per layer,
/// <c>Active.Task</c>, which a job system's query takes.
/// </summary>
internal static class JobLayerKeys
{
    /// <summary>The class of the layers' handles, the tags a job system's query takes: <c>Active.Task</c>.</summary>
    public const string HandlesClass = "Active";

    /// <summary>
    /// Each job's <c>layer</c> as written, in the order of the jobs' ids, empty for one that writes none or not a key:
    /// what the handles' tool marks each job's handle with (<c>[HeldOn]</c>), read before the game compiles. The full
    /// load says what's wrong at its line.
    /// </summary>
    public static string[] OfKinds(DataSet set) =>
        [
            .. set.Entries(JobEntry.Section.Key)
                .AsValueEnumerable()
                .Select(static entry =>
                    entry.Fields.Get(LayerKey) is DataValue { IsNull: false } layer ? layer.Text : ""
                ),
        ];

    // A job entry's own key naming its layer.
    private const string LayerKey = "layer";

    /// <summary>The most layers a game declares: a unit's are held as a mask's bits (Assigning), one word.</summary>
    public const int Most = 64;

    /// <summary>
    /// The layers <paramref name="layers"/> writes, top first, each said wrong at its place: a list of snake_case
    /// keys, each once, each a handle C# can name. The others are kept.
    /// </summary>
    public static string[] Read(DataValue key, DataNode layers, Diagnostics diagnostics)
    {
        if (layers is DataValue { IsNull: true })
            return [];
        if (layers is not DataList list)
        {
            diagnostics.Error(
                layers.Range,
                $"`{JobEntry.Section.Key}.{key.Text}` is a list of the layers, top first: `{key.Text}: [ need, task ]` (decision 513)."
            );
            return [];
        }
        var read = new List<string>(list.Items.Count);
        foreach (var item in list.Items)
        {
            if (item is not DataValue { IsNull: false } layer)
            {
                diagnostics.Error(item.Range, "A job layer is a key, `task` (decision 513).");
                continue;
            }
            if (!DataKeys.IsSnakeCase(layer.Text))
            {
                diagnostics.Error(layer.Range, DataKeys.Refusal(layer.Text));
                continue;
            }
            if (DataKeys.HandleRefusal("active", layer.Text, "layer") is { } refusal)
            {
                diagnostics.Error(layer.Range, refusal);
                continue;
            }
            if (read.Contains(layer.Text))
            {
                diagnostics.Error(
                    layer.Range,
                    $"The job layer `{layer.Text}` is declared twice: each layer once (decision 513)."
                );
                continue;
            }
            read.Add(layer.Text);
        }
        if (read.Count > Most)
        {
            diagnostics.Error(
                list.Range,
                $"`{JobEntry.Section.Key}.{key.Text}` declares {read.Count} layers: {Most} at most, a unit's held as a mask's bits (decision 513)."
            );
        }
        return [.. read];
    }
}
