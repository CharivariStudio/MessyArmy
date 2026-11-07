using System.Text;
using Loum.Interop;

namespace Loum.Ecs;

// The Flecs Explorer (decisions 261 and 357 to 361): serving the world read-only, and describing
// its components to Flecs' reflection so it shows them field by field. For debugging: the Sim
// serves only in dev builds, where names exist.
public sealed partial class World
{
    // Reflection's struct types for a component's nested structs, each described once; looked up only (D2).
    private readonly Dictionary<string, ulong> _metaTypes = new(StringComparer.Ordinal);

    // Decision 362: Loum's own front, listening while the world serves; null otherwise.
    private ExplorerFront? _front;
    private Func<string, (int Code, byte[] Body)>? _request; // RequestExplorer, made once: a tick answering makes none

    /// <summary>True while the world serves the Explorer.</summary>
    internal bool Serving => _front is not null;

    /// <summary>
    /// Serves the Flecs Explorer on 127.0.0.1:<paramref name="port"/>, read-only (decision 359):
    /// Loum's front listens at once (decision 362), and each GET waits for <see cref="AnswerExplorer"/>.
    /// Flecs' statistics' windows turn on the wall clock, or, given <paramref name="frameMicroseconds"/>,
    /// by that much a frame: a sim's tick (decision 372).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The port isn't 1 to 65535, or the frame 0 to <see cref="Native.ExplorerMaxFrameUs"/> µs.</exception>
    /// <exception cref="InvalidOperationException">The world serves already, or the port can't be listened on.</exception>
    /// <exception cref="NotSupportedException">A release build's library: it has no REST server (decision 363).</exception>
    internal void OpenExplorer(int port, int frameMicroseconds = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, ushort.MaxValue);
        ArgumentOutOfRangeException.ThrowIfNegative(frameMicroseconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frameMicroseconds, Native.ExplorerMaxFrameUs);
        var status = Native.loum_ecs_explorer_open(Handle, frameMicroseconds);
        if (status == LoumStatus.AlreadyExists)
            throw new InvalidOperationException("This world serves the Explorer already.");
        if (status == LoumStatus.Unavailable)
        {
            throw new NotSupportedException(
                "The Flecs Explorer is a dev build's (decision 363): a release build's library has no REST server."
            );
        }
        Status.Check(status, "Opening the Explorer");
        try
        {
            _front = new ExplorerFront(port);
        }
        catch (System.Net.Sockets.SocketException taken)
        {
            _ = Native.loum_ecs_explorer_close(Handle); // just opened: it closes
            throw new InvalidOperationException(
                $"Port {port} can't be listened on: another program has it, or it isn't allowed. Give another port.",
                taken
            );
        }
    }

    /// <summary>Answers the Explorer's requests waiting, each read from the world now: between two ticks, outside any loop.</summary>
    internal void AnswerExplorer() => _front?.Answer(_request ??= RequestExplorer);

    /// <summary>
    /// Opens Flecs' frame before a tick's passes, while serving (decisions 358 and 364): its
    /// statistics' ticks per second and windows on the wall clock.
    /// </summary>
    internal void BeginFrame() => Status.Check(Native.loum_ecs_explorer_frame_begin(Handle), "Opening Flecs' frame");

    /// <summary>Runs Flecs' statistics and closes its frame after a tick's passes: its frame time is the tick's.</summary>
    internal void EndFrame() => Status.Check(Native.loum_ecs_explorer_frame_end(Handle), "Closing Flecs' frame");

    /// <summary>Stops serving the Explorer, a frame still open closed first.</summary>
    internal void CloseExplorer()
    {
        if (_front is null)
            return;
        _front.Dispose();
        _front = null;
        Status.Check(Native.loum_ecs_explorer_close(Handle), "Closing the Explorer");
    }

    // One GET handed to the world's REST server (decision 362): its status and body.
    private (int Code, byte[] Body) RequestExplorer(string target)
    {
        Status.Check(
            Native.ExplorerRequest(Handle, Encoding.ASCII.GetBytes(target), out var code, out var length),
            "Answering the Explorer"
        );
        var body = new byte[length];
        Status.Check(Native.ExplorerReply(Handle, body), "Answering the Explorer");
        return (code, body);
    }

    /// <summary>Describes <typeparamref name="T"/>'s fields to reflection (decision 360); a struct of none is left alone.</summary>
    internal void Describe<T>(IReadOnlyList<ComponentField> fields)
        where T : unmanaged
    {
        if (fields.Count > 0)
            _ = DescribeStruct(Id<T>(), "", fields);
    }

    /// <summary>
    /// A 32-bit flags type named <paramref name="name"/> (a "::" path), bit i named
    /// <paramref name="bits"/>[i], "" for an unnamed one (decision 360).
    /// </summary>
    internal ulong DescribeBits(string name, IReadOnlyList<string> bits)
    {
        var (names, lengths) = Names(bits);
        Status.Check(
            Native.MetaBits(Handle, Encoding.UTF8.GetBytes(name), names, lengths, out var type),
            $"Describing {name}"
        );
        return type;
    }

    /// <summary>
    /// Describes <paramref name="component"/> (one of words, or a typed one by its id) as a
    /// struct of <paramref name="members"/>, each a type made here (<see cref="DescribeBits"/>,
    /// <see cref="DescribeType"/>) and a count; or, with 0, a new struct type named <paramref name="name"/>.
    /// </summary>
    internal ulong DescribeStruct(
        ulong component,
        string name,
        IReadOnlyList<(string Name, ulong Type, int Count)> members
    )
    {
        var (names, lengths) = Names([.. members.AsValueEnumerable().Select(static m => m.Name)]);
        var types = members.AsValueEnumerable().Select(static m => m.Type).ToArray();
        var counts = members.AsValueEnumerable().Select(static m => m.Count).ToArray();
        Status.Check(
            Native.MetaStruct(
                Handle,
                component,
                Encoding.UTF8.GetBytes(name),
                names,
                lengths,
                types,
                counts,
                out var type
            ),
            component == 0 ? $"Describing {name}" : "Describing a component"
        );
        return type;
    }

    /// <summary>The reflection type of a field: a primitive's, or its struct's, described once.</summary>
    internal ulong DescribeType(ComponentField field)
    {
        if (field.Kind != FieldKind.Struct)
        {
            Status.Check(
                Native.loum_ecs_meta_primitive(Handle, PrimitiveOf(field.Kind), out var primitive),
                "Describing a field"
            );
            return primitive;
        }
        var name = $"Loum::Meta::{field.TypeName}"; // its own scope: never a component's name
        if (_metaTypes.TryGetValue(name, out var known))
            return known;
        var type = DescribeStruct(0, name, field.Fields ?? []);
        _metaTypes.Add(name, type);
        return type;
    }

    private ulong DescribeStruct(ulong component, string name, IReadOnlyList<ComponentField> fields) =>
        DescribeStruct(
            component,
            name,
            [.. fields.AsValueEnumerable().Select(f => (f.Name, DescribeType(f), f.Count))]
        );

    private static int PrimitiveOf(FieldKind kind) =>
        kind switch
        {
            FieldKind.Bool => Native.MetaBool,
            FieldKind.I8 => Native.MetaI8,
            FieldKind.U8 => Native.MetaU8,
            FieldKind.I16 => Native.MetaI16,
            FieldKind.U16 => Native.MetaU16,
            FieldKind.I32 => Native.MetaI32,
            FieldKind.U32 => Native.MetaU32,
            FieldKind.I64 => Native.MetaI64,
            FieldKind.U64 => Native.MetaU64,
            FieldKind.F32 => Native.MetaF32,
            FieldKind.F64 => Native.MetaF64,
            FieldKind.Entity => Native.MetaEntity,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "A struct has fields, not a primitive."),
        };

    // Reflection's name lists: the names' UTF-8 one after the other, and each one's length.
    private static (byte[] Names, int[] Lengths) Names(IReadOnlyList<string> names)
    {
        var lengths = new int[names.Count];
        var all = new List<byte>();
        for (var i = 0; i < names.Count; i++)
        {
            var bytes = Encoding.UTF8.GetBytes(names[i]);
            lengths[i] = bytes.Length;
            all.AddRange(bytes);
        }
        return ([.. all], lengths);
    }
}
