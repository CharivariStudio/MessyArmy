using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Loum.Tests.Support;

/// <summary>
/// Talks to a world or a sim serving the Flecs Explorer (decisions 357 to 359): each request
/// answered on the test's thread, as a sim's thread answers between ticks.
/// </summary>
internal static class ExplorerHttp
{
    // A request's whole wait, long enough that only a real hang reaches it: a busy CI machine has
    // left one unanswered for more than 10 s (#82).
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(60) };

    // The front's own patience (ExplorerFront.Patience): past it, it closes a connection unanswered.
    private static readonly TimeSpan FrontPatience = TimeSpan.FromSeconds(10);

    /// <summary>A port nothing listens on now.</summary>
    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>
    /// Opens a server with <paramref name="open"/> on a free port, trying another when the one
    /// picked was taken in between (<see cref="FreePort"/> frees it before the server takes it).
    /// </summary>
    public static int Open(Action<int> open)
    {
        for (var attempt = 0; ; attempt++)
        {
            var port = FreePort();
            try
            {
                open(port);
                return port;
            }
            catch (InvalidOperationException taken)
                when (attempt < 4 && taken.Message.Contains($"Port {port} can't", StringComparison.Ordinal)) { }
        }
    }

    /// <summary>
    /// Sends <paramref name="method"/> <paramref name="path"/> to 127.0.0.1:<paramref name="port"/>,
    /// calling <paramref name="answer"/> until its reply comes. The server starts listening on its
    /// own thread, so a connection refused at first is tried again, for a few seconds. One the front
    /// closed unanswered, its patience spent, HttpClient sends again itself, on a new connection;
    /// should it give up, so does this, a busy machine being no hang. A request
    /// left unanswered past the timeout of <paramref name="client"/> (60 s by default) throws
    /// <see cref="TimeoutException"/>, saying what the wait was spent on.
    /// </summary>
    public static (HttpStatusCode Code, string Body) Send(
        int port,
        HttpMethod method,
        string path,
        Action answer,
        HttpClient? client = null
    )
    {
        var used = client ?? Client;
        var clock = Stopwatch.StartNew();
        var sends = 0;
        var answers = 0;
        var longestGap = 0L;
        while (true)
        {
            sends++;
            var attempt = Stopwatch.StartNew();
            using var request = new HttpRequestMessage(method, $"http://127.0.0.1:{port}{path}");
            var sent = used.SendAsync(request);
            var gap = Stopwatch.StartNew();
            while (!sent.IsCompleted)
            {
                longestGap = Math.Max(longestGap, gap.ElapsedMilliseconds);
                gap.Restart();
                answer();
                answers++;
                Thread.Sleep(5);
            }
            if (sent.IsCompletedSuccessfully)
            {
                using var response = sent.Result;
                return (response.StatusCode, response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            }
            // The client's timeout, the only thing here that cancels: a canceled task holds no exception.
            if (sent.IsCanceled)
                throw NoAnswer(null);
            // The front's own giving up, HttpClient's own sending again given up too (its timer a
            // little early on Windows' coarse clock): sent again. Closed sooner, it's tried again
            // only while the server may still be starting, below.
            if (attempt.Elapsed >= FrontPatience - TimeSpan.FromSeconds(1))
            {
                if (clock.Elapsed > used.Timeout)
                    throw NoAnswer(sent.Exception?.InnerException);
                continue;
            }
            if (clock.Elapsed > TimeSpan.FromSeconds(5))
                throw sent.Exception!.InnerException!; // !: a faulted send holds its exception
            Thread.Sleep(20); // not listening yet
        }

        // Where the wait went: a long gap between answers is this thread held up; answers on time
        // with work queued is the server's side, whose sockets the thread pool serves.
        // The last connection's end, when the front closed it, is kept as the inner exception.
        TimeoutException NoAnswer(Exception? last) =>
            new(
                $"{method} {path}: no answer after {clock.ElapsedMilliseconds} ms, {sends} send(s), "
                    + $"{answers} answer call(s), longest gap between them {longestGap} ms; "
                    + $"thread pool: {ThreadPool.ThreadCount} threads, {ThreadPool.PendingWorkItemCount} items queued",
                last
            );
    }

    /// <summary>A GET answered with 200, its body.</summary>
    public static string Get(int port, string path, Action answer)
    {
        var (code, body) = Send(port, HttpMethod.Get, path, answer);
        Assert.True(code == HttpStatusCode.OK, $"{path}: {code} {body}");
        return body;
    }

    /// <summary>
    /// Flecs' summary of the world served on <paramref name="port"/>, which its pipeline copies as
    /// each tick's frame ends, before Flecs counts that frame: the last tick's.
    /// </summary>
    public static JsonElement Summary(int port, Action answer)
    {
        using var reply = JsonDocument.Parse(Get(port, "/entity/flecs/core/World?values=true", answer));
        return reply.RootElement.GetProperty("components").GetProperty("flecs.stats.WorldSummary").Clone();
    }

    /// <summary>The last average of statistic <paramref name="name"/> in a <c>/stats/world</c> reply (decision 358).</summary>
    public static double LastAverage(string body, string name) => Averages(body, name)[^1];

    /// <summary>How many of a window's slots hold a sample of <paramref name="name"/>: Flecs' timers fill them.</summary>
    public static int Sampled(string body, string name) =>
        Averages(body, name).AsValueEnumerable().Count(static average => average != 0);

    private static double[] Averages(string body, string name)
    {
        var from = $"\"{name}\":{{\"avg\":[";
        var at = body.IndexOf(from, StringComparison.Ordinal);
        Assert.True(at >= 0, $"{name} in {body}");
        return
        [
            .. body[(at + from.Length)..body.IndexOf(']', at)]
                .Split(',')
                .AsValueEnumerable()
                .Select(static value => double.Parse(value, CultureInfo.InvariantCulture)),
        ];
    }

    /// <summary>
    /// An entity's path in the Explorer's API: by its id, which every build has; its low 32 bits,
    /// the ones Flecs' `#id` reads (the high ones count a recycled id's generations).
    /// </summary>
    public static string Entity(ulong id) => $"/entity/{Uri.EscapeDataString($"#{id & uint.MaxValue}")}?values=true";
}
