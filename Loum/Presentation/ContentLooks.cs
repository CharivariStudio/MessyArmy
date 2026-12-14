using System.Globalization;
using Loum.Authoring;
using Loum.Ecs;
using Loum.Presentation.Looks;

namespace Loum.Presentation;

/// <summary>
/// What the data's entries show, read once as the session starts: each template, an entry units are spawned from or
/// one above it in an <c>is</c> chain (a unit type, its faction, its family), with the template above it and its
/// <c>look</c>'s colors; and the jobs, each one's kind and look. Each template is a number from 0 below
/// <see cref="Count"/>, the number an entity holds in <see cref="Snapshot.Templates"/> and an <see cref="EntryOf"/>
/// answers with: <see cref="TemplateOf{T}"/> gives an entry's number, <see cref="Entry"/> a number's entry. Take it from
/// the session's <see cref="SimSession.Looks"/>, and draw from what it says, never from a test of which entry a unit
/// is.
/// </summary>
/// <remarks>Decision 97, #104; "Presenters" in Docs/Architecture.md.</remarks>
public sealed class ContentLooks
{
    /// <summary>
    /// No template, or no job: above the top of a chain (<see cref="ParentOf"/>), an entity made from no entry
    /// (<see cref="Snapshot.Templates"/>), a job the data hasn't (<see cref="JobKind"/>).
    /// </summary>
    public const int None = -1;

    private readonly int[] _parents;
    private readonly LookId[] _entries; // each template's section and key
    private readonly Dictionary<string, LookColor>[] _colors;
    private readonly IReadOnlyList<string> _jobs; // decision 512: each job's key, by its kind

    /// <summary>The looks of every prefab of <paramref name="data"/>, numbered in <paramref name="prefabs"/>' order.</summary>
    internal ContentLooks(GameData data, List<(string Section, int Index, Entity Prefab, Entity Base)> prefabs)
    {
        Templates = new Dictionary<Entity, int>(prefabs.Count);
        for (var t = 0; t < prefabs.Count; t++)
            Templates.Add(prefabs[t].Prefab, t);
        _parents = new int[prefabs.Count];
        _entries = new LookId[prefabs.Count];
        _colors = new Dictionary<string, LookColor>[prefabs.Count];
        _jobs = [.. data.Ids<JobEntry>().ToArray().AsValueEnumerable().Select(data.Key)];
        for (var t = 0; t < prefabs.Count; t++)
        {
            var (section, index, _, @base) = prefabs[t];
            _parents[t] = !@base.IsNone && Templates.TryGetValue(@base, out var parent) ? parent : None;
            _entries[t] = new LookId(section, KeyOf(data, section, index));
            _colors[t] = new Dictionary<string, LookColor>(StringComparer.Ordinal);
            foreach (var look in data.Looks.Of(section, index))
            {
                if (look.Type == LookType.Color)
                    _colors[t].Add(look.Field, LookColor.Parse(look.Value));
            }
        }
    }

    /// <summary>Each template's number, by its prefab: what the template channel holds.</summary>
    internal Dictionary<Entity, int> Templates { get; }

    /// <summary>How many templates the data has: each is a number from 0 below it.</summary>
    public int Count => _parents.Length;

    /// <summary>
    /// The number of the template <paramref name="entry"/> names, <c>Looks.TemplateOf(Buildings.Warehouse)</c>: what
    /// <see cref="Snapshot.Templates"/> holds for an entity made from it, and what an <see cref="EntryOf"/> answers
    /// with. <see cref="None"/> when the entry is no template, neither one an entity is made from nor one above it in an
    /// <c>is</c> chain, or one this data hasn't.
    /// </summary>
    /// <remarks>#382.</remarks>
    /// <typeparam name="T">The entry's section.</typeparam>
    /// <param name="entry">The entry's handle the bake writes: <c>Buildings.Warehouse</c>, say.</param>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    public int TemplateOf<T>(EntryKey<T> entry)
        where T : struct, ISectionData<T>
    {
        var named = LookId.Of(entry); // throws on a null
        for (var template = 0; template < _entries.Length; template++)
        {
            if (_entries[template] == named)
                return template;
        }
        return None;
    }

    /// <summary>
    /// The entry the template <paramref name="template"/> is, its section and key in the data, <c>buildings</c> and
    /// <c>warehouse</c>: the names its look goes by too.
    /// </summary>
    /// <remarks>#382.</remarks>
    /// <param name="template">The template's number, from 0 below <see cref="Count"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">No template has that number.</exception>
    public LookId Entry(int template) => _entries[Checked(template)];

    /// <summary>
    /// The template above <paramref name="template"/> in its <c>is</c> chain: a unit type's faction, a faction's
    /// family; <see cref="None"/> for one at the top. Climb it to find the faction a unit's color comes from, say.
    /// </summary>
    /// <param name="template">The template's number, from 0 below <see cref="Count"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">No template has that number.</exception>
    public int ParentOf(int template) => _parents[Checked(template)];

    /// <summary>
    /// The color field <paramref name="field"/> of the template's own <c>look</c> in the data; false when its look has
    /// no such field. Its parents' looks aren't read: which template's look to show is the presenter's choice.
    /// </summary>
    /// <param name="template">The template's number, from 0 below <see cref="Count"/>.</param>
    /// <param name="field">The look's field, as the data names it: <c>color</c>.</param>
    /// <param name="color">The color, when the look has it; the default otherwise.</param>
    /// <returns>Whether the template's look has that color field.</returns>
    /// <exception cref="ArgumentOutOfRangeException">No template has that number.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="field"/> is null.</exception>
    public bool TryColor(int template, string field, out LookColor color) =>
        _colors[Checked(template)].TryGetValue(field, out color);

    /// <summary>
    /// The kind of the job <paramref name="job"/> names: the number <see cref="Snapshot.Jobs"/>,
    /// <see cref="Snapshot.JobsStarted"/> and <see cref="Snapshot.JobsEnded"/> hold for it. <see cref="None"/> when
    /// this data has no such job.
    /// </summary>
    /// <remarks>Decision 512.</remarks>
    /// <param name="job">The job's handle the bake writes: <c>Jobs.Build</c>, say.</param>
    /// <exception cref="ArgumentNullException"><paramref name="job"/> is null.</exception>
    public int JobKind(EntryKey<JobEntry> job)
    {
        ArgumentNullException.ThrowIfNull(job);
        for (var kind = 0; kind < _jobs.Count; kind++)
        {
            if (_jobs[kind] == job.Key)
                return kind;
        }
        return None;
    }

    /// <summary>
    /// The look of the job of kind <paramref name="kind"/>, its name, description and icon in the data: the job's
    /// section and key, <c>jobs</c> and <c>build</c>, say.
    /// </summary>
    /// <remarks>Decision 512.</remarks>
    /// <param name="kind">The job's kind, as <see cref="JobKind"/> gives it.</param>
    /// <exception cref="ArgumentOutOfRangeException">No job has that kind.</exception>
    public LookId JobLook(int kind) =>
        (uint)kind < (uint)_jobs.Count
            ? new LookId(JobEntry.Section.Key, _jobs[kind])
            : throw new ArgumentOutOfRangeException(nameof(kind), kind, "No job has that kind.");

    // The key of entry `index` of the section keyed `section`: a prefab's, which the data made.
    private static string KeyOf(GameData data, string section, int index)
    {
        foreach (var table in data.Tables)
        {
            if (table.Shape.Key == section)
                return table.Keys[index];
        }
        throw new InvalidOperationException($"The data has no section `{section}`, which a prefab was made from.");
    }

    private int Checked(int template) =>
        (uint)template < (uint)_parents.Length
            ? template
            : throw new ArgumentOutOfRangeException(nameof(template), template, "No template has that number.");
}

/// <summary>
/// A color of an entry's look, as the data writes it, <c>"#5A8C3C"</c>: 0 to 255 a channel, opaque. Read one with
/// <see cref="ContentLooks.TryColor"/>, and divide each channel by 255 for an engine that takes them from 0 to 1.
/// </summary>
/// <remarks>Decision 97.</remarks>
/// <param name="Red">The red channel, 0 to 255.</param>
/// <param name="Green">The green channel, 0 to 255.</param>
/// <param name="Blue">The blue channel, 0 to 255.</param>
public readonly record struct LookColor(byte Red, byte Green, byte Blue)
{
    /// <summary>Reads <c>#RRGGBB</c>, the one form the data's check lets through.</summary>
    internal static LookColor Parse(string text) => new(Channel(text, 1), Channel(text, 3), Channel(text, 5));

    private static byte Channel(string text, int at) =>
        byte.Parse(text.AsSpan(at, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
}
