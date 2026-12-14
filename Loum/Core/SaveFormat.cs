using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>Why a file can't be read as a save: a typed value, for the presenter to translate (decision 383).</summary>
public enum SaveRefusal
{
    /// <summary>The file can't be opened or read: it isn't a regular file, or the system refuses it.</summary>
    Unreadable = 1,

    /// <summary>The file doesn't start as a save does.</summary>
    NotASave,

    /// <summary>The file was written by a newer build (decision 376).</summary>
    NewerFormat,

    /// <summary>The file is shorter than it says it is.</summary>
    Truncated,

    /// <summary>The file is longer than it says it is.</summary>
    TooLong,

    /// <summary>The header's hash doesn't match, or what it says doesn't hold together.</summary>
    HeaderCorrupt,

    /// <summary>The checksum at the file's end doesn't match: a byte was altered.</summary>
    ChecksumMismatch,

    /// <summary>A block doesn't decompress, or what it holds isn't what the header says.</summary>
    BlockCorrupt,

    /// <summary>
    /// Its rows hold more than this machine's memory (decision 408), refused before anything is read or built; or reading
    /// it ran out of memory: the machine lacks it, whatever the file is.
    /// </summary>
    TooLarge,

    /// <summary>A load's: another build wrote it (decision 376), Loum's or the game's assembly at another version.</summary>
    OtherBuild,

    /// <summary>
    /// A load's: it was played on other data (decision 376), its content hash another, which a strict load refuses. A
    /// matching load refuses it only for what nothing decides yet how to match, <see cref="SimLoad.Subject"/> naming it.
    /// </summary>
    OtherData,

    /// <summary>
    /// A load's (decision 388): a system it holds a stream or a reader of has no match among the sim's, or the sim has one
    /// it holds none of; <see cref="SimLoad.Subject"/> names the system.
    /// </summary>
    UnmatchedSystem,

    /// <summary>A load's (decision 407): the sim it built doesn't give the checksum the file says, though the file is whole.</summary>
    ValuesMismatch,

    /// <summary>
    /// A matching load's (decision 381): a template the save holds is gone from the data, and no renames log says what it
    /// became; <see cref="SimLoad.Subject"/> names its key, which carries its owner.
    /// </summary>
    TemplateRemoved,

    /// <summary>
    /// A matching load's (decision 421): a saved component or event kind changed what its values mean, which only a
    /// migration reads. <see cref="SimLoad.Subject"/> names it; <see cref="SimLoad.Field"/> names the field whose kind
    /// changed, null when its version did; <see cref="SimLoad.Saved"/> and <see cref="SimLoad.Built"/> say both versions,
    /// both kinds, or both marks.
    /// </summary>
    ComponentChanged,

    /// <summary>
    /// A load's (decision 449): a game's system refused the save it was handed at setup, for what breaks its rules, a
    /// table that can't be its map say: <see cref="SimLoad.Subject"/> names the system, <see cref="SimLoad.Field"/> its
    /// reason, a key the game's.
    /// </summary>
    SystemRefused,

    /// <summary>
    /// A tolerant load's (decision 449): a row of a saved table points at a key gone from the data, as a template gone
    /// refuses one (decision 381); <see cref="SimLoad.Subject"/> names the key, <see cref="SimLoad.Field"/> the table's
    /// row. A <c>SaveCheck.Dev</c> load makes it none instead, and says how many rows, the system saying what none
    /// becomes.
    /// </summary>
    KeyRemoved,

    /// <summary>
    /// The file was written in an earlier format than this build reads, as <see cref="NewerFormat"/> is a later one:
    /// before a first release, an older save is simply refused (decisions 390 and 423).
    /// </summary>
    OlderFormat,

    /// <summary>
    /// A load's (decision 428): the tables a map's routes depend on, built again from the map, don't hash to what the
    /// save holds of them, though the build and the data are the save's: another map, another search
    /// (<see cref="Search"/>), or a build whose tables differ. <see cref="SimLoad.Subject"/> says which map and kind,
    /// and both hashes.
    /// </summary>
    MapTablesMismatch,

    /// <summary>
    /// A plain load's (the same build and data) or a replay's (decision 414, #304): the save's command log holds a command
    /// of a kind no system of this build handles, which only a forged file does; a matching load drops what waited of one
    /// (<see cref="LoadItem.Command"/>). <see cref="SimLoad.Subject"/> names the kind, as the command catalogue does.
    /// </summary>
    UnknownCommand,

    /// <summary>
    /// A replay's (decision 414, #304): the save's history doesn't start at tick 0, a load across another build or other
    /// data, or of a save from before the command log, having begun it, so its earlier commands are lost and its start
    /// unknown.
    /// </summary>
    NoHistory,
}

/// <summary>What a save's group of rows is (decisions 392 and 394).</summary>
internal enum SaveGroupKind : byte
{
    /// <summary>Units of one template: a <see cref="SimId"/> and a prefab.</summary>
    Unit,

    /// <summary>An entity from no template.</summary>
    Plain,

    /// <summary>A template's companion, by its key.</summary>
    Companion,

    /// <summary>A template's prefab, by its key: its <c>[SharedState]</c> only, spawning giving the rest.</summary>
    Prefab,

    /// <summary>The sim's own entity (decision 386).</summary>
    Sim,
}

/// <summary>One compressed block, its place counted from the first block.</summary>
/// <param name="Offset">Its first byte, after the header's hash.</param>
/// <param name="Size">Its bytes in the file.</param>
/// <param name="RawSize">Its bytes once decompressed: a whole number of rows.</param>
internal readonly record struct SaveBlockEntry(long Offset, long Size, long RawSize);

/// <summary>A column: one component, or one pair of it, over the rows holding it; a sparse component's pairs share one (decision 403).</summary>
/// <param name="Component">Its place among the header's components.</param>
/// <param name="Target">Its pair's target as a cell (decision 392), 0 for no pair; 0 for a sparse column, whose rows say theirs.</param>
/// <param name="Sparse">True for one in no table: three chunks of as many rows, strictly ascending by target's cell, then holder's.</param>
/// <param name="Rows">Its rows.</param>
/// <param name="Targets">A sparse column's rows' targets' cells' blocks, 0 for no target; none for any other.</param>
/// <param name="Blocks">Its rows' blocks; a sparse column's holders' cells'.</param>
/// <param name="Values">A sparse column's values' blocks; none for any other.</param>
internal sealed record SaveColumnEntry(
    int Component,
    long Target,
    bool Sparse,
    long Rows,
    IReadOnlyList<SaveBlockEntry> Targets,
    IReadOnlyList<SaveBlockEntry> Blocks,
    IReadOnlyList<SaveBlockEntry> Values
);

/// <summary>A group of rows: one Flecs table, by what it is (decision 392); a prefab is a group of its own.</summary>
/// <param name="Kind">What its rows are.</param>
/// <param name="Template">A unit group's prefab as a cell; 0 for any other.</param>
/// <param name="Tags">Its tags, as places among the header's.</param>
/// <param name="Relationships">Its relationships, each a place among the header's and its target as a cell.</param>
/// <param name="Rows">Its rows.</param>
/// <param name="RowCells">Each row's cell when it has no <see cref="SimId"/> column to say it; none otherwise.</param>
/// <param name="Columns">The columns holding it, as places among the header's, ascending.</param>
internal sealed record SaveGroupEntry(
    SaveGroupKind Kind,
    long Template,
    IReadOnlyList<int> Tags,
    IReadOnlyList<(int Relationship, long Target)> Relationships,
    long Rows,
    IReadOnlyList<long> RowCells,
    IReadOnlyList<int> Columns
);

/// <summary>
/// What a template gave its units at the save (decision 423): the ids a spawn of it held then that a save says, so a load
/// on edited data tells what play took off a unit from what the template no longer gives, or gives anew.
/// </summary>
/// <param name="Template">Its prefab as a cell.</param>
/// <param name="Columns">Its [State] components, each a place among the header's and its pair's target as a cell, 0 for none; ascending.</param>
/// <param name="Tags">Its tags, as places among the header's, ascending.</param>
/// <param name="Relationships">Its named relationships' pairs, each a place among the header's and its target as a cell, ascending.</param>
internal sealed record SaveTemplateEntry(
    long Template,
    IReadOnlyList<(int Component, long Target)> Columns,
    IReadOnlyList<int> Tags,
    IReadOnlyList<(int Relationship, long Target)> Relationships
);

/// <summary>One kind's events (decision 162).</summary>
/// <param name="Kind">Its place among the header's event kinds.</param>
/// <param name="First">The sequence number of its first row.</param>
/// <param name="ThisTick">Where the last tick run's events start among its rows.</param>
/// <param name="Rows">Its rows.</param>
/// <param name="Blocks">Their blocks.</param>
internal sealed record SaveEventEntry(
    int Kind,
    long First,
    long ThisTick,
    long Rows,
    IReadOnlyList<SaveBlockEntry> Blocks
);

/// <summary>A table a game's system saved (decision 449): its row's field list, its rows and its blocks.</summary>
/// <param name="Layout">Its row's field list, by which a load matches it, its name the row type's.</param>
/// <param name="Rows">Its rows.</param>
/// <param name="Width">Rows a line, from 1: a grid's side, 1 for a list.</param>
/// <param name="Hash">An XXH64 of its rows' bytes, as written: what <c>save info</c> prints, from the header alone.</param>
/// <param name="Blocks">Its rows' blocks.</param>
internal sealed record SaveTableEntry(
    SavedLayout Layout,
    long Rows,
    int Width,
    ulong Hash,
    IReadOnlyList<SaveBlockEntry> Blocks
);

/// <summary>A random stream by its system's type, and where it is (decision 62).</summary>
internal readonly record struct SaveStreamEntry(string System, ulong Block, uint Word);

/// <summary>An event reader by its system's type and its kind, and where it is (decision 162).</summary>
internal readonly record struct SaveReaderEntry(string System, string Kind, long Seen);

/// <summary>
/// A player who sent a command, and the sequence number its next one gets (decision 414's note, #108): sim state, so a
/// load stamps on from where the save left off, and a <see cref="CommandRejected"/> after it names what the run that
/// never saved would. The commands waiting are the command log's (<see cref="SaveLogEntry"/>, #304).
/// </summary>
internal readonly record struct SaveSequenceEntry(int Player, long Next);

/// <summary>One spawn of the start a sim was made from (decision 77), as a save records it: by keys, so a replay holds even if the data's <c>recruits</c> change.</summary>
/// <param name="Section">Its section's key: <c>units</c>.</param>
/// <param name="Entry">Its entry's key: <c>grunt</c>.</param>
/// <param name="Count">How many, 1 or more.</param>
internal readonly record struct SaveStartEntry(string Section, string Entry, long Count);

/// <summary>A command kind of a save's command log (decision 414, #304): its field list, by its name, and its rows.</summary>
/// <param name="Layout">Its field list, its name the catalogue's: <c>move_unit</c>.</param>
/// <param name="Rows">Its commands, ran and waiting, in the log's order.</param>
/// <param name="Blocks">Their blocks.</param>
internal sealed record SaveCommandKindEntry(SavedLayout Layout, long Rows, IReadOnlyList<SaveBlockEntry> Blocks);

/// <summary>
/// A save's command log (decision 414, #304), format 6: the start, then every command that ran since tick
/// <see cref="From"/>, then those waiting for the tick after the save's, each a stamp (<see cref="LoggedCommand"/>) and
/// a row of its kind. The checksum skips it all (decision 402).
/// </summary>
/// <param name="From">The tick its history starts after: 0 from the start; a load's tick, for a save of a sim loaded from one with no log or across another build or other data.</param>
/// <param name="Start">What the sim was made from, by keys; none when its history starts at a load.</param>
/// <param name="Commands">Its commands, ran and waiting.</param>
/// <param name="Pending">Of them, the last, waiting for the tick after the save's.</param>
/// <param name="FirstTick">The first ran's tick, 0 for none: what <c>save info</c> says from the header alone.</param>
/// <param name="LastTick">The last ran's tick, 0 for none.</param>
/// <param name="Stamps">Each command's stamp, <see cref="LoggedCommand.Size"/> bytes a row.</param>
/// <param name="Kinds">Each kind it names, by name.</param>
internal sealed record SaveLogEntry(
    long From,
    IReadOnlyList<SaveStartEntry> Start,
    long Commands,
    long Pending,
    long FirstTick,
    long LastTick,
    IReadOnlyList<SaveBlockEntry> Stamps,
    IReadOnlyList<SaveCommandKindEntry> Kinds
)
{
    /// <summary>A log holding nothing, from tick 0: what a save of format 5 or before is read as, its own history unknown.</summary>
    public static SaveLogEntry None { get; } = new(0, [], 0, 0, 0, 0, [], []);
}

/// <summary>A table a save holds (decision 449), as <c>save info</c> says it from the header alone.</summary>
/// <param name="Name">Its row's name in a save: <c>Messy::Game::TerrainTile</c>.</param>
/// <param name="Rows">Its rows.</param>
/// <param name="Width">Rows a line: a grid's side.</param>
/// <param name="Hash">An XXH64 of its rows' bytes.</param>
public readonly record struct SaveInfoTable(string Name, long Rows, int Width, ulong Hash);

/// <summary>An assembly of the build that wrote a save (decision 376).</summary>
/// <param name="Assembly">Its name.</param>
/// <param name="Version">Its informational version, which carries the commit.</param>
public readonly record struct SaveBuild(string Assembly, string Version);

/// <summary>A save's header: everything but the blocks. What <see cref="SaveFormat"/> writes and reads.</summary>
internal sealed record SaveHeader
{
    /// <summary>The format it's in: the file's, when it's read; what this build writes, when it's written.</summary>
    public int Format { get; init; } = SaveFormat.Version;

    /// <summary>The build that wrote it (decision 376).</summary>
    public required IReadOnlyList<SaveBuild> Builds { get; init; }

    /// <summary>The hash of the content it was played on (decision 376).</summary>
    public required ulong ContentHash { get; init; }

    /// <summary>That content's data version (decision 379).</summary>
    public required long DataVersion { get; init; }

    /// <summary>The mods it needs, in load order: none yet (decision 380).</summary>
    public required IReadOnlyList<string> Mods { get; init; }

    /// <summary>What its blocks were compressed with (decision 385).</summary>
    public required string Compression { get; init; }

    /// <summary>What every random stream comes from.</summary>
    public required ulong Seed { get; init; }

    /// <summary>The tick it was taken after.</summary>
    public required long Tick { get; init; }

    /// <summary>The checksum of what it holds (decision 384).</summary>
    public required ulong ValuesChecksum { get; init; }

    /// <summary>The whole file's length.</summary>
    public required long FileLength { get; init; }

    /// <summary>
    /// The hashes of the tables each map's routes depend on (decision 428), a map's kinds after another's in the
    /// order the systems made the maps (<see cref="Map.TablesHash"/>): 0 for a kind under a search that keeps none.
    /// Nothing else of a map's hierarchy is saved: a load builds it again and compares.
    /// </summary>
    public IReadOnlyList<ulong> MapTables { get; init; } = [];

    /// <summary>The table of keys its names read through (decision 399).</summary>
    public required IReadOnlyList<SavedKey> Keys { get; init; }

    /// <summary>Every tag a group's places say (decision 392).</summary>
    public required IReadOnlyList<string> Tags { get; init; }

    /// <summary>Every relationship a group's places say (decision 392).</summary>
    public required IReadOnlyList<string> Relationships { get; init; }

    /// <summary>The names a cell below 0 says, by place (decision 392).</summary>
    public required IReadOnlyList<SavedText> Entities { get; init; }

    /// <summary>How many dead references its cells number (decision 400).</summary>
    public required long DeadCount { get; init; }

    /// <summary>The effects a saved position says, by place (decision 395).</summary>
    public required IReadOnlyList<SavedText> Effects { get; init; }

    /// <summary>The gauges and their zones a saved position says, by place (decision 398).</summary>
    public required IReadOnlyList<SavedGauge> Gauges { get; init; }

    /// <summary>Each <c>Ref</c> target's keys, by place (decision 379).</summary>
    public required IReadOnlyList<SavedKeys> RefKeys { get; init; }

    /// <summary>What play invented.</summary>
    public required IReadOnlyList<string> Invented { get; init; }

    /// <summary>Every saved component's list.</summary>
    public required IReadOnlyList<SavedLayout> Components { get; init; }

    /// <summary>Every saved event kind's list.</summary>
    public required IReadOnlyList<SavedLayout> EventKinds { get; init; }

    /// <summary>Where each system's stream is.</summary>
    public required IReadOnlyList<SaveStreamEntry> Streams { get; init; }

    /// <summary>Where each event reader is.</summary>
    public required IReadOnlyList<SaveReaderEntry> Readers { get; init; }

    /// <summary>Each player's next sequence number, by player (#108).</summary>
    public required IReadOnlyList<SaveSequenceEntry> Sequences { get; init; }

    /// <summary>Each kind's events.</summary>
    public required IReadOnlyList<SaveEventEntry> Events { get; init; }

    /// <summary>Its groups of rows.</summary>
    public required IReadOnlyList<SaveGroupEntry> Groups { get; init; }

    /// <summary>What each template its units come from gave them at the save (decision 423), in its groups' order.</summary>
    public required IReadOnlyList<SaveTemplateEntry> Templates { get; init; }

    /// <summary>Its columns.</summary>
    public required IReadOnlyList<SaveColumnEntry> Columns { get; init; }

    /// <summary>The tables the game's systems saved (decision 449), by their rows' names: none before format 5.</summary>
    public IReadOnlyList<SaveTableEntry> Tables { get; init; } = [];

    /// <summary>The command log (decision 414, #304): <see cref="SaveLogEntry.None"/> before format 6.</summary>
    public SaveLogEntry Log { get; init; } = SaveLogEntry.None;
}

/// <summary>XXH64 over a stream of bytes, chained through fixed pieces, so how the bytes were handed over can't change the result.</summary>
internal sealed class ChainHash
{
    private const int Piece = 64 * 1024;
    private readonly byte[] _piece = new byte[Piece];
    private int _held;
    private ulong _seed;

    /// <summary>Adds bytes to the stream.</summary>
    public void Add(ReadOnlySpan<byte> bytes)
    {
        if (_held > 0)
        {
            var taken = Math.Min(Piece - _held, bytes.Length);
            bytes[..taken].CopyTo(_piece.AsSpan(_held));
            _held += taken;
            bytes = bytes[taken..];
            if (_held < Piece)
                return;
            _seed = SaveBlock.Hash(_piece, _seed);
            _held = 0;
        }
        while (bytes.Length >= Piece)
        {
            _seed = SaveBlock.Hash(bytes[..Piece], _seed);
            bytes = bytes[Piece..];
        }
        bytes.CopyTo(_piece);
        _held = bytes.Length;
    }

    /// <summary>Adds <paramref name="size"/> bytes of <paramref name="buffer"/>, from its start.</summary>
    public void Add(SaveBuffer buffer, long size)
    {
        var at = 0L;
        if (_held > 0)
        {
            var taken = (int)Math.Min(Piece - _held, size);
            buffer.Read(0, _piece.AsSpan(_held, taken));
            _held += taken;
            at = taken;
            if (_held < Piece)
                return;
            _seed = SaveBlock.Hash(_piece, _seed);
            _held = 0;
        }
        for (; size - at >= Piece; at += Piece)
            _seed = buffer.Hash(at, Piece, _seed);
        _held = (int)(size - at);
        buffer.Read(at, _piece.AsSpan(0, _held));
    }

    /// <summary>The hash of everything added: the stream can't go on after it.</summary>
    public ulong Finish()
    {
        if (_held > 0)
            _seed = SaveBlock.Hash(_piece.AsSpan(0, _held), _seed);
        _held = 0;
        return _seed;
    }
}

/// <summary>Thrown inside a header's reader for what doesn't hold together: never leaves <see cref="SaveFormat"/>.</summary>
internal sealed class SaveCorruptException : Exception
{
    /// <summary>What's wrong isn't said.</summary>
    public SaveCorruptException() { }

    /// <summary><paramref name="message"/> says what's wrong.</summary>
    public SaveCorruptException(string message)
        : base(message) { }

    /// <summary><paramref name="message"/> says what's wrong, <paramref name="inner"/> what found it.</summary>
    public SaveCorruptException(string message, Exception inner)
        : base(message, inner) { }
}

/// <summary>
/// A save's file (decisions 377, 383 to 385, 392, 399 to 401), binary and little-endian. A prefix (magic,
/// format version, a reserved word, the header's length), the header, its XXH64; the compressed blocks,
/// columns first, a sparse column's targets, then its holders, then its values, then the events'; the XXH64 of
/// all of it before. Each list says its count first, and a string its bytes, so a reader never allocates more than
/// the file holds: each count is checked against the bytes left.
/// </summary>
internal static class SaveFormat
{
    /// <summary>
    /// The file format this build writes. Before a first release (decision 390) a file of another is simply refused:
    /// 2 added what each template gave (decision 423); 3 the players' sequence numbers (decision 414's note, #108); 4 the
    /// maps' tables' hashes (decision 428); 5 the tables a game's systems save (decision 449), a map's grid; 6 the command
    /// log and the start (decision 414, #304).
    /// </summary>
    public const int Version = 6;

    /// <summary>
    /// The oldest format this build reads: 4, which holds no table, so its sim's systems make theirs as a new sim's do,
    /// a map's from the seed (#142's plan). Anything older is refused (decision 390). A save before 6 holds no command
    /// log: its history starts at its load.
    /// </summary>
    public const int Oldest = 4;

    // The first format that holds tables (decision 449), whatever the version goes on to.
    private const int FirstWithTables = 5;

    /// <summary>The first format that holds the command log and the start (decision 414, #304), whatever the version goes on to.</summary>
    public const int FirstWithLog = 6;

    /// <summary>What Blosc2 was told, as <c>loum_save.h</c> fixes it, named so it can change (decision 385).</summary>
    public const string Compression = "blosc2 zstd 1 bitshuffle";

    /// <summary>Magic, version, a reserved word, the header's length.</summary>
    public const int PrefixSize = 8 + sizeof(int) + sizeof(int) + sizeof(long);

    /// <summary>An XXH64.</summary>
    public const int HashSize = sizeof(ulong);

    /// <summary>
    /// The longest header there is (decision 401), Messy's being 16 KB: what reading one makes is bounded by this,
    /// at about 12 bytes for each of its own, however it was forged. Raising it refuses no save already written.
    /// </summary>
    public const long MostHeader = 16L * 1024 * 1024;

    private const byte NoMark = byte.MaxValue; // an event kind's

    // A key's owners: a section, its entry, its stat. A hostile chain would overflow the stack reading it.
    private const int MostOwners = 8;

    /// <summary>
    /// How long every name may read, all told, for each byte of the header: a hole costs a few bytes and reads as a
    /// whole key, so a header could ask for far more than the file holds. Messy's read under one character a byte; at
    /// the longest header, this comes to less than a string holds (decision 401).
    /// </summary>
    internal const int NameRoom = 16;

    private static ReadOnlySpan<byte> Magic => "LOUMSAVE"u8;

    /// <summary>The width a column's blocks are compressed at (decision 385): the row's, up to what Blosc2 takes.</summary>
    public static int ChunkWidth(int rowSize) =>
        rowSize <= SaveBlock.MaxWidth ? rowSize
        : rowSize % sizeof(ulong) == 0 ? sizeof(ulong)
        : 1;

    // ---------- writing

    /// <summary>
    /// The prefix, the header and its hash: every byte before the blocks. In the header's <see cref="SaveHeader.Format"/>,
    /// this build's but for a test writing a file of an older format it reads: 4, which holds no table, or 5, which holds
    /// no command log.
    /// </summary>
    /// <exception cref="ArgumentException">The header's format is one this build doesn't write, or holds what its format can't.</exception>
    public static byte[] Head(SaveHeader header)
    {
        if (
            header.Format is < Oldest or > Version
            || (header.Format < FirstWithTables && header.Tables.Count > 0)
            || (header.Format < FirstWithLog && !ReferenceEquals(header.Log, SaveLogEntry.None))
        )
        {
            throw new ArgumentException(
                $"A header of format {header.Format} with {header.Tables.Count} tables: a header is written at format {Version}, at {FirstWithTables} with no command log, or at {Oldest} with no table either, a test's file from before them.",
                nameof(header)
            );
        }
        var body = new Writer();
        WriteHeader(body, header);
        var bytes = body.ToArray();
        var head = new byte[PrefixSize + bytes.Length + HashSize];
        Magic.CopyTo(head);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(8), header.Format);
        BinaryPrimitives.WriteInt64LittleEndian(head.AsSpan(16), bytes.Length);
        bytes.CopyTo(head, PrefixSize);
        BinaryPrimitives.WriteUInt64LittleEndian(
            head.AsSpan(PrefixSize + bytes.Length),
            SaveBlock.Hash(head.AsSpan(0, PrefixSize + bytes.Length), 0)
        );
        return head;
    }

    /// <summary>
    /// What a save holds besides its columns' values, which the checksum covers (decision 384): the groups, and
    /// what each column is, or two sims told apart only by a pair's target would read the same.
    /// </summary>
    public static byte[] Structure(IReadOnlyList<SaveGroupEntry> groups, IReadOnlyList<SaveColumnDraft> columns)
    {
        var writer = new Writer();
        WriteGroups(writer, groups);
        writer.List(
            columns,
            c =>
            {
                writer.I32(c.Component);
                writer.I64(c.Target);
                writer.Byte(c.Sparse ? (byte)1 : (byte)0);
                writer.I64(c.Rows);
            }
        );
        return writer.ToArray();
    }

    /// <summary>
    /// The streams', readers' and events' places and the players' sequence numbers, which the checksum covers (decision
    /// 384): two sims alike but for a sequence number would reject a command differently.
    /// </summary>
    /// <remarks>
    /// And the hashes of the maps' route tables (decision 428), so builds whose tables differ part at the first
    /// checksum compared (decision 430): only when a map has some, so a sim with no map, or whose search keeps no
    /// tables (decision 433), gives the checksum it gave before there were any.
    /// </remarks>
    public static byte[] Places(
        IReadOnlyList<SaveStreamEntry> streams,
        IReadOnlyList<SaveReaderEntry> readers,
        IReadOnlyList<SaveSequenceEntry> sequences,
        IReadOnlyList<SaveEventEntry> events,
        IReadOnlyList<ulong> mapTables,
        IReadOnlyList<(string Name, long Rows, int Width)> tables
    )
    {
        var writer = new Writer();
        foreach (var stream in streams)
        {
            writer.U64(stream.Block);
            writer.U32(stream.Word);
        }
        foreach (var reader in readers)
            writer.I64(reader.Seen);
        foreach (var sequence in sequences)
        {
            writer.I32(sequence.Player);
            writer.I64(sequence.Next);
        }
        foreach (var kind in events)
        {
            writer.I64(kind.First);
            writer.I64(kind.ThisTick);
            writer.I64(kind.Rows);
        }
        if (mapTables.AsValueEnumerable().Any(static hash => hash != 0))
        {
            foreach (var hash in mapTables)
                writer.U64(hash);
        }
        // Decision 449: what each table is, its rows' bytes being the blocks' own; nothing for a sim with none, so
        // its checksum is the one it gave before tables were saved.
        foreach (var (name, rows, width) in tables)
        {
            writer.String(name);
            writer.I64(rows);
            writer.I32(width);
        }
        return writer.ToArray();
    }

    private static void WriteHeader(Writer w, SaveHeader header)
    {
        w.List(
            header.Builds,
            b =>
            {
                w.String(b.Assembly);
                w.String(b.Version);
            }
        );
        w.U64(header.ContentHash);
        w.I64(header.DataVersion);
        w.List(header.Mods, w.String);
        w.String(header.Compression);
        w.U64(header.Seed);
        w.I64(header.Tick);
        w.U64(header.ValuesChecksum);
        w.I64(header.FileLength);
        w.List(header.MapTables, w.U64);
        w.List(
            header.Keys,
            k =>
            {
                w.String(k.Text);
                w.I32(k.Owner);
            }
        );
        // Each list of bits once, a field saying which: the same names repeat over many components.
        var lists = new List<IReadOnlyList<SavedText>>();
        var places = new Dictionary<IReadOnlyList<SavedText>, int>(ReferenceEqualityComparer.Instance); // looked up only
        foreach (var layout in header.Components.AsValueEnumerable().Concat(header.EventKinds))
        {
            foreach (var field in layout.Fields)
            {
                if (field.Bits is { } bits && places.TryAdd(bits, lists.Count))
                    lists.Add(bits);
            }
        }
        w.List(lists, list => w.List(list, w.Text));
        w.List(header.Tags, w.String);
        w.List(header.Relationships, w.String);
        w.List(header.Entities, w.Text);
        w.I64(header.DeadCount);
        w.List(header.Effects, w.Text);
        w.List(
            header.Gauges,
            g =>
            {
                w.Text(g.Stat);
                w.List(g.Zones, w.Text);
            }
        );
        w.List(
            header.RefKeys,
            k =>
            {
                w.String(k.Target);
                w.List(k.Keys, w.Text);
            }
        );
        w.List(header.Invented, w.String);
        w.List(header.Components, layout => WriteLayout(w, layout, places));
        w.List(header.EventKinds, layout => WriteLayout(w, layout, places));
        w.List(
            header.Streams,
            s =>
            {
                w.String(s.System);
                w.U64(s.Block);
                w.U32(s.Word);
            }
        );
        w.List(
            header.Readers,
            r =>
            {
                w.String(r.System);
                w.String(r.Kind);
                w.I64(r.Seen);
            }
        );
        w.List(
            header.Sequences,
            s =>
            {
                w.I32(s.Player);
                w.I64(s.Next);
            }
        );
        w.List(
            header.Events,
            e =>
            {
                w.I32(e.Kind);
                w.I64(e.First);
                w.I64(e.ThisTick);
                w.I64(e.Rows);
                WriteBlocks(w, e.Blocks);
            }
        );
        WriteGroups(w, header.Groups);
        w.List(
            header.Templates,
            t =>
            {
                w.I64(t.Template);
                w.List(
                    t.Columns,
                    c =>
                    {
                        w.I32(c.Component);
                        w.I64(c.Target);
                    }
                );
                w.List(t.Tags, w.I32);
                w.List(
                    t.Relationships,
                    r =>
                    {
                        w.I32(r.Relationship);
                        w.I64(r.Target);
                    }
                );
            }
        );
        w.List(
            header.Columns,
            c =>
            {
                w.I32(c.Component);
                w.I64(c.Target);
                w.Byte(c.Sparse ? (byte)1 : (byte)0);
                w.I64(c.Rows);
                WriteBlocks(w, c.Targets);
                WriteBlocks(w, c.Blocks);
                WriteBlocks(w, c.Values);
            }
        );
        if (header.Format < FirstWithTables)
            return; // decision 449: format 4 holds no table
        w.List(
            header.Tables,
            t =>
            {
                WriteLayout(w, t.Layout, places);
                w.I64(t.Rows);
                w.I32(t.Width);
                w.U64(t.Hash);
                WriteBlocks(w, t.Blocks);
            }
        );
        if (header.Format < FirstWithLog)
            return; // decision 414: format 5 holds no command log
        var log = header.Log;
        w.I64(log.From);
        w.List(
            log.Start,
            s =>
            {
                w.String(s.Section);
                w.String(s.Entry);
                w.I64(s.Count);
            }
        );
        w.I64(log.Commands);
        w.I64(log.Pending);
        w.I64(log.FirstTick);
        w.I64(log.LastTick);
        WriteBlocks(w, log.Stamps);
        w.List(
            log.Kinds,
            k =>
            {
                WriteLayout(w, k.Layout, places);
                w.I64(k.Rows);
                WriteBlocks(w, k.Blocks);
            }
        );
    }

    private static void WriteGroups(Writer w, IReadOnlyList<SaveGroupEntry> groups) =>
        w.List(
            groups,
            g =>
            {
                w.Byte((byte)g.Kind);
                w.I64(g.Template);
                w.List(g.Tags, w.I32);
                w.List(
                    g.Relationships,
                    r =>
                    {
                        w.I32(r.Relationship);
                        w.I64(r.Target);
                    }
                );
                w.I64(g.Rows);
                w.List(g.RowCells, w.I64);
                w.List(g.Columns, w.I32);
            }
        );

    private static void WriteBlocks(Writer w, IReadOnlyList<SaveBlockEntry> blocks) =>
        w.List(
            blocks,
            b =>
            {
                w.I64(b.Offset);
                w.I64(b.Size);
                w.I64(b.RawSize);
            }
        );

    private static void WriteLayout(Writer w, SavedLayout layout, Dictionary<IReadOnlyList<SavedText>, int> places)
    {
        w.String(layout.Name);
        w.Byte(layout.Kind is { } kind ? (byte)kind : NoMark);
        w.I32(layout.Version);
        w.I32(layout.Size);
        w.I32(ChunkWidth(layout.Size));
        w.List(
            layout.Fields,
            f =>
            {
                w.String(f.Name);
                w.Byte((byte)f.Kind);
                w.I32(f.Offset);
                w.I32(f.Width);
                w.String(f.Target ?? "");
                w.I32(f.Bits is { } bits ? places[bits] : -1);
                w.Byte(f.Text is null ? (byte)0 : (byte)1);
                if (f.Text is { } text)
                    w.Text(text);
            }
        );
    }

    // ---------- reading

    /// <summary>
    /// Reads a file's head: <paramref name="head"/> is the file's first bytes, as many as it needs or the
    /// file holds, <paramref name="length"/> the whole file's. A refusal, or null and the header.
    /// </summary>
    /// <param name="head">The file's first bytes.</param>
    /// <param name="length">The file's length.</param>
    /// <param name="header">What it says, when it's read.</param>
    public static SaveRefusal? Parse(ReadOnlySpan<byte> head, long length, out SaveHeader? header)
    {
        header = null;
        var refusal = CheckPrefix(head, length, out var bodyLength);
        if (refusal is not null)
            return refusal;
        if (head.Length < PrefixSize + bodyLength + HashSize)
            return SaveRefusal.Truncated;
        var stored = BinaryPrimitives.ReadUInt64LittleEndian(head[(int)(PrefixSize + bodyLength)..]);
        if (SaveBlock.Hash(head[..(int)(PrefixSize + bodyLength)], 0) != stored)
            return SaveRefusal.HeaderCorrupt;
        try
        {
            var reader = new Reader(head.Slice(PrefixSize, (int)bodyLength));
            var read = ReadHeader(ref reader, BinaryPrimitives.ReadInt32LittleEndian(head[8..]));
            var valuesStart = PrefixSize + bodyLength + HashSize;
            var blocks = Check(read);
            if (read.FileLength != valuesStart + blocks + HashSize)
                return SaveRefusal.HeaderCorrupt;
            if (length < read.FileLength)
                return SaveRefusal.Truncated;
            if (length > read.FileLength)
                return SaveRefusal.TooLong;
            header = read with { Format = BinaryPrimitives.ReadInt32LittleEndian(head[8..]) };
            return null;
        }
        catch (SaveCorruptException)
        {
            return SaveRefusal.HeaderCorrupt;
        }
    }

    /// <summary>
    /// Checks a file's first bytes as far as they go: a refusal, or null and how long the header says it is,
    /// which the file has room for. <paramref name="head"/> holds at least the prefix for that.
    /// </summary>
    public static SaveRefusal? CheckPrefix(ReadOnlySpan<byte> head, long length, out long bodyLength)
    {
        bodyLength = 0;
        var known = Math.Min(head.Length, Magic.Length);
        if (!head[..known].SequenceEqual(Magic[..known]))
            return SaveRefusal.NotASave;
        if (head.Length < PrefixSize)
            return known == 0 ? SaveRefusal.NotASave : SaveRefusal.Truncated;
        var version = BinaryPrimitives.ReadInt32LittleEndian(head[8..]);
        if (version > Version)
            return SaveRefusal.NewerFormat;
        if (version < 1 || BinaryPrimitives.ReadInt32LittleEndian(head[12..]) != 0)
            return SaveRefusal.HeaderCorrupt;
        if (version < Oldest)
            return SaveRefusal.OlderFormat;
        bodyLength = BinaryPrimitives.ReadInt64LittleEndian(head[16..]);
        if (bodyLength < 0 || bodyLength > MostHeader)
            return SaveRefusal.HeaderCorrupt;
        return bodyLength > length - PrefixSize - HashSize - HashSize ? SaveRefusal.Truncated : null;
    }

    private static SaveHeader ReadHeader(ref Reader r, int format)
    {
        var builds = new SaveBuild[r.Count(2 * sizeof(int))];
        for (var i = 0; i < builds.Length; i++)
            builds[i] = new SaveBuild(r.String(), r.String());
        var contentHash = r.U64();
        var dataVersion = r.I64();
        var mods = r.Strings();
        var compression = r.String();
        var seed = r.U64();
        var tick = r.I64();
        var checksum = r.U64();
        var fileLength = r.I64();
        var mapTables = new ulong[r.Count(sizeof(ulong))];
        for (var i = 0; i < mapTables.Length; i++)
            mapTables[i] = r.U64();

        var keys = new SavedKey[r.Count(2 * sizeof(int))];
        var depths = new int[keys.Length];
        var reads = new long[keys.Length]; // how long each line reads, with what owns it
        for (var line = 0; line < keys.Length; line++)
        {
            var text = r.String();
            var owner = r.I32();
            if (owner < -1 || owner >= line)
                throw new SaveCorruptException($"Key line {line} is owned by line {owner}, not an earlier one.");
            depths[line] = owner < 0 ? 0 : depths[owner] + 1;
            if (depths[line] > MostOwners)
                throw new SaveCorruptException($"Key line {line} has too many owners.");
            keys[line] = new SavedKey(text, owner);
            reads[line] = text.Length + (owner < 0 ? 0 : reads[owner] + 1);
            r.Reads(reads[line]);
        }

        var lists = new SavedText[r.Count(sizeof(int))][];
        for (var i = 0; i < lists.Length; i++)
            lists[i] = r.Texts(reads);
        var tags = r.Strings();
        var relationships = r.Strings();
        var entities = r.Texts(reads);
        var dead = r.I64();
        if (dead < 0 || dead > int.MaxValue)
            throw new SaveCorruptException($"{dead} dead references.");
        var effects = r.Texts(reads);
        var gauges = new SavedGauge[r.Count(2 * sizeof(int) + sizeof(int))];
        for (var i = 0; i < gauges.Length; i++)
            gauges[i] = new SavedGauge(r.Text(reads), r.Texts(reads));
        var refKeys = new SavedKeys[r.Count(2 * sizeof(int))];
        for (var i = 0; i < refKeys.Length; i++)
            refKeys[i] = new SavedKeys(r.String(), r.Texts(reads));
        var invented = r.Strings();
        var components = ReadLayouts(ref r, lists, reads);
        var eventKinds = ReadLayouts(ref r, lists, reads);

        var streams = new SaveStreamEntry[r.Count(sizeof(int) + sizeof(long) + sizeof(int))];
        for (var i = 0; i < streams.Length; i++)
            streams[i] = new SaveStreamEntry(r.String(), r.U64(), r.U32());
        var readers = new SaveReaderEntry[r.Count((2 * sizeof(int)) + sizeof(long))];
        for (var i = 0; i < readers.Length; i++)
            readers[i] = new SaveReaderEntry(r.String(), r.String(), r.I64());
        var sequences = new SaveSequenceEntry[r.Count(sizeof(int) + sizeof(long))];
        for (var i = 0; i < sequences.Length; i++)
        {
            // A player from 0, each once, in order, as the queue's table is looked up by binary search and the checksum
            // reads the list in order; its next sequence number from 1, what the queue stamps with.
            var player = r.I32();
            var next = r.I64();
            if (player < 0 || next < 1 || (i > 0 && player <= sequences[i - 1].Player))
                throw new SaveCorruptException($"Player {player}'s next sequence number {next}.");
            sequences[i] = new SaveSequenceEntry(player, next);
        }
        var events = new SaveEventEntry[r.Count(sizeof(int) + (3 * sizeof(long)) + sizeof(int))];
        for (var i = 0; i < events.Length; i++)
            events[i] = new SaveEventEntry(r.I32(), r.I64(), r.I64(), r.I64(), r.Blocks());

        var groups = new SaveGroupEntry[r.Count(1 + (2 * sizeof(long)) + (4 * sizeof(int)))];
        for (var i = 0; i < groups.Length; i++)
        {
            var kind = r.Byte();
            if (kind > (byte)SaveGroupKind.Sim)
                throw new SaveCorruptException($"A group of kind {kind}.");
            var template = r.I64();
            var groupTags = r.Ints();
            var links = new (int, long)[r.Count(sizeof(int) + sizeof(long))];
            for (var l = 0; l < links.Length; l++)
                links[l] = (r.I32(), r.I64());
            var rows = r.I64();
            groups[i] = new SaveGroupEntry((SaveGroupKind)kind, template, groupTags, links, rows, r.Longs(), r.Ints());
        }

        var templates = new SaveTemplateEntry[r.Count(sizeof(long) + (3 * sizeof(int)))];
        for (var i = 0; i < templates.Length; i++)
        {
            var template = r.I64();
            var held = new (int, long)[r.Count(sizeof(int) + sizeof(long))];
            for (var c = 0; c < held.Length; c++)
                held[c] = (r.I32(), r.I64());
            var heldTags = r.Ints();
            var pairs = new (int, long)[r.Count(sizeof(int) + sizeof(long))];
            for (var p = 0; p < pairs.Length; p++)
                pairs[p] = (r.I32(), r.I64());
            templates[i] = new SaveTemplateEntry(template, held, heldTags, pairs);
        }

        var columns = new SaveColumnEntry[r.Count(sizeof(int) + sizeof(long) + 1 + sizeof(long) + (3 * sizeof(int)))];
        for (var i = 0; i < columns.Length; i++)
        {
            var component = r.I32();
            var target = r.I64();
            var sparse = r.Byte();
            if (sparse > 1)
                throw new SaveCorruptException($"A column saying sparse {sparse}.");
            var rows = r.I64();
            columns[i] = new SaveColumnEntry(component, target, sparse == 1, rows, r.Blocks(), r.Blocks(), r.Blocks());
        }
        // Decision 449: format 4 holds no table.
        var tables = new SaveTableEntry[
            format < FirstWithTables
                ? 0
                : r.Count(LayoutBytes + sizeof(long) + sizeof(int) + sizeof(long) + sizeof(int))
        ];
        var tableNames = new HashSet<string>(StringComparer.Ordinal); // looked up only (D2)
        for (var i = 0; i < tables.Length; i++)
        {
            var layout = ReadLayout(ref r, lists, reads);
            if (layout.Kind is not null || !tableNames.Add(layout.Name))
                throw new SaveCorruptException($"Table {layout.Name} marked {layout.Kind}, or twice.");
            foreach (var field in layout.Fields)
            {
                if (
                    field.Kind
                    is SavedKind.Entity
                        or SavedKind.Gauge
                        or SavedKind.Zone
                        or SavedKind.Effect
                        or SavedKind.Bits
                )
                {
                    throw new SaveCorruptException($"Table {layout.Name}'s {field.Name} is {field.Kind}.");
                }
            }
            var rows = r.I64();
            var width = r.I32();
            if (width < 1 || rows < 0 || rows > int.MaxValue || rows % width != 0)
                throw new SaveCorruptException($"Table {layout.Name} of {rows} rows at {width} a line.");
            tables[i] = new SaveTableEntry(layout, rows, width, r.U64(), r.Blocks());
        }
        var log = format < FirstWithLog ? SaveLogEntry.None : ReadLog(ref r, lists, reads, tick);
        if (!r.AtEnd)
            throw new SaveCorruptException("Bytes after the header's last list.");

        return new SaveHeader
        {
            Builds = builds,
            ContentHash = contentHash,
            DataVersion = dataVersion,
            Mods = mods,
            Compression = compression,
            Seed = seed,
            Tick = tick,
            ValuesChecksum = checksum,
            FileLength = fileLength,
            MapTables = mapTables,
            Keys = keys,
            Tags = tags,
            Relationships = relationships,
            Entities = entities,
            DeadCount = dead,
            Effects = effects,
            Gauges = gauges,
            RefKeys = refKeys,
            Invented = invented,
            Components = components,
            EventKinds = eventKinds,
            Streams = streams,
            Readers = readers,
            Sequences = sequences,
            Events = events,
            Groups = groups,
            Templates = templates,
            Columns = columns,
            Tables = tables,
            Log = log,
        };
    }

    // Decision 414 (#304): the command log's start, counts and lists. What its stamps hold a load checks, as it reads them.
    private static SaveLogEntry ReadLog(ref Reader r, SavedText[][] lists, long[] keys, long tick)
    {
        var from = r.I64();
        if (from < 0 || from > tick)
            throw new SaveCorruptException($"A command log from tick {from}, in a save of tick {tick}.");
        var start = new SaveStartEntry[r.Count((2 * sizeof(int)) + sizeof(long))];
        for (var i = 0; i < start.Length; i++)
        {
            start[i] = new SaveStartEntry(r.String(), r.String(), r.I64());
            if (start[i].Count is < 1 or > int.MaxValue)
                throw new SaveCorruptException($"A start of {start[i].Count} {start[i].Entry}.");
        }
        var commands = r.I64();
        var pending = r.I64();
        var first = r.I64();
        var last = r.I64();
        var ran = commands - pending;
        if (commands < 0 || commands > int.MaxValue || pending < 0 || pending > commands)
            throw new SaveCorruptException($"A command log of {commands} commands, {pending} waiting.");
        if (ran == 0 ? first != 0 || last != 0 : first <= from || first > last || last > tick)
        {
            throw new SaveCorruptException(
                $"A command log from tick {first} to {last}, from {from} in a save of tick {tick}."
            );
        }
        var stamps = r.Blocks();
        var kinds = new SaveCommandKindEntry[r.Count(LayoutBytes + sizeof(long) + sizeof(int))];
        var names = new HashSet<string>(StringComparer.Ordinal); // looked up only (D2)
        var rows = 0L;
        for (var i = 0; i < kinds.Length; i++)
        {
            var layout = ReadLayout(ref r, lists, keys);
            if (layout.Kind is not null || !names.Add(layout.Name))
                throw new SaveCorruptException($"Command {layout.Name} marked {layout.Kind}, or twice.");
            foreach (var field in layout.Fields)
            {
                if (
                    field.Kind
                    is SavedKind.Entity
                        or SavedKind.Gauge
                        or SavedKind.Zone
                        or SavedKind.Effect
                        or SavedKind.Bits
                )
                {
                    throw new SaveCorruptException($"Command {layout.Name}'s {field.Name} is {field.Kind}.");
                }
            }
            var count = r.I64();
            if (count < 1 || count > commands - rows)
                throw new SaveCorruptException($"Command {layout.Name} of {count} rows, of {commands}.");
            rows += count;
            kinds[i] = new SaveCommandKindEntry(layout, count, r.Blocks());
        }
        if (rows != commands)
            throw new SaveCorruptException($"Command kinds of {rows} rows, of {commands}.");
        return new SaveLogEntry(from, start, commands, pending, first, last, stamps, kinds);
    }

    // The least a field list's bytes take: its name's length, its mark, version, size, width and its fields' count.
    private const int LayoutBytes = (2 * sizeof(int)) + 1 + (3 * sizeof(int));

    private static SavedLayout[] ReadLayouts(ref Reader r, SavedText[][] lists, long[] keys)
    {
        var layouts = new SavedLayout[r.Count(LayoutBytes)];
        for (var i = 0; i < layouts.Length; i++)
            layouts[i] = ReadLayout(ref r, lists, keys);
        return layouts;
    }

    private static SavedLayout ReadLayout(ref Reader r, SavedText[][] lists, long[] keys)
    {
        var name = r.String();
        var mark = r.Byte();
        if (mark != NoMark && !Enum.IsDefined((ComponentKind)mark))
            throw new SaveCorruptException($"{name} has mark {mark}.");
        var version = r.I32();
        var size = r.I32();
        var width = r.I32();
        if (version < 1 || size < 1 || width != ChunkWidth(size))
            throw new SaveCorruptException($"{name} is version {version}, {size} bytes a row, at width {width}.");
        var fields = new SavedField[r.Count((2 * sizeof(int)) + 1 + (3 * sizeof(int)) + 1)];
        var covered = 0;
        for (var f = 0; f < fields.Length; f++)
        {
            fields[f] = ReadField(ref r, name, size, lists, keys);
            // By offset, none over another, as every list is: otherwise one byte can read a thousand ways, a
            // thousand fields each printing it. One bit field as wide as its row is still allowed, and a dump
            // skips its zeros a word at a time (SaveDump.WriteBits), so its cost goes by the row's bytes.
            if (fields[f].Offset < covered)
                throw new SaveCorruptException($"{name}.{fields[f].Name} at {fields[f].Offset}, under {covered}.");
            covered = fields[f].Offset + fields[f].Width;
        }
        return new SavedLayout(name, mark == NoMark ? null : (ComponentKind)mark, version, size, fields);
    }

    private static SavedField ReadField(ref Reader r, string layout, int size, SavedText[][] lists, long[] keys)
    {
        var name = r.String();
        var kind = r.Byte();
        if (!Enum.IsDefined((SavedKind)kind))
            throw new SaveCorruptException($"{layout}.{name} has kind {kind}.");
        var offset = r.I32();
        var width = r.I32();
        if (offset < 0 || width < 0 || offset > size - width)
            throw new SaveCorruptException($"{layout}.{name} is at {offset} for {width}, in {size} bytes.");
        if (WidthOf((SavedKind)kind) is { } must ? width != must : width % sizeof(ulong) != 0)
            throw new SaveCorruptException($"{layout}.{name} is {(SavedKind)kind}, {width} bytes wide.");
        var target = r.String();
        var bits = r.I32();
        if (bits < -1 || bits >= lists.Length)
            throw new SaveCorruptException($"{layout}.{name} has bits {bits}.");
        var holes = r.Byte();
        if (holes > 1)
            throw new SaveCorruptException($"{layout}.{name} says text {holes}.");
        return new SavedField(
            name,
            (SavedKind)kind,
            offset,
            width,
            target.Length == 0 ? null : target,
            bits < 0 ? null : lists[bits],
            holes == 1 ? r.Text(keys) : null
        );
    }

    // How wide a field of a kind is, null for bits, which are words.
    private static int? WidthOf(SavedKind kind) =>
        kind switch
        {
            SavedKind.Bool or SavedKind.I8 or SavedKind.U8 => 1,
            SavedKind.I16 or SavedKind.U16 => sizeof(short),
            SavedKind.I64 or SavedKind.U64 or SavedKind.F64 or SavedKind.Entity => sizeof(long),
            SavedKind.Bits => null,
            _ => sizeof(int), // an int, a float or a position
        };

    // What ties the header's numbers together, each list being read: returns the blocks' total size.
    private static long Check(SaveHeader h)
    {
        var names = h.Entities.Count;
        void Cell(long cell)
        {
            if (cell < -(names + h.DeadCount))
                throw new SaveCorruptException($"Cell {cell} with {names} names and {h.DeadCount} dead.");
        }
        var counted = new long[h.Columns.Count];
        foreach (var template in h.Templates)
        {
            Cell(template.Template);
            foreach (var (component, target) in template.Columns)
            {
                if (component < 0 || component >= h.Components.Count)
                    throw new SaveCorruptException($"A template's component {component} of {h.Components.Count}.");
                Cell(target);
            }
            foreach (var tag in template.Tags)
            {
                if (tag < 0 || tag >= h.Tags.Count)
                    throw new SaveCorruptException($"A template's tag {tag} of {h.Tags.Count}.");
            }
            foreach (var (relationship, target) in template.Relationships)
            {
                if (relationship < 0 || relationship >= h.Relationships.Count)
                    throw new SaveCorruptException($"A template's pair {relationship} of {h.Relationships.Count}.");
                Cell(target);
            }
        }
        foreach (var group in h.Groups)
        {
            Cell(group.Template);
            if (group.Rows < 0 || group.Rows > int.MaxValue)
                throw new SaveCorruptException($"A group of {group.Rows} rows.");
            if (group.RowCells.Count != 0 && group.RowCells.Count != group.Rows)
                throw new SaveCorruptException($"{group.RowCells.Count} row cells of {group.Rows} rows.");
            foreach (var cell in group.RowCells)
                Cell(cell);
            foreach (var tag in group.Tags)
            {
                if (tag < 0 || tag >= h.Tags.Count)
                    throw new SaveCorruptException($"Tag {tag} of {h.Tags.Count}.");
            }
            foreach (var (relationship, target) in group.Relationships)
            {
                if (relationship < 0 || relationship >= h.Relationships.Count)
                    throw new SaveCorruptException($"Relationship {relationship} of {h.Relationships.Count}.");
                Cell(target);
            }
            foreach (var column in group.Columns)
            {
                if (column < 0 || column >= counted.Length)
                    throw new SaveCorruptException($"Column {column} of {counted.Length}.");
                counted[column] += group.Rows;
            }
        }
        var at = 0L;
        var sparseOf = new bool[h.Components.Count];
        for (var c = 0; c < h.Columns.Count; c++)
        {
            var column = h.Columns[c];
            if (column.Component < 0 || column.Component >= h.Components.Count)
                throw new SaveCorruptException($"Component {column.Component} of {h.Components.Count}.");
            Cell(column.Target);
            var size = h.Components[column.Component].Size;
            // A load puts a sparse component's values apart from the tables, and a table's in them: the mark says which.
            if (column.Sparse != (h.Components[column.Component].Kind == ComponentKind.Sparse))
            {
                throw new SaveCorruptException(
                    $"Column {c}, sparse {column.Sparse}, of component {column.Component} marked {h.Components[column.Component].Kind}."
                );
            }
            if (column.Rows < 0 || column.Rows > int.MaxValue || (!column.Sparse && column.Rows != counted[c]))
                throw new SaveCorruptException($"Column {c} says {column.Rows} rows, its groups {counted[c]}.");
            if (column.Sparse)
            {
                if (counted[c] != 0)
                    throw new SaveCorruptException($"Sparse column {c} is in a group.");
                if (column.Target != 0)
                    throw new SaveCorruptException($"Sparse column {c} says target {column.Target}.");
                if (sparseOf[column.Component])
                    throw new SaveCorruptException($"A second sparse column of component {column.Component}.");
                sparseOf[column.Component] = true;
                at = CheckBlocks(column.Targets, column.Rows, sizeof(long), at);
                at = CheckBlocks(column.Blocks, column.Rows, sizeof(long), at);
                at = CheckBlocks(column.Values, column.Rows, size, at);
            }
            else
            {
                if (column.Targets.Count != 0 || column.Values.Count != 0)
                    throw new SaveCorruptException($"Column {c} has a sparse column's chunks.");
                at = CheckBlocks(column.Blocks, column.Rows, size, at);
            }
        }
        foreach (var kind in h.Events)
        {
            if (kind.Kind < 0 || kind.Kind >= h.EventKinds.Count)
                throw new SaveCorruptException($"Event kind {kind.Kind} of {h.EventKinds.Count}.");
            if (kind.First < 0 || kind.Rows < 0 || kind.ThisTick < 0 || kind.ThisTick > kind.Rows)
            {
                throw new SaveCorruptException(
                    $"Events from {kind.First}: {kind.Rows} rows, this tick's from {kind.ThisTick}."
                );
            }
            at = CheckBlocks(kind.Blocks, kind.Rows, h.EventKinds[kind.Kind].Size, at);
        }
        foreach (var table in h.Tables)
            at = CheckBlocks(table.Blocks, table.Rows, table.Layout.Size, at);
        // Decision 414 (#304): the command log last, the stamps then each kind's rows, outside the checksum's blocks.
        at = CheckBlocks(h.Log.Stamps, h.Log.Commands, LoggedCommand.Size, at);
        foreach (var kind in h.Log.Kinds)
            at = CheckBlocks(kind.Blocks, kind.Rows, kind.Layout.Size, at);
        return at;
    }

    // The reader's bound (decision 385): each block holds whole rows, no more than a block may, and all of
    // them together exactly what the header's rows allow; it takes no more room than its rows can; and the
    // blocks follow one another.
    private static long CheckBlocks(IReadOnlyList<SaveBlockEntry> blocks, long rows, int rowSize, long at)
    {
        long expected;
        try
        {
            expected = checked(rows * rowSize);
        }
        catch (OverflowException error)
        {
            throw new SaveCorruptException($"{rows} rows of {rowSize} bytes.", error);
        }
        var total = 0L;
        foreach (var block in blocks)
        {
            if (block.Offset != at || block.Size < SaveBlock.MinSize || block.Size > long.MaxValue - at)
                throw new SaveCorruptException($"A block at {block.Offset} of {block.Size} bytes, after {at}.");
            if (
                block.RawSize <= 0
                || block.RawSize > SaveBlock.MaxSize
                || block.RawSize % rowSize != 0
                || block.RawSize > expected - total
            )
            {
                throw new SaveCorruptException($"A block of {block.RawSize} bytes, of {expected} at {rowSize} a row.");
            }
            if (block.Size > SaveBlock.CompressBound(block.RawSize))
                throw new SaveCorruptException($"A block of {block.RawSize} bytes taking {block.Size}.");
            at += block.Size;
            total += block.RawSize;
        }
        if (total != expected)
            throw new SaveCorruptException($"Blocks of {total} bytes, for {expected}.");
        return at;
    }

    // ---------- bytes

    private sealed class Writer
    {
        private readonly ArrayBufferWriter<byte> _bytes = new();

        public byte[] ToArray() => _bytes.WrittenSpan.ToArray();

        public void Byte(byte value)
        {
            _bytes.GetSpan(1)[0] = value;
            _bytes.Advance(1);
        }

        public void I32(int value)
        {
            BinaryPrimitives.WriteInt32LittleEndian(_bytes.GetSpan(sizeof(int)), value);
            _bytes.Advance(sizeof(int));
        }

        public void U32(uint value)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(_bytes.GetSpan(sizeof(uint)), value);
            _bytes.Advance(sizeof(uint));
        }

        public void I64(long value)
        {
            BinaryPrimitives.WriteInt64LittleEndian(_bytes.GetSpan(sizeof(long)), value);
            _bytes.Advance(sizeof(long));
        }

        public void U64(ulong value)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(_bytes.GetSpan(sizeof(ulong)), value);
            _bytes.Advance(sizeof(ulong));
        }

        public void String(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            I32(bytes.Length);
            _bytes.Write(bytes);
        }

        public void List<T>(IReadOnlyList<T> items, Action<T> write)
        {
            I32(items.Count);
            foreach (var item in items)
                write(item);
        }

        public void Text(SavedText text)
        {
            I32(text.Twin);
            I32(text.Parts.Count);
            foreach (var part in text.Parts)
            {
                if (part.Keys is not { } keys)
                {
                    Byte(0);
                    String(part.Literal ?? "");
                }
                else if (part.IsList)
                {
                    Byte(2);
                    I32(keys.Length);
                    foreach (var key in keys)
                        I32(key);
                }
                else
                {
                    Byte(1);
                    I32(keys[0]);
                }
            }
        }
    }

    // Every read is checked against the bytes left, and every list against what they could hold: a
    // header saying a billion rows of anything can't make this allocate them.
    private ref struct Reader(ReadOnlySpan<byte> bytes)
    {
        private static readonly UTF8Encoding Strict = new(false, true);
        private readonly long _nameRoom = bytes.Length * (long)NameRoom;
        private ReadOnlySpan<byte> _bytes = bytes;
        private long _named;

        public readonly bool AtEnd => _bytes.IsEmpty;

        // A name read: what it comes to, all told, is what printing them all asks for.
        public void Reads(long length)
        {
            _named += length;
            if (_named > _nameRoom)
            {
                throw new SaveCorruptException(
                    $"Names reading as {_named} characters, past the {_nameRoom} this header may."
                );
            }
        }

        private ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > _bytes.Length)
                throw new SaveCorruptException($"{count} bytes wanted, {_bytes.Length} left.");
            var taken = _bytes[..count];
            _bytes = _bytes[count..];
            return taken;
        }

        public byte Byte() => Take(1)[0];

        public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Take(sizeof(int)));

        public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(sizeof(uint)));

        public long I64() => BinaryPrimitives.ReadInt64LittleEndian(Take(sizeof(long)));

        public ulong U64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(sizeof(ulong)));

        public int Count(int least)
        {
            var count = I32();
            if (count < 0 || count > _bytes.Length / least)
                throw new SaveCorruptException($"{count} items of at least {least} bytes, {_bytes.Length} left.");
            return count;
        }

        public string String()
        {
            var length = I32();
            var bytes = Take(length);
            try
            {
                return Strict.GetString(bytes);
            }
            catch (DecoderFallbackException error)
            {
                throw new SaveCorruptException("A name that isn't UTF-8.", error);
            }
        }

        public string[] Strings()
        {
            var strings = new string[Count(sizeof(int))];
            for (var i = 0; i < strings.Length; i++)
                strings[i] = String();
            return strings;
        }

        public int[] Ints()
        {
            var ints = new int[Count(sizeof(int))];
            for (var i = 0; i < ints.Length; i++)
                ints[i] = I32();
            return ints;
        }

        public long[] Longs()
        {
            var longs = new long[Count(sizeof(long))];
            for (var i = 0; i < longs.Length; i++)
                longs[i] = I64();
            return longs;
        }

        public SaveBlockEntry[] Blocks()
        {
            var blocks = new SaveBlockEntry[Count(3 * sizeof(long))];
            for (var i = 0; i < blocks.Length; i++)
                blocks[i] = new SaveBlockEntry(I64(), I64(), I64());
            return blocks;
        }

        public SavedText Text(long[] keys)
        {
            var twin = I32();
            if (twin < 0)
                throw new SaveCorruptException($"Twin {twin}.");
            var parts = new SavedTextPart[Count(1 + sizeof(int))];
            Reads(1); // nothing is free: a name of no part makes objects too
            for (var i = 0; i < parts.Length; i++)
            {
                Reads(1);
                parts[i] = Byte() switch
                {
                    0 => new SavedTextPart(Literal(), null, false),
                    1 => new SavedTextPart(null, [Line(keys)], false),
                    2 => new SavedTextPart(null, Lines(keys), true),
                    var tag => throw new SaveCorruptException($"A name's part of kind {tag}."),
                };
            }
            return new SavedText(parts, twin);
        }

        public SavedText[] Texts(long[] keys)
        {
            var texts = new SavedText[Count(2 * sizeof(int))];
            for (var i = 0; i < texts.Length; i++)
                texts[i] = Text(keys);
            return texts;
        }

        private string Literal()
        {
            var literal = String();
            Reads(literal.Length);
            return literal;
        }

        private int Line(long[] keys)
        {
            var line = I32();
            if (line < 0 || line >= keys.Length)
                throw new SaveCorruptException($"Key line {line} of {keys.Length}.");
            Reads(keys[line] + 2); // what parts a list's keys
            return line;
        }

        private int[] Lines(long[] keys)
        {
            var lines = new int[Count(sizeof(int))];
            for (var i = 0; i < lines.Length; i++)
                lines[i] = Line(keys);
            return lines;
        }
    }
}

/// <summary>
/// What a save says about itself, from its header alone, so it's quick to read (decision 385): a broken
/// file gives its reason in <see cref="Refusal"/>, never an exception. A byte altered among the values
/// isn't seen here: reading them is, with <see cref="SaveDump"/> and a load (decision 384).
/// </summary>
public sealed class SaveInfo
{
    private SaveInfo(SaveRefusal refusal) => Refusal = refusal;

    private SaveInfo(SaveHeader header, bool loadChecked = false, SaveRefusal? loadRefusal = null)
    {
        LoadChecked = loadChecked;
        LoadRefusal = loadRefusal;
        Format = header.Format;
        HistoryFrom = header.Format < SaveFormat.FirstWithLog ? header.Tick : header.Log.From;
        Commands = header.Log.Commands - header.Log.Pending;
        Pending = header.Log.Pending;
        FirstCommandTick = header.Log.FirstTick;
        LastCommandTick = header.Log.LastTick;
        Tick = header.Tick;
        Seed = header.Seed;
        Builds = header.Builds;
        ContentHash = header.ContentHash;
        DataVersion = header.DataVersion;
        Mods = header.Mods;
        Checksum = header.ValuesChecksum;
        Length = header.FileLength;
        MapTables = header.MapTables;
        Tables =
        [
            .. header
                .Tables.AsValueEnumerable()
                .Select(static t => new SaveInfoTable(t.Layout.Name, t.Rows, t.Width, t.Hash)),
        ];
    }

    /// <summary>Why it can't be read, null when it can: everything below is then what it says.</summary>
    public SaveRefusal? Refusal { get; }

    /// <summary>The file's format (decision 376): 6 and up hold the command log.</summary>
    public int Format { get; }

    /// <summary>
    /// The tick its command log's history starts after (decision 414): 0 when it holds every command since the game
    /// began, so a replay reproduces it; a later tick when a load of a save from before the log, or across another build
    /// or other data, began it, a save from before the log's own tick.
    /// </summary>
    public long HistoryFrom { get; }

    /// <summary>How many commands its log holds that ran (decision 414), rejected ones among them.</summary>
    public long Commands { get; }

    /// <summary>How many commands it holds sent and waiting for the tick after its own, which a load runs on that tick.</summary>
    public long Pending { get; }

    /// <summary>The tick the log's first command ran on, 0 for none.</summary>
    public long FirstCommandTick { get; }

    /// <summary>The tick the log's last command ran on, 0 for none.</summary>
    public long LastCommandTick { get; }

    /// <summary>The tick it was taken after.</summary>
    public long Tick { get; }

    /// <summary>What every random stream comes from.</summary>
    public ulong Seed { get; }

    /// <summary>The build that wrote it.</summary>
    public IReadOnlyList<SaveBuild> Builds { get; } = [];

    /// <summary>The hash of the content it was played on (decision 376).</summary>
    public ulong ContentHash { get; }

    /// <summary>That content's data version (decision 379).</summary>
    public long DataVersion { get; }

    /// <summary>The mods it needs, in load order: none yet.</summary>
    public IReadOnlyList<string> Mods { get; } = [];

    /// <summary>The checksum of what it holds (decision 384): what <see cref="Sim.Checksum()"/> said at its tick.</summary>
    public ulong Checksum { get; }

    /// <summary>The file's length in bytes.</summary>
    public long Length { get; }

    /// <summary>
    /// The hashes of the tables its maps' routes depend on (decision 428), a map's kinds after another's: none for a
    /// sim with no map, 0 for a kind under a search that keeps none.
    /// </summary>
    internal IReadOnlyList<ulong> MapTables { get; } = [];

    /// <summary>The tables the game's systems saved (decision 449), by their rows' names: a map's grid among them.</summary>
    public IReadOnlyList<SaveInfoTable> Tables { get; } = [];

    /// <summary>True when it was read with data (<see cref="Read(string, GameData)"/>): <see cref="LoadRefusal"/> then says.</summary>
    public bool LoadChecked { get; }

    /// <summary>
    /// Read with data, why a load of it on that data would be refused before it spawns a unit (decision 383): its bytes
    /// not its end checksum's, another build, other data, more rows than this machine's memory holds, a name or a list
    /// the data's build doesn't have, more dead references than its cells name, or units whose templates' room, with the
    /// SimId lookup up to its saved counter, doesn't fit (decisions 419 and 509), the templates as the data builds them,
    /// before a game's systems touch them; null when none of that holds, and when it wasn't read with data. What a load
    /// checks after that needs the game's systems (their streams and readers) or the units themselves (their rows,
    /// columns and values, and the checksum): a load alone says it.
    /// </summary>
    public SaveRefusal? LoadRefusal { get; }

    /// <summary>Reads the header of the file at <paramref name="path"/>.</summary>
    public static SaveInfo Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var refusal = SaveFile.ReadHead(path, out var header);
        return refusal is { } reason ? new SaveInfo(reason) : new SaveInfo(header!); // !: no refusal, a header
    }

    /// <summary>
    /// Reads the header of the file at <paramref name="path"/>, and whether a load of it on <paramref name="data"/> would
    /// pass what it checks before spawning a unit (<see cref="LoadRefusal"/>): that reads the whole file, for its end
    /// checksum, and builds a sim of the data with nothing spawned.
    /// </summary>
    /// <remarks>What building a sim of <paramref name="data"/> throws comes out of here, as it does from a new sim's constructor.</remarks>
    public static SaveInfo Read(string path, GameData data) => Read(path, data, SaveFile.MachineMemory);

    /// <summary>As <see cref="Read(string, GameData)"/>, the room checked against <paramref name="memory"/> bytes: a test needs no terabytes.</summary>
    internal static SaveInfo Read(string path, GameData data, long memory)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(data);
        if (SaveFile.Open(path, out var opened) is { } refusal)
            return new SaveInfo(refusal);
        using var file = opened!; // !: no refusal, a file
        return new SaveInfo(file.Header, loadChecked: true, Sim.BeforeUnits(file, data, memory));
    }

    /// <summary>What <see cref="Read(string)"/> finds in a file made of <paramref name="file"/>'s bytes, for a test to cut and flip.</summary>
    internal static SaveInfo Of(ReadOnlySpan<byte> file, long length)
    {
        var refusal = SaveFormat.Parse(file, length, out var header);
        return refusal is { } reason ? new SaveInfo(reason) : new SaveInfo(header!); // !: as above
    }

    /// <inheritdoc/>
    public override string ToString() =>
        Refusal is { } refusal
            ? refusal.ToString()
            : string.Create(CultureInfo.InvariantCulture, $"tick {Tick}, {Length} bytes");
}

/// <summary>A save opened for reading, its header read and checked: a file, or a stream a reload holds in memory (decision 422).</summary>
internal sealed class SaveFile : IDisposable
{
    private const int ReadPiece = 1024 * 1024;
    private readonly Stream _file;
    private readonly long _valuesStart;

    private SaveFile(Stream file, SaveHeader header, long valuesStart)
    {
        _file = file;
        Header = header;
        _valuesStart = valuesStart;
    }

    /// <summary>What its header says.</summary>
    public SaveHeader Header { get; }

    /// <summary>Reads the head of the file at <paramref name="path"/>: a refusal, or null and its header.</summary>
    public static SaveRefusal? ReadHead(string path, out SaveHeader? header)
    {
        header = null;
        try
        {
            if (!SaveBlock.IsRegularFile(path))
                return SaveRefusal.Unreadable;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return ReadHead(file, out header, out _);
        }
        catch (OutOfMemoryException) // a header's lists, or a path's native copy (InsufficientMemoryException)
        {
            return SaveRefusal.TooLarge;
        }
        catch (Exception error) when (CantBeOpened(error))
        {
            return SaveRefusal.Unreadable;
        }
    }

    /// <summary>Opens the file at <paramref name="path"/>: a refusal, or null and the file, to dispose.</summary>
    public static SaveRefusal? Open(string path, out SaveFile? opened)
    {
        opened = null;
        FileStream? file = null;
        try
        {
            if (!SaveBlock.IsRegularFile(path))
                return SaveRefusal.Unreadable;
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var refusal = ReadHead(file, out var header, out var valuesStart);
            if (refusal is not null)
            {
                file.Dispose();
                return refusal;
            }
            opened = new SaveFile(file, header!, valuesStart); // !: no refusal, a header
            return null;
        }
        catch (OutOfMemoryException) // as above
        {
            file?.Dispose();
            return SaveRefusal.TooLarge;
        }
        catch (Exception error) when (CantBeOpened(error))
        {
            file?.Dispose();
            return SaveRefusal.Unreadable;
        }
    }

    /// <summary>
    /// Opens a save held in <paramref name="stream"/>, a seekable one read from its start, as a reload holds its save
    /// in memory (decision 422): a refusal, or null and the save, which owns the stream from here and disposes it.
    /// </summary>
    public static SaveRefusal? Open(Stream stream, out SaveFile? opened)
    {
        opened = null;
        try
        {
            stream.Position = 0;
            var refusal = ReadHead(stream, out var header, out var valuesStart);
            if (refusal is not null)
                return refusal;
            opened = new SaveFile(stream, header!, valuesStart); // !: no refusal, a header
            return null;
        }
        catch (OutOfMemoryException) // as above
        {
            return SaveRefusal.TooLarge;
        }
        catch (EndOfStreamException)
        {
            return SaveRefusal.Truncated;
        }
        catch (Exception error) when (CantBeOpened(error))
        {
            return SaveRefusal.Unreadable;
        }
    }

    // All opening what is a regular file can fail with: gone or locked since, or a path .NET won't take. Memory
    // running out is the machine's, not the file's: TooLarge.
    private static bool CantBeOpened(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    // The prefix first: what it says is checked against the file's length before anything is allocated for it.
    private static SaveRefusal? ReadHead(Stream file, out SaveHeader? header, out long valuesStart)
    {
        header = null;
        valuesStart = 0;
        var length = file.Length;
        var prefix = new byte[Math.Min(length, SaveFormat.PrefixSize)];
        file.ReadExactly(prefix);
        var refusal = SaveFormat.CheckPrefix(prefix, length, out var bodyLength);
        if (refusal is not null)
            return refusal;
        var head = new byte[SaveFormat.PrefixSize + bodyLength + SaveFormat.HashSize];
        prefix.CopyTo(head, 0);
        file.ReadExactly(head, prefix.Length, head.Length - prefix.Length);
        valuesStart = head.Length;
        return SaveFormat.Parse(head, length, out header);
    }

    /// <summary>
    /// Whether what its rows hold fits in this machine's memory (decision 408), from the header alone, before any
    /// block is read: <see cref="SaveRefusal.TooLarge"/> or null. A file of a few kilobytes can say billions of rows
    /// of zeros, valid compressed data; refused here, it can't make a load or a dump run out of memory midway.
    /// </summary>
    public SaveRefusal? CheckSize() => Fits(Header, MachineMemory);

    /// <summary>
    /// The machine's memory as .NET gives it, what a save is checked against (decisions 408 and 419): its physical
    /// memory, or a container's or a heap's limit when one is set.
    /// </summary>
    internal static long MachineMemory => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;

    /// <summary>
    /// <see cref="CheckSize"/> against <paramref name="memory"/> bytes: what every block holds once decompressed, the
    /// least a load or a dump needs, compared with it.
    /// </summary>
    internal static SaveRefusal? Fits(SaveHeader header, long memory) =>
        RowBytes(header) > memory ? SaveRefusal.TooLarge : null;

    /// <summary>Every block's raw size: no overflow, as each is under 2 GB and a header holds under a million.</summary>
    internal static long RowBytes(SaveHeader header)
    {
        var bytes = 0L;
        foreach (var column in header.Columns)
        {
            foreach (var block in column.Targets)
                bytes += block.RawSize;
            foreach (var block in column.Blocks)
                bytes += block.RawSize;
            foreach (var block in column.Values)
                bytes += block.RawSize;
        }
        foreach (var kind in header.Events)
        {
            foreach (var block in kind.Blocks)
                bytes += block.RawSize;
        }
        foreach (var table in header.Tables)
        {
            foreach (var block in table.Blocks)
                bytes += block.RawSize;
        }
        foreach (var block in header.Log.Stamps)
            bytes += block.RawSize;
        foreach (var kind in header.Log.Kinds)
        {
            foreach (var block in kind.Blocks)
                bytes += block.RawSize;
        }
        return bytes;
    }

    /// <summary>Compares the file's bytes with the checksum at its end: a refusal, or null when they match.</summary>
    public SaveRefusal? VerifyChecksum()
    {
        var chain = new ChainHash();
        var piece = new byte[ReadPiece];
        try
        {
            var left = _file.Length - SaveFormat.HashSize;
            _file.Position = 0;
            while (left > 0)
            {
                var size = (int)Math.Min(left, piece.Length);
                _file.ReadExactly(piece, 0, size);
                chain.Add(piece.AsSpan(0, size));
                left -= size;
            }
            Span<byte> stored = stackalloc byte[SaveFormat.HashSize];
            _file.ReadExactly(stored);
            return BinaryPrimitives.ReadUInt64LittleEndian(stored) == chain.Finish()
                ? null
                : SaveRefusal.ChecksumMismatch;
        }
        catch (EndOfStreamException)
        {
            return SaveRefusal.Truncated;
        }
        catch (IOException)
        {
            return SaveRefusal.Unreadable;
        }
    }

    /// <summary>Decompresses a block into <paramref name="target"/>, as long as the header says it holds, its bound checked with the header: null, or why not.</summary>
    public SaveRefusal? ReadBlock(in SaveBlockEntry block, Span<byte> target)
    {
        try
        {
            var compressed = new byte[block.Size];
            _file.Position = _valuesStart + block.Offset;
            _file.ReadExactly(compressed);
            SaveBlock.Decompress(compressed, target);
            return null;
        }
        catch (EndOfStreamException)
        {
            return SaveRefusal.Truncated;
        }
        catch (OutOfMemoryException) // what a block may ask for, forged or from a bigger machine
        {
            return SaveRefusal.TooLarge;
        }
        catch (IOException)
        {
            return SaveRefusal.Unreadable;
        }
        catch (Interop.LoumNativeException)
        {
            return SaveRefusal.BlockCorrupt;
        }
    }

    /// <summary>
    /// Reads a block and makes its rows, the memory made only once the native side found it a block saying
    /// that many: null and its rows, or why not, with no memory made for them.
    /// </summary>
    public SaveRefusal? ReadBlock(in SaveBlockEntry block, out byte[] rows)
    {
        rows = [];
        try
        {
            var compressed = new byte[block.Size];
            _file.Position = _valuesStart + block.Offset;
            _file.ReadExactly(compressed);
            SaveBlock.Check(compressed, block.RawSize);
            rows = new byte[block.RawSize];
            SaveBlock.Decompress(compressed, rows);
            return null;
        }
        catch (EndOfStreamException)
        {
            return SaveRefusal.Truncated;
        }
        catch (OutOfMemoryException) // as above
        {
            return SaveRefusal.TooLarge;
        }
        catch (IOException)
        {
            return SaveRefusal.Unreadable;
        }
        catch (Interop.LoumNativeException)
        {
            return SaveRefusal.BlockCorrupt;
        }
    }

    /// <summary>
    /// A column's or a kind's rows, all of their blocks together, <paramref name="rows"/> holding them:
    /// null, or why not.
    /// </summary>
    public SaveRefusal? ReadRows(IReadOnlyList<SaveBlockEntry> blocks, Span<byte> rows)
    {
        foreach (var block in blocks)
        {
            var size = (int)block.RawSize;
            if (ReadBlock(block, rows[..size]) is { } refusal)
                return refusal;
            rows = rows[size..];
        }
        return null;
    }

    /// <inheritdoc/>
    public void Dispose() => _file.Dispose();
}

/// <summary>
/// A column of cells, a <see cref="SimId"/> column's or a sparse column's targets or holders, read as they're asked for:
/// rows that compress well can be far more than the file's bytes, so it holds what it read up to a limit, and
/// past that one block, never the whole column. Walked again, as it is for each column naming its rows, it reads
/// nothing again until that limit is passed.
/// </summary>
internal sealed class SaveCells
{
    private const long MostHeld = 64L * 1024 * 1024;
    private const long BlockCost = 32; // what an array costs besides its bytes

    private readonly SaveFile _file;
    private readonly IReadOnlyList<SaveBlockEntry> _blocks;
    private readonly long[] _firstRows; // each block's first row, then the rows there are
    private readonly byte[]?[] _held;
    private long _heldBytes;
    private int _at; // the block last read

    /// <summary>The column of <paramref name="blocks"/> in <paramref name="file"/>.</summary>
    public SaveCells(SaveFile file, IReadOnlyList<SaveBlockEntry> blocks)
    {
        _file = file;
        _blocks = blocks;
        _firstRows = new long[blocks.Count + 1];
        for (var i = 0; i < blocks.Count; i++)
            _firstRows[i + 1] = _firstRows[i] + (blocks[i].RawSize / sizeof(long));
        _held = new byte[blocks.Count][];
    }

    /// <summary>Why a read failed: null until one has.</summary>
    public SaveRefusal? Refusal { get; private set; }

    /// <summary>How many times a block was decompressed.</summary>
    internal int BlocksRead { get; private set; }

    /// <summary>The cell of <paramref name="row"/>: false when its block can't be read, <see cref="Refusal"/> saying why.</summary>
    public bool TryGet(long row, out long cell)
    {
        cell = 0;
        if (Refusal is not null)
            return false;
        if (row < 0 || row >= _firstRows[^1])
        {
            Refusal = SaveRefusal.BlockCorrupt;
            return false;
        }
        if (row < _firstRows[_at] || row >= _firstRows[_at + 1])
        {
            var found = Array.BinarySearch(_firstRows, row); // no two alike: CheckBlocks refuses a block of no row
            _at = found >= 0 ? found : ~found - 1;
        }
        if (_held[_at] is not { } rows)
        {
            var block = _blocks[_at];
            // Cleared before the read, so what's held and the new block are never both in memory: one block at most.
            if (_heldBytes + block.RawSize + BlockCost > MostHeld)
            {
                Array.Clear(_held);
                _heldBytes = 0;
            }
            BlocksRead++;
            Refusal = _file.ReadBlock(block, out rows);
            if (Refusal is not null)
                return false;
            _held[_at] = rows;
            _heldBytes += block.RawSize + BlockCost;
        }
        cell = BinaryPrimitives.ReadInt64LittleEndian(rows.AsSpan((int)(row - _firstRows[_at]) * sizeof(long)));
        return true;
    }
}

/// <summary>
/// A sparse column's rows' targets and holders (decision 403), read in order and checked as they come: what a
/// header can't say, since it holds no row.
/// </summary>
internal sealed class SaveSparseRows
{
    private readonly SaveCells _targets;
    private readonly SaveCells _holders;
    private readonly long _lowest; // the lowest cell the file's names and dead references allow
    private long _read; // the next row
    private long _lastTarget;
    private long _lastHolder;

    /// <summary>The sparse <paramref name="column"/> of <paramref name="file"/>.</summary>
    public SaveSparseRows(SaveFile file, SaveColumnEntry column)
    {
        _targets = new SaveCells(file, column.Targets);
        _holders = new SaveCells(file, column.Blocks);
        _lowest = -(file.Header.Entities.Count + file.Header.DeadCount);
    }

    /// <summary>Why a read failed: null until one has.</summary>
    public SaveRefusal? Refusal { get; private set; }

    /// <summary>
    /// The next row's target, 0 for none, and holder, a cell naming someone: each in the file's range, and the two
    /// strictly above the last row's by target, then holder. False when they aren't, or a block can't be read,
    /// <see cref="Refusal"/> saying why.
    /// </summary>
    public bool TryNext(out long target, out long holder)
    {
        holder = 0;
        if (!_targets.TryGet(_read, out target) || !_holders.TryGet(_read, out holder))
        {
            Refusal = _targets.Refusal ?? _holders.Refusal;
            return false;
        }
        var inOrder = _read == 0 || target > _lastTarget || (target == _lastTarget && holder > _lastHolder);
        if (!inOrder || target < _lowest || holder == 0 || holder < _lowest)
        {
            Refusal = SaveRefusal.BlockCorrupt;
            return false;
        }
        _read++;
        _lastTarget = target;
        _lastHolder = holder;
        return true;
    }
}
