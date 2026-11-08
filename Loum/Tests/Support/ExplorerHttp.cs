using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Loum.Tests.Support;

/// <summary>
/// Talks to a world or a sim serving the Flecs Explorer (decisions 357 to 359): each request
/// answered on the test's thread, as a sim's thread answers between ticks.
/// </summary>
internal static class ExplorerHttp
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10) };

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
    /// own thread, so a connection refused at first is tried again, for a few seconds. A request
    /// left unanswered past the timeout of <paramref name="client"/> (10 s by default) throws
    /// <see cref="TimeoutException"/>.
    /// </summary>
    public static (HttpStatusCode Code, string Body) Send(
        int port,
        HttpMethod method,
        string path,
        Action answer,
        HttpClient? client = null
    )
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            using var request = new HttpRequestMessage(method, $"http://127.0.0.1:{port}{path}");
            var sent = (client ?? Client).SendAsync(request);
            while (!sent.IsCompleted)
            {
                answer();
                Thread.Sleep(5);
            }
            if (sent.IsCompletedSuccessfully)
            {
                using var response = sent.Result;
                return (response.StatusCode, response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            }
            // The client's timeout, the only thing here that cancels: a canceled task holds no exception.
            if (sent.IsCanceled)
                throw new TimeoutException($"{method} {path}: no answer after {clock.ElapsedMilliseconds} ms");
            if (clock.Elapsed > TimeSpan.FromSeconds(5))
                throw sent.Exception!.InnerException!; // !: a faulted send holds its exception
            Thread.Sleep(20); // not listening yet
        }
    }

    /// <summary>A GET answered with 200, its body.</summary>
    public static string Get(int port, string path, Action answer)
    {
        var (code, body) = Send(port, HttpMethod.Get, path, answer);
        Assert.True(code == HttpStatusCode.OK, $"{path}: {code} {body}");
        return body;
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
