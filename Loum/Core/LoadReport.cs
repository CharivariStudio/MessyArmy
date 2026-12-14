namespace Loum.Core;

/// <summary>What a matching load did with something a save and the build don't hold alike (s5a, decisions 376, 378 and 388).</summary>
public enum LoadChange
{
    /// <summary>The save holds it and the build doesn't: what it held is gone from the loaded sim.</summary>
    Dropped = 1,

    /// <summary>Both hold it, at another place: moved by its name.</summary>
    Remapped,

    /// <summary>The build holds it and the save doesn't: it starts as a new unit's would (decision 397).</summary>
    New,

    /// <summary>
    /// Both hold it, but what the save held breaks a rule of this build or data: the game's system that keeps the rule
    /// put it right once the save was written over the sim (<see cref="ILoadRepair"/>), a unit off a map grown smaller
    /// moved back onto it.
    /// </summary>
    Repaired,
}

/// <summary>What a <see cref="LoadNote"/> is about, which says what its <see cref="LoadNote.Key"/> names.</summary>
public enum LoadItem
{
    /// <summary>An assembly of the build, by name: another version, or one the save's build hadn't (decision 376).</summary>
    Build = 1,

    /// <summary>A system, by its type's full name: its random stream (decision 388).</summary>
    System,

    /// <summary>An event reader: the kind it reads, of the system <see cref="LoadNote.Of"/> names (decision 388).</summary>
    Reader,

    /// <summary>
    /// A saved component, every field of it, or a tag or a relationship, every pair of it: by its name in a save (decision
    /// 376). A <see cref="LoadChange.Repaired"/> one is <see cref="LoadNote.Of"/> what the rule its system keeps names,
    /// the game's to say.
    /// </summary>
    Component,

    /// <summary>A field, by its name, of the component or event kind <see cref="LoadNote.Of"/> names (decision 376).</summary>
    Field,

    /// <summary>A bit of a unit's or a template's words, by its saved name (decisions 378 and 391), whichever components hold it.</summary>
    Bit,

    /// <summary>
    /// An entity the build makes, by its saved name (decision 392): <c>prefab beasts.cub</c>, <c>key traits.calm.value</c>
    /// (a stat, with its columns), <c>gauge traits.calm.value</c>, a stack's <c>source</c>.
    /// </summary>
    Name,

    /// <summary>A zone, by its trait's key, of the gauge <see cref="LoadNote.Of"/> names by its stat (decision 398).</summary>
    Zone,

    /// <summary>An effect, by its identity (decision 391).</summary>
    Effect,

    /// <summary>A key a <c>Ref</c> points at, of the data struct <see cref="LoadNote.Of"/> names (decision 394).</summary>
    Key,

    /// <summary>An event kind, by its name in a save: every event of it (decision 398).</summary>
    EventKind,

    /// <summary>Events of the kind <see cref="LoadNote.Key"/> names, dropped for the zone, effect or key <see cref="LoadNote.Of"/> names, gone (decision 398).</summary>
    Event,

    /// <summary>
    /// What a template gives its units (decision 423): a component (<c>Loum::Ecs::StatValue of key traits.pride.value</c>),
    /// a tag or a relationship's pair, by name, of the template <see cref="LoadNote.Of"/> names: new to it, kept as the
    /// spawn gave it; or no longer given, taken off the units holding it.
    /// </summary>
    Given,

    /// <summary>
    /// A template gone from the data, by its key, every unit of it removed by a <c>Dev</c> load (decision 396), the
    /// note's count how many: the warning a hot reload prints. Only a dev build's load notes it; a player's refuses.
    /// </summary>
    Template,

    /// <summary>
    /// The tables a map's routes depend on (decision 428): built again, they don't hash to what the save holds of
    /// them, the note's key saying which map and kind and both hashes. <see cref="LoadChange.Remapped"/>, the warning a
    /// <c>Dev</c> load prints where a load of the same build and data refuses the save; a walker asking its way on may
    /// then be told another. <see cref="LoadChange.New"/>, a load across a data edit, a cost or a footprint changed say:
    /// said, never refused (decision 449).
    /// </summary>
    MapTables,

    /// <summary>
    /// A table a game's system saves (decision 449), by its row's name in a save: <see cref="LoadChange.Dropped"/>, the
    /// save holds it and no system of the build saves it, the count its rows; <see cref="LoadChange.New"/>, a system
    /// saves it and the save holds none, one of an earlier format say, so the system made it as a new sim does.
    /// </summary>
    Table,

    /// <summary>
    /// Rows of the table <see cref="LoadNote.Of"/> names, by its row's name, that pointed at the key
    /// <see cref="LoadNote.Key"/> names, gone from the data (decision 449): a <c>SaveCheck.Dev</c> load made it
    /// none, the count how many rows, and the table's system says what none becomes. The warning a hot reload prints; a
    /// player's load refuses (<see cref="SaveRefusal.KeyRemoved"/>).
    /// </summary>
    TableRows,

    /// <summary>
    /// Waiting commands of the kind <see cref="LoadNote.Of"/> names in the command log (decision 414, #304), that pointed at the
    /// key <see cref="LoadNote.Key"/> names, gone from the data: a <c>SaveCheck.Dev</c> load made it none, the count how
    /// many commands, as it does a table's rows; a player's load refuses (<see cref="SaveRefusal.KeyRemoved"/>).
    /// </summary>
    CommandRows,

    /// <summary>
    /// A command kind, by its name in the command log (decision 414's amendment, #304): <see cref="LoadChange.Dropped"/>,
    /// the save's commands of it waiting for the next tick dropped, no system of the build handling it any more (renamed or
    /// removed by an update), the count how many. A matching load only: it reads no command that ran.
    /// </summary>
    Command,
}

/// <summary>
/// One line of a matching load's report (s5a step 9): typed values and keys, never a sentence, so a presenter
/// translates it. Each line once, in the order the load met it.
/// </summary>
/// <param name="Change">What the load did.</param>
/// <param name="Item">What it's about.</param>
/// <param name="Key">Its name, as <see cref="Item"/> says.</param>
/// <param name="Of">What it belongs to, as <see cref="Item"/> says; null for nothing.</param>
/// <param name="Count">
/// How many of the save's rows, values or events it covers (decision 424): units that held a bit or a column dropped,
/// values a zone, key or entity gone was in, events dropped; 0 for what no row holds, a system or a field new say.
/// </param>
public readonly record struct LoadNote(LoadChange Change, LoadItem Item, string Key, string? Of = null, long Count = 0);

/// <summary>
/// A system that puts right what a save holds and its rules no longer allow, once a tolerant load across another build
/// or other data has written it over the sim (<see cref="SaveCheck.Tolerant"/>): a unit standing on a tile a data edit
/// made one it can't cross. The game's rule, the game's repair; Loum only calls it and reports it.
/// </summary>
public interface ILoadRepair
{
    /// <summary>
    /// Puts right what breaks the system's rules, and says it in <paramref name="repairs"/>: called once, on the sim's
    /// thread, after the save is written over the sim and before its derived columns are computed again, on a load that
    /// matched by name what another build or other data wrote, never on a load of the same, whose checksum must hold.
    /// No tick runs in it, and nothing it does is an event. It changes the values of the units the load made, and
    /// spawns or despawns none: the load counted the room of what it builds before building it. Their derived columns
    /// are stale inside it, holding what the spawn gave until the load computes them again once every repair has run,
    /// so it reads what a save holds and the data gives ([State] and [Fixed]), never a [Derived]. What it throws comes
    /// out of the load as it is, the sim disposed: the game's bug, never a refusal of the file.
    /// </summary>
    /// <param name="repairs">Where it says what it put right, for the load's report.</param>
    void Repair(LoadRepairs repairs);
}

/// <summary>What the <see cref="ILoadRepair"/> systems of a load put right: lines of its <see cref="SimLoad.Report"/>.</summary>
public sealed class LoadRepairs
{
    private readonly List<LoadNote> _notes = [];

    /// <summary>A load's repairs, none said yet.</summary>
    /// <param name="routesKept">Whether every map's route tables are the save's (decision 475, <see cref="RoutesKept"/>).</param>
    internal LoadRepairs(bool routesKept = false) => RoutesKept = routesKept;

    /// <summary>
    /// True when every map's route tables are the save's (decision 475): each kind's tables hash as the save says the
    /// run that wrote it built them (decision 428), so the edit changed no cost, no sub-tile a footprint blocks, and no
    /// piece, portal or edge of the routes. The hash doesn't cover a map object's shape itself: a shape moved or grown
    /// that flips no sub-tile keeps it, so a repair that keeps what a save holds still tests its lines against the
    /// shapes. False when one differs, or a map's search keeps no tables (JPSW, decision 433), whose hash tells
    /// nothing.
    /// </summary>
    public bool RoutesKept { get; }

    /// <summary>The lines, in the order said, one per component and what it's of.</summary>
    internal IReadOnlyList<LoadNote> Notes => _notes;

    /// <summary>
    /// Says that <paramref name="count"/> units' <typeparamref name="T"/> was put right, for the rule
    /// <paramref name="of"/> names: a <see cref="LoadChange.Repaired"/> <see cref="LoadItem.Component"/> line keyed by
    /// the component's name in a save. Said again for the same, it adds to that line's count.
    /// </summary>
    /// <typeparam name="T">The component the repair changed.</typeparam>
    /// <param name="of">What the rule names, the game's to say (a kind of movement); null for nothing.</param>
    /// <param name="count">How many units, 1 or more.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is below 1.</exception>
    public void Repaired<T>(string? of, long count)
        where T : unmanaged
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        var key = Ecs.SavedLayout.NameOf(typeof(T));
        for (var i = 0; i < _notes.Count; i++)
        {
            if (_notes[i].Key == key && _notes[i].Of == of)
            {
                _notes[i] = _notes[i] with { Count = _notes[i].Count + count };
                return;
            }
        }
        _notes.Add(new LoadNote(LoadChange.Repaired, LoadItem.Component, key, of, count));
    }
}
