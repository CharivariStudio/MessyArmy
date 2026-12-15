using Loum.Ecs;
using Loum.Interop;
using Loum.Tests.Support;
#if LOUM_EXPLORER
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
#endif

namespace Loum.Tests.Ecs;

/// <summary>
/// The Flecs Explorer's server (decisions 261 and 357 to 361): a world served read-only on
/// 127.0.0.1, its components shown field by field once described, its requests answered only when
/// the world's thread asks, between ticks.
/// </summary>
public sealed class ExplorerTests
{
    private struct Gauge
    {
        public int Value;
        public long Big;
        public bool On;
    }

    private struct Shy
    {
        public int Value;
    }

    private struct Twin
    {
        public int A;
        public int B;
    }

    private struct Mark;

    private static World NewWorld()
    {
        var world = new World();
        world.Register<Gauge>(ComponentKind.State);
        world.Register<Shy>(ComponentKind.State);
        world.Register<Twin>(ComponentKind.State);
        world.Register<Mark>(ComponentKind.Tag);
        world.SealComponents();
        return world;
    }

    private static readonly ComponentField[] GaugeFields =
    [
        new("Value", FieldKind.I32),
        new("Big", FieldKind.I64),
        new("On", FieldKind.Bool),
    ];

#if LOUM_EXPLORER // decision 363: serving needs the REST server, which a release build's library lacks
    [Fact]
    public void A_world_shows_a_described_component_field_by_field_and_refuses_every_edit()
    {
        using var world = NewWorld();
        var probe = world.CreateEntity();
        world.Set(
            probe,
            new Gauge
            {
                Value = -7, // signed: an i32
                Big = 1L << 40,
                On = true,
            }
        );
        world.Set(probe, new Shy { Value = 3 });
        world.Describe<Gauge>(GaugeFields);
        var port = ExplorerHttp.Open(p => world.OpenExplorer(p));

        var body = ExplorerHttp.Get(port, ExplorerHttp.Entity(probe.Id), world.AnswerExplorer);

        // Flecs writes a 64-bit integer as a string, which JSON's numbers can't hold whole; a
        // component not described shows no value.
        Assert.Contains("{\"Value\":-7, \"Big\":\"1099511627776\", \"On\":true}", body, StringComparison.Ordinal);
#if LOUM_NAMES
        var shy = "Loum::Tests::Ecs::ExplorerTests::Shy";
#else
        var shy = $"#{world.Id<Shy>() & uint.MaxValue}"; // release: no names
#endif
        Assert.Contains($"\"{shy}\":null", body, StringComparison.Ordinal);
        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Delete, HttpMethod.Post })
        {
            var (code, refusal) = ExplorerHttp.Send(port, method, ExplorerHttp.Entity(probe.Id), world.AnswerExplorer);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, code);
            Assert.Contains("read-only (decision 359)", refusal, StringComparison.Ordinal);
        }
        Assert.True(world.IsAlive(probe)); // the delete refused
        Assert.Equal(-7, world.Get<Gauge>(probe).Value);
    }

    [Fact]
    public void A_request_reaches_the_world_as_the_client_wrote_it()
    {
        // Flecs decodes a path and its values before the front sees them: the GET handed on is
        // encoded again, so a query's spaces, commas and brackets arrive whole.
        using var world = NewWorld();
        var port = ExplorerHttp.Open(p => world.OpenExplorer(p));

        var body = ExplorerHttp.Get(
            port,
            $"/query?expr={Uri.EscapeDataString("(ChildOf, flecs)")}&values=false",
            world.AnswerExplorer
        );

        Assert.Contains("loum_spawned", body, StringComparison.Ordinal); // Loum's marker for a spawned prefab, named
    }

    [Theory]
    // Decision 359: only what reads. The commands' capture writes the world through a GET.
    [InlineData("/commands/capture")]
    [InlineData("/commands/frame/1")]
    [InlineData("/nothing")]
    // A named query's `vars`: when they don't parse, Flecs leaves its log function swapped.
    [InlineData("/query?vars=x")]
    [InlineData("/query?name=x&vars=y")]
    [InlineData("/query?vars")]
    [InlineData("/query?expr=x&vars=&name=y")]
    [InlineData("/query?expr=x?vars=y")] // Flecs splits at a second `?` too
    // A negative page: Flecs replies with the query's iterator unfinished.
    [InlineData("/query?expr=x&limit=-1")]
    [InlineData("/query?expr=x&offset=-1")]
    [InlineData("/query?expr=x&limit=%2D1")]
    [InlineData("/query?expr=x&limit=1234567890")] // past what atoi can take
    [InlineData("/query?expr=x&limit=99999999999")]
    [InlineData("/query?expr=x&limit=")]
    public void A_get_of_anything_but_what_reads_is_not_found_and_the_world_serves_on(string path)
    {
        using var world = NewWorld();
        var probe = world.CreateEntity();
        world.Set(probe, new Gauge { Value = 4 });
        world.Describe<Gauge>(GaugeFields);
        var port = ExplorerHttp.Open(p => world.OpenExplorer(p));

        var (code, body) = ExplorerHttp.Send(port, HttpMethod.Get, path, world.AnswerExplorer);

        Assert.Equal(HttpStatusCode.NotFound, code);
        Assert.Contains("not something the Explorer reads (decision 359)", body, StringComparison.Ordinal);
        Assert.Contains(
            "\"Value\":4,",
            ExplorerHttp.Get(port, ExplorerHttp.Entity(probe.Id), world.AnswerExplorer),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void What_flecs_would_leave_undone_is_refused_and_what_it_finishes_is_read()
    {
        // Past the filter, the debug-Flecs build crashed on `vars`' next `/query`, its capture of the
        // log calling itself, and at the world's end on a negative page, its iterator unfinished.
        using var world = NewWorld();
        world.Set(world.CreateEntity(), new Gauge { Value = 4 });
        using var query = world.Query().With<Gauge>(Access.Read).Build();
        var port = ExplorerHttp.Open(p => world.OpenExplorer(p));
        var named = $"/query?name=%23{query.Id & uint.MaxValue}";

        foreach (
            var refused in new[] { $"{named}&vars={new string('a', 600)}", $"{named}&limit=-1", $"{named}&offset=-1" }
        )
        {
            Assert.Equal(
                HttpStatusCode.NotFound,
                ExplorerHttp.Send(port, HttpMethod.Get, refused, world.AnswerExplorer).Code
            );
        }

        foreach (
            var read in new[]
            {
                named,
                $"{named}&limit=5&offset=0",
                $"{named}&limit=0",
                $"{named}&limit=999999999",
                $"{named}&varsity=x",
            }
        )
        {
            Assert.Contains(
                "\"results\"",
                ExplorerHttp.Get(port, read, world.AnswerExplorer),
                StringComparison.Ordinal
            );
        }
        Assert.Contains(
            "unresolved identifier 'Nope'",
            ExplorerHttp.Send(port, HttpMethod.Get, "/query?expr=Nope", world.AnswerExplorer).Body,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Two_worlds_serve_on_two_ports_each_its_own()
    {
        using var first = NewWorld();
        using var second = NewWorld();
        first.Describe<Gauge>(GaugeFields);
        second.Describe<Gauge>(GaugeFields);
        var one = first.CreateEntity();
        var two = second.CreateEntity();
        first.Set(one, new Gauge { Value = 1 });
        second.Set(two, new Gauge { Value = 2 });
        var a = ExplorerHttp.Open(p => first.OpenExplorer(p));
        var b = ExplorerHttp.Open(p => second.OpenExplorer(p));

        Assert.Contains(
            "\"Value\":1,",
            ExplorerHttp.Get(a, ExplorerHttp.Entity(one.Id), first.AnswerExplorer),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "\"Value\":2,",
            ExplorerHttp.Get(b, ExplorerHttp.Entity(two.Id), second.AnswerExplorer),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_port_taken_is_refused_at_once_and_one_out_of_range_too()
    {
        using var world = NewWorld();
        var port = ExplorerHttp.FreePort();
        var taken = new TcpListener(IPAddress.Loopback, port);
        taken.Start();
        try
        {
            var refused = Assert.Throws<InvalidOperationException>(() => world.OpenExplorer(port));
            Assert.Contains($"Port {port}", refused.Message, StringComparison.Ordinal);
            Assert.False(world.Serving);
        }
        finally
        {
            taken.Stop();
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => world.OpenExplorer(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.OpenExplorer(65_536));

        world.OpenExplorer(port); // freed: it serves

        Assert.True(world.Serving);
        Assert.Throws<InvalidOperationException>(() => world.OpenExplorer(ExplorerHttp.FreePort()));
        world.CloseExplorer();
        Assert.False(world.Serving);
    }

    [Fact]
    public void A_serving_world_shows_flecs_statistics_of_its_frames()
    {
        // Decisions 358, 364 and 367: the module is the world's from its creation, so it's read
        // before any frame; its systems run in each frame. Flecs reads the time itself, through its
        // process-wide clock, so no test can hold it: what's asserted here holds however long a
        // loaded machine stalls a frame (#417), the wall clock's own check apart, below.
        using var world = NewWorld();
        var port = ExplorerHttp.Open(p => world.OpenExplorer(p));
        var before = ExplorerHttp.Get(port, "/stats/world", world.AnswerExplorer);

        var framed = FramedSeconds(world);
        var stats = ExplorerHttp.Get(port, "/stats/world?period=1s", world.AnswerExplorer);
        var pipeline = ExplorerHttp.Get(port, "/stats/pipeline?name=all", world.AnswerExplorer);
        var (code, _) = ExplorerHttp.Send(port, HttpMethod.Get, "/stats/world?period=1y", world.AnswerExplorer);

        Assert.Contains("\"entities.count\":{\"avg\":[0,", before, StringComparison.Ordinal);
        Assert.True(ExplorerHttp.LastAverage(stats, "entities.count") > 0, stats);
        // The frame's own time, in seconds: its 3 ms at least, no more than all the frames took.
        Assert.InRange(ExplorerHttp.LastAverage(stats, "performance.frame_time"), 0.0029, framed);
        // Frames counted, at most one every 3 ms; a stalled one can bring the rate down to near nothing.
        Assert.InRange(ExplorerHttp.LastAverage(stats, "performance.fps"), double.Epsilon, 340.0);
        Assert.True(ExplorerHttp.Sampled(stats, "entities.count") >= 1, stats);
        Assert.Contains(
            "\"name\":\"flecs.stats.WorldStats.Monitor1s\",\"disabled\":false",
            pipeline,
            StringComparison.Ordinal
        );
        // Decision 368: the pipeline monitor, which allocates every frame, is off.
        Assert.DoesNotContain("flecs.stats.PipelineStats", pipeline, StringComparison.Ordinal); // a system off isn't listed
        Assert.Equal(HttpStatusCode.BadRequest, code);
    }

    [Fact]
    public void A_serving_worlds_windows_turn_on_the_wall_clock()
    {
        // Decision 364: the window's 60 slots turn on the wall clock, one each 1/60 s the frames took, the first
        // frame's guessed 1/60 s with them. On sim time, 20 frames of 1/20 s would be a second and fill 55 or more.
        // The bound is the time the frames took, so a loaded machine stalling them can't fail it (#417): on a quiet
        // one, about 70 ms, it's a few slots, far from 55. Frames stalled 0.87 s or more bring it to 55: it passes then
        // and no longer tells the two clocks apart, so only a pass on a quiet machine shows the wall clock.
        using var world = NewWorld();
        var port = ExplorerHttp.Open(p => world.OpenExplorer(p));

        var framed = FramedSeconds(world);
        var stats = ExplorerHttp.Get(port, "/stats/world?period=1s", world.AnswerExplorer);

        Assert.InRange(ExplorerHttp.Sampled(stats, "entities.count"), 1, (int)(framed * 60) + 3);
    }

    // 20 frames of about 3 ms, a tick's work each: how long they took, in seconds.
    private static double FramedSeconds(World world)
    {
        var framing = Stopwatch.StartNew();
        for (var frame = 0; frame < 20; frame++)
        {
            world.BeginFrame();
            Thread.Sleep(3);
            world.EndFrame();
        }
        return framing.Elapsed.TotalSeconds;
    }

    [Fact]
    public void A_world_serving_on_sim_time_turns_its_windows_by_the_frame()
    {
        // Decision 372: every frame a 1/20 s tick long, whatever it takes; its time and the
        // frames per second are still measured on the wall clock.
        using var world = NewWorld();
        Assert.Throws<ArgumentOutOfRangeException>(() => world.OpenExplorer(ExplorerHttp.FreePort(), -1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            world.OpenExplorer(ExplorerHttp.FreePort(), Native.ExplorerMaxFrameUs + 1)
        );
        var port = ExplorerHttp.Open(p => world.OpenExplorer(p, 50_000));

        _ = FramedSeconds(world);
        var stats = ExplorerHttp.Get(port, "/stats/world?period=1s", world.AnswerExplorer);

        Assert.InRange(ExplorerHttp.Sampled(stats, "entities.count"), 55, 60); // 20 frames of 1/20 s: the whole second
        // Frames counted, at most one every 3 ms of the wall clock. A stalled one can bring the rate below the sim's 20
        // a second (#417), so no floor tells the wall clock's rate from the sim's here.
        Assert.InRange(ExplorerHttp.LastAverage(stats, "performance.fps"), double.Epsilon, 340.0);
    }

    [Fact]
    public void A_flag_of_a_reflection_type_lives_as_long_as_its_world()
    {
        // Flecs makes each flag a child of its type, which the structs using the type point into.
        using var world = NewWorld();
        _ = world.DescribeBits("Probe::Kept", ["calm"]);
        var port = ExplorerHttp.Open(p => world.OpenExplorer(p));

        var flag = Number(
            ExplorerHttp.Get(port, "/entity/Probe::Kept/calm?entity_id=true", world.AnswerExplorer),
            "id"
        );

        Assert.Equal(LoumStatus.InUse, RawNative.loum_ecs_entity_delete(world.Handle, flag));
    }

    // The number after `"name":` in a reply, a 64-bit one that Flecs writes as a string too.
    private static ulong Number(string body, string name)
    {
        var at = body.IndexOf($"\"{name}\":", StringComparison.Ordinal);
        Assert.True(at >= 0, body);
        var rest = body.AsSpan(at + name.Length + 3).TrimStart('"');
        return ulong.Parse(rest[..rest.IndexOfAnyExceptInRange('0', '9')], CultureInfo.InvariantCulture);
    }
#endif

    [Fact]
    public void The_native_side_frames_a_serving_world_outside_its_loops()
    {
        using var world = NewWorld();
        var handle = world.Handle;
#if LOUM_EXPLORER
        Assert.Equal(LoumStatus.NotFound, RawNative.loum_ecs_explorer_frame_begin(handle)); // not serving
        Assert.Equal(LoumStatus.NotFound, RawNative.loum_ecs_explorer_frame_end(handle));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_explorer_open(handle, 0));
        Assert.Equal(LoumStatus.NotFound, RawNative.loum_ecs_explorer_frame_end(handle)); // none open
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_explorer_frame_begin(handle));
        Assert.Equal(LoumStatus.AlreadyExists, RawNative.loum_ecs_explorer_frame_begin(handle));
        world.Set(world.CreateEntity(), new Gauge { Value = 1 });
        using var query = world.Query().With<Gauge>(Access.Read).Build();
        LoumStatus ending = default;
        foreach (var _ in query)
            ending = RawNative.loum_ecs_explorer_frame_end(handle);
        Assert.Equal(LoumStatus.Iterating, ending); // Flecs' systems read the world
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_explorer_frame_end(handle));
        LoumStatus beginning = default;
        foreach (var _ in query)
            beginning = RawNative.loum_ecs_explorer_frame_begin(handle);
        Assert.Equal(LoumStatus.Iterating, beginning);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_explorer_frame_begin(handle));
        LoumStatus closing = default;
        foreach (var _ in query)
            closing = RawNative.loum_ecs_explorer_close(handle);
        Assert.Equal(LoumStatus.Iterating, closing); // its frame stays open
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_explorer_close(handle)); // its frame closed first
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_explorer_open(handle, 0));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_explorer_frame_begin(handle));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_explorer_frame_end(handle));
#else
        // Decision 365: no statistics in a release build's library.
        Assert.Equal(LoumStatus.Unavailable, RawNative.loum_ecs_explorer_frame_begin(handle));
        Assert.Equal(LoumStatus.Unavailable, RawNative.loum_ecs_explorer_frame_end(handle));
#endif
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_explorer_frame_begin(0));
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_explorer_frame_end(0));
    }

    [Fact]
    public unsafe void The_native_side_answers_a_valid_get_of_a_world_serving_outside_its_loops()
    {
        // Decision 362: Flecs' parser holds no more than 32 of '?', '&' and '=', and a request line
        // no space: the native side checks a target again, whatever the front let through.
        using var world = NewWorld();
        var handle = world.Handle;
        int code = 0,
            length = 0;
        LoumStatus Request(string target, ulong into = ulong.MaxValue)
        {
            var bytes = System.Text.Encoding.Latin1.GetBytes(target); // byte for byte: a non-ASCII one reaches the native side
            int asked = 0,
                size = 0;
            LoumStatus status;
            fixed (byte* t = bytes)
            {
                status = RawNative.loum_ecs_explorer_request(
                    into == ulong.MaxValue ? handle : into,
                    t,
                    bytes.Length,
                    &asked,
                    &size
                );
            }
            (code, length) = (asked, size);
            return status;
        }
        LoumStatus Reply(byte[] into)
        {
            fixed (byte* i = into)
            {
                return RawNative.loum_ecs_explorer_reply(handle, i, into.Length);
            }
        }

#if LOUM_EXPLORER
        Assert.Equal(LoumStatus.NotFound, Request("/world"));
        Assert.Equal(LoumStatus.NotFound, RawNative.loum_ecs_explorer_close(handle));
#endif
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_explorer_open(0, 0));
#if LOUM_EXPLORER
        // Decision 372: a frame on sim time is 1 µs to a second long.
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_explorer_open(handle, -1));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_explorer_open(handle, Native.ExplorerMaxFrameUs + 1));
#endif
#if LOUM_EXPLORER
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_explorer_open(handle, 0));
        Assert.Equal(LoumStatus.AlreadyExists, RawNative.loum_ecs_explorer_open(handle, 0));
        Assert.Equal(LoumStatus.NotFound, Reply([])); // nothing asked yet
        string[] bad =
        [
            "world",
            "/ world",
            "/w\u00e9",
            "/w\u007f", // the last ASCII, not printable
            "/query?" + string.Join("&", ValueEnumerable.Range(0, 16).Select(static i => $"k{i}=v")) + "&", // 33 marks
            "/" + new string('a', Native.ExplorerMaxRequest), // a byte too long
        ];
        foreach (var target in bad)
            Assert.Equal(LoumStatus.BadArgument, Request(target));
        Assert.Equal(
            LoumStatus.Ok,
            Request("/query?" + string.Join("&", ValueEnumerable.Range(0, 16).Select(static i => $"k{i}=v")))
        ); // 32 marks: whole
        Assert.Equal(LoumStatus.Ok, Request("/" + new string('a', Native.ExplorerMaxRequest - 1))); // as long as it may be
        Assert.Equal(LoumStatus.Ok, Request("/commands/capture"));
        Assert.Equal(404, code);
        Assert.Equal(LoumStatus.BadArgument, Reply(new byte[length - 1])); // too small: kept
        var body = new byte[length];
        Assert.Equal(LoumStatus.Ok, Reply(body));
        Assert.Contains(
            "not something the Explorer reads",
            System.Text.Encoding.UTF8.GetString(body),
            StringComparison.Ordinal
        );
        Assert.Equal(LoumStatus.NotFound, Reply(body)); // taken
        world.Set(world.CreateEntity(), new Gauge { Value = 1 });
        using var query = world.Query().With<Gauge>(Access.Read).Build();
        LoumStatus inLoop = default;
        foreach (var _ in query)
            inLoop = Request("/world");
        Assert.Equal(LoumStatus.Iterating, inLoop); // a reply reads the world
        LoumStatus closing = default;
        foreach (var _ in query)
            closing = RawNative.loum_ecs_explorer_close(handle);
        Assert.Equal(LoumStatus.Iterating, closing);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_explorer_close(handle));
        LoumStatus opening = default;
        foreach (var _ in query)
            opening = RawNative.loum_ecs_explorer_open(handle, 0);
        Assert.Equal(LoumStatus.Iterating, opening); // Flecs writes its build info onto the world
        Assert.Equal(LoumStatus.BadWorld, Request("/world", 0));
#else
        // Decision 363: no REST code, every export says so before anything else.
        Assert.Equal(LoumStatus.Unavailable, Reply([]));
        Assert.Equal(LoumStatus.Unavailable, Request("/world"));
        Assert.Equal(LoumStatus.Unavailable, RawNative.loum_ecs_explorer_close(handle));
        Assert.Equal(LoumStatus.Unavailable, RawNative.loum_ecs_explorer_open(handle, 0));
        Assert.Throws<NotSupportedException>(() => world.OpenExplorer(ExplorerHttp.FreePort()));
#endif
    }

    [Fact]
    public void A_component_is_described_only_when_its_members_fill_it_and_only_once()
    {
        // Flecs deletes a type whose description fails: a component is laid out first on a scratch
        // type, and left untouched, value and all, when the members don't fill it.
        using var world = NewWorld();
        var probe = world.CreateEntity();
        world.Set(
            probe,
            new Gauge
            {
                Value = 5,
                Big = 6,
                On = true,
            }
        );
        world.Set(probe, new Shy { Value = 7 });
        world.Set(probe, new Twin { A = 8, B = 9 });

        var tooSmall = Assert.Throws<LoumNativeException>(() => world.Describe<Gauge>([new("Value", FieldKind.I32)]));
        Assert.Contains("isn't the component's size", tooSmall.Message, StringComparison.Ordinal);
        Assert.Equal(5, world.Get<Gauge>(probe).Value);
        Assert.Throws<LoumNativeException>(() => world.Describe<Gauge>([.. GaugeFields, new("More", FieldKind.I64)]));
        Assert.True(world.IsAlive(probe));
        // Its size, but aligned on more than it is: Flecs would read it where C# didn't write it.
        var aligned = Assert.Throws<LoumNativeException>(() => world.Describe<Twin>([new("AB", FieldKind.U64)]));
        Assert.Contains("isn't the component's size", aligned.Message, StringComparison.Ordinal);
        Assert.Equal(9, world.Get<Twin>(probe).B);
        world.Describe<Twin>([new("A", FieldKind.I32), new("B", FieldKind.I32)]);

        world.Describe<Gauge>(GaugeFields);

        var twice = Assert.Throws<LoumNativeException>(() => world.Describe<Gauge>(GaugeFields));
        Assert.Contains("already", twice.Message, StringComparison.Ordinal);
        Assert.Equal(5, world.Get<Gauge>(probe).Value);
    }

    [Fact]
    public unsafe void The_native_side_refuses_a_bad_description()
    {
        using var world = NewWorld();
        var handle = world.Handle;
        ulong i32 = 0,
            type = 0;
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_meta_primitive(handle, Native.MetaI32, &i32));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_meta_primitive(handle, 0, &type));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_meta_primitive(handle, Native.MetaEntity + 1, &type));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_meta_primitive(handle, Native.MetaI32, null));

        LoumStatus Bits(string name, params string[] bits) => BitsIn(handle, name, bits);
        LoumStatus BitsIn(ulong into, string name, string[] bits)
        {
            var nameBytes = System.Text.Encoding.UTF8.GetBytes(name);
            var all = System.Text.Encoding.UTF8.GetBytes(string.Concat(bits));
            var lengths = bits.AsValueEnumerable().Select(static b => b.Length).ToArray();
            ulong made = 0;
            fixed (
                byte* n = nameBytes,
                    a = all
            )
            fixed (int* l = lengths)
            {
                return RawNative.loum_ecs_meta_bits(into, n, nameBytes.Length, a, all.Length, l, lengths.Length, &made);
            }
        }
        Assert.Equal(LoumStatus.Ok, Bits("Probe::Flags", "calm", "", "grit"));
        Assert.Equal(LoumStatus.AlreadyExists, Bits("Probe::Flags", "calm"));
        Assert.Equal(LoumStatus.BadArgument, Bits("Probe::Twice", "calm", "calm"));
        Assert.Equal(LoumStatus.BadArgument, Bits("Probe::Dotted", "happiness.value"));
        Assert.Equal(LoumStatus.BadArgument, Bits("", "calm"));
        Assert.Equal(
            LoumStatus.BadArgument,
            Bits("Probe::Many", [.. ValueEnumerable.Range(0, 33).Select(static i => $"b{i}")])
        );
        Assert.Equal(LoumStatus.BadArgument, Bits("Probe::Unnamed", "", "")); // Flecs makes no flags type of none
        Assert.Equal(LoumStatus.BadWorld, BitsIn(0, "Probe::Nowhere", ["calm"]));
        Assert.Equal(LoumStatus.BadArgument, Bits("Probe::None"));

        LoumStatus Struct(ulong component, string name, string[] members, ulong[] types, int[] counts)
        {
            var nameBytes = System.Text.Encoding.UTF8.GetBytes(name);
            var all = System.Text.Encoding.UTF8.GetBytes(string.Concat(members));
            var lengths = members.AsValueEnumerable().Select(static m => m.Length).ToArray();
            ulong made = 0;
            fixed (
                byte* n = nameBytes,
                    a = all
            )
            fixed (int* l = lengths)
            fixed (ulong* t = types)
            fixed (int* c = counts)
            {
                return RawNative.loum_ecs_meta_struct(
                    handle,
                    component,
                    n,
                    nameBytes.Length,
                    a,
                    all.Length,
                    l,
                    t,
                    c,
                    types.Length,
                    &made
                );
            }
        }
        var plain = world.CreateEntity();
        Assert.Equal(LoumStatus.Ok, Struct(0, "Probe::Pair", ["a", "b"], [i32, i32], [1, 2]));
        Assert.Equal(LoumStatus.AlreadyExists, Struct(0, "Probe::Pair", ["a"], [i32], [1]));
        Assert.Equal(LoumStatus.BadArgument, Struct(0, "Probe::None", [], [], []));
        Assert.Equal(LoumStatus.BadArgument, Struct(0, "Probe::Empty", [""], [i32], [1]));
        Assert.Equal(LoumStatus.BadArgument, Struct(0, "Probe::NoType", ["a"], [plain.Id], [1]));
        Assert.Equal(LoumStatus.BadArgument, Struct(0, "Probe::Zero", ["a"], [i32], [0]));
        Assert.Equal(LoumStatus.BadArgument, Struct(0, "Probe::Huge", ["a"], [i32], [65_536]));
        Assert.Equal(LoumStatus.UnknownComponent, Struct(plain.Id, "", ["Value"], [i32], [1]));
        Assert.Equal(LoumStatus.BadArgument, Struct(world.Id<Mark>(), "", ["Value"], [i32], [1])); // a tag holds no data
        Assert.Equal(LoumStatus.WrongSize, Struct(world.Id<Shy>(), "", ["A", "B"], [i32, i32], [1, 1]));
        using var query = world.Query().With<Gauge>(Access.Read).Build();
        world.Set(world.CreateEntity(), new Gauge { Value = 1 });
        LoumStatus inLoop = default;
        foreach (var _ in query)
            inLoop = Struct(world.Id<Shy>(), "", ["Value"], [i32], [1]);
        Assert.Equal(LoumStatus.Iterating, inLoop);
        LoumStatus bitsInLoop = default;
        foreach (var _ in query)
            bitsInLoop = Bits("Probe::InLoop", "calm");
        Assert.Equal(LoumStatus.Iterating, bitsInLoop);
        Assert.Equal(LoumStatus.Ok, Struct(world.Id<Shy>(), "", ["Value"], [i32], [1]));
        // The world first: a bad one before any argument.
        Assert.Equal(
            LoumStatus.BadWorld,
            RawNative.loum_ecs_meta_struct(0, 0, null, 0, null, 0, null, null, null, 0, null)
        );
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_entity_new_named(0, null, 0, null));

        // Laid out in 64 bits: an array past the largest component is refused before Flecs
        // multiplies its size in 32.
        ulong u64 = 0;
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_meta_primitive(handle, Native.MetaU64, &u64));
        Assert.Equal(LoumStatus.BadArgument, Struct(0, "Probe::Large", ["a"], [u64], [65_535]));
        Assert.Equal(LoumStatus.Ok, Struct(0, "Probe::Fits", ["a"], [u64], [8_192]));

        // A reflection type lives as long as its world: the structs using it point into it.
        Assert.Equal(LoumStatus.InUse, RawNative.loum_ecs_entity_delete(handle, world.Id<Shy>()));
        Assert.Equal(LoumStatus.InUse, RawNative.loum_ecs_entity_delete(handle, Made("Probe::Kept")));

        // A world freed or never made.
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_meta_primitive(0, Native.MetaI32, &type));
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_explorer_reply(0, null, 0));
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_explorer_close(0));

        ulong Made(string name)
        {
            var nameBytes = System.Text.Encoding.UTF8.GetBytes(name);
            var bit = System.Text.Encoding.UTF8.GetBytes("calm");
            var length = bit.Length;
            ulong made = 0;
            fixed (
                byte* n = nameBytes,
                    b = bit
            )
            {
                Assert.Equal(
                    LoumStatus.Ok,
                    RawNative.loum_ecs_meta_bits(handle, n, nameBytes.Length, b, bit.Length, &length, 1, &made)
                );
            }
            return made;
        }
    }

    [Fact]
    public unsafe void A_named_entity_takes_a_plain_name_once_outside_a_loop()
    {
        using var world = NewWorld();
        var handle = world.Handle;
        LoumStatus Named(string name)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(name);
            ulong made = 0;
            fixed (byte* n = bytes)
            {
                return RawNative.loum_ecs_entity_new_named(handle, n, bytes.Length, &made);
            }
        }

        Assert.Equal(LoumStatus.Ok, Named("probe::one"));
        Assert.Equal(LoumStatus.AlreadyExists, Named("probe::one"));
        Assert.Equal(LoumStatus.BadArgument, Named(""));
        Assert.Equal(LoumStatus.BadArgument, Named("probe.one"));
        world.Set(world.CreateEntity(), new Gauge { Value = 1 });
        using var query = world.Query().With<Gauge>(Access.Read).Build();
        LoumStatus inLoop = default;
        foreach (var _ in query)
            inLoop = Named("probe::two");
        Assert.Equal(LoumStatus.Iterating, inLoop);
        var first = world.CreateEntity("probe::three");
        Assert.NotEqual(first, world.CreateEntity("probe::three")); // a name taken: anonymous, never a failed build
    }
}
