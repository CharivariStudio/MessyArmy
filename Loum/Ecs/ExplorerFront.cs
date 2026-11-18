using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Loum.Interop;

namespace Loum.Ecs;

/// <summary>
/// Loum's own front for the Flecs Explorer (decision 362): a small HTTP/1.1 listener on 127.0.0.1
/// answering GET only, its parsing bounded and memory-safe, so Flecs' own HTTP parser never meets a
/// socket. Its threads (CSharpRules D4's third exception, a tool beside the sim) only read a
/// request, refuse what isn't a GET the Explorer may make, and wait: each GET is handed to the
/// world's REST server on the world's thread, by <see cref="Answer"/>, between ticks. A page in a
/// browser may read the replies from the Explorer's own site only, or one served on this machine.
/// One request a connection, closed after its reply.
/// </summary>
internal sealed class ExplorerFront : IDisposable
{
    private const int MostHead = 16 * 1024; // a request's line and headers, in bytes
    private const int MostDrained = 64 * 1024; // what a client still sends after its reply, read and dropped
    private static readonly TimeSpan Lingering = TimeSpan.FromSeconds(1); // and for how long at most
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10); // a request's whole life

    // The Flecs Explorer's site: a page from it may read the world.
    private static readonly string[] Sites = ["https://www.flecs.dev", "https://flecs.dev"];

    private readonly TcpListener _listener;
    private readonly string[] _hosts; // the names a request may give this machine by: a rebinding page names another
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<Waiting> _waiting = new();
    private readonly Task _accepting;

    private sealed record Waiting(string Target, TaskCompletionSource<(int Code, byte[] Body)> Reply);

    /// <summary>Listens on 127.0.0.1:<paramref name="port"/> at once.</summary>
    /// <exception cref="SocketException">The port can't be listened on: another program has it, or it isn't allowed.</exception>
    public ExplorerFront(int port)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _hosts = HostsOf(port);
        try
        {
            _listener.Start();
        }
        catch
        {
            _stop.Dispose();
            throw;
        }
        _accepting = Task.Run(AcceptAsync);
    }

    /// <summary>
    /// The names a request may give this machine by, on <paramref name="port"/>: a browser leaves
    /// HTTP's own port, 80, out of its Host.
    /// </summary>
    internal static string[] HostsOf(int port)
    {
        const int Web = 80;
        string[] named =
        [
            string.Create(CultureInfo.InvariantCulture, $"127.0.0.1:{port}"),
            string.Create(CultureInfo.InvariantCulture, $"localhost:{port}"),
        ];
        return port == Web ? [.. named, "127.0.0.1", "localhost"] : named;
    }

    /// <summary>
    /// Answers the GETs waiting, each with <paramref name="request"/> (its target to its HTTP
    /// status and body), on the world's thread: the only place the world is read.
    /// </summary>
    public void Answer(Func<string, (int Code, byte[] Body)> request)
    {
        while (_waiting.TryDequeue(out var waiting))
        {
            try
            {
                _ = waiting.Reply.TrySetResult(request(waiting.Target));
            }
            catch
            {
                _ = waiting.Reply.TrySetResult((500, Error("the world couldn't answer")));
                throw;
            }
        }
    }

    /// <summary>Stops listening; a request still waiting is answered 503.</summary>
    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        while (_waiting.TryDequeue(out var waiting))
            _ = waiting.Reply.TrySetResult((503, Error("the Explorer has closed")));
        _ = _accepting.Wait(TimeSpan.FromSeconds(1)); // its loop ends once the listener stops
        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (true)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception e)
                when (e
                        is OperationCanceledException
                            or SocketException
                            or ObjectDisposedException
                            or InvalidOperationException
                )
            {
                return; // stopped, the listener's Stop landing before or during an accept ("Not listening")
            }
            _ = ServeAsync(client); // each connection on its own, its failures its own
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                // Inside the try: the Explorer may close, its token with it, before this starts.
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                deadline.CancelAfter(Patience);
                var stream = client.GetStream();
                var reply = await ReplyAsync(stream, deadline.Token).ConfigureAwait(false);
                await stream.WriteAsync(reply, deadline.Token).ConfigureAwait(false);
                // A lingering close: this side done, what the client still sends read and dropped,
                // so it reads the reply before the connection ends. Closed with bytes unread (a head
                // refused as too long), Windows resets it, the reply lost with the reset.
                client.Client.Shutdown(SocketShutdown.Send);
                await DrainAsync(stream).ConfigureAwait(false);
            }
            catch (Exception e)
                when (e is IOException or OperationCanceledException or SocketException or ObjectDisposedException)
            {
                // The client went, or took too long, or the Explorer closed: nothing more to say.
            }
        }
    }

    // Reads and drops what the client sends until it closes, at most MostDrained bytes for at most
    // Lingering, or until the Explorer closes.
    private async Task DrainAsync(NetworkStream stream)
    {
        using var lingering = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        lingering.CancelAfter(Lingering);
        var buffer = new byte[4096];
        for (var drained = 0; drained < MostDrained; )
        {
            var got = await stream.ReadAsync(buffer, lingering.Token).ConfigureAwait(false);
            if (got == 0)
                return;
            drained += got;
        }
    }

    // One request's reply: refused at once when it isn't a GET the Explorer may make, else the
    // world's answer, waited for.
    private async Task<byte[]> ReplyAsync(NetworkStream stream, CancellationToken token)
    {
        if (await ReadHeadAsync(stream, token).ConfigureAwait(false) is not { } head)
            return Plain(431, null, "the request's head is longer than the Explorer reads, or never ended");
        var lines = head.Split("\r\n");
        var line = lines[0].Split(' ');
        if (line.Length != 3 || !line[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
            return Plain(400, null, "not an HTTP/1 request");
        string? origin = null,
            host = null;
        var privateNetwork = false;
        foreach (var header in lines.AsSpan(1))
        {
            var colon = header.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
                continue;
            var name = header[..colon].Trim();
            var value = header[(colon + 1)..].Trim();
            if (name.Equals("Origin", StringComparison.OrdinalIgnoreCase))
                origin = value;
            else if (name.Equals("Host", StringComparison.OrdinalIgnoreCase))
                host = value;
            else if (name.Equals("Access-Control-Request-Private-Network", StringComparison.OrdinalIgnoreCase))
                privateNetwork = value.Equals("true", StringComparison.OrdinalIgnoreCase);
        }
        // A page that rebinds its own name to this machine reads as its own site, sending no Origin:
        // its requests name that site as their host.
        if (host is null || !_hosts.AsValueEnumerable().Contains(host, StringComparer.OrdinalIgnoreCase))
            return Plain(421, null, "a request for another host than this machine (decision 362)");
        if (origin is not null && !MayRead(origin))
            return Plain(403, null, "a page of another site may not read the world (decision 362)");
        var (method, target) = (line[0], line[1]);
        if (method == "OPTIONS")
            return Preflight(origin, privateNetwork);
        if (method != "GET")
            return Plain(405, origin, "the Explorer is read-only (decision 359)");
        if (!IsValid(target))
            return Plain(400, origin, "not a request the Explorer takes: too long, or too many parameters");
        var waiting = new Waiting(
            target,
            new TaskCompletionSource<(int, byte[])>(TaskCreationOptions.RunContinuationsAsynchronously)
        );
        _waiting.Enqueue(waiting);
        var (code, body) = await waiting.Reply.Task.WaitAsync(token).ConfigureAwait(false);
        return Reply(code, origin, body, "");
    }

    // The request's line and headers, as bytes taken one for one; null when longer than MostHead
    // or when the client stops before their end.
    private static async Task<string?> ReadHeadAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[MostHead];
        var read = 0;
        while (read < buffer.Length)
        {
            var got = await stream.ReadAsync(buffer.AsMemory(read), token).ConfigureAwait(false);
            if (got == 0)
                return null;
            read += got;
            var end = buffer.AsSpan(0, read).IndexOf("\r\n\r\n"u8);
            if (end >= 0)
                return Encoding.Latin1.GetString(buffer, 0, end);
        }
        return null;
    }

    /// <summary>
    /// Whether <paramref name="target"/> is a GET target the REST server takes whole (the native
    /// side checks it again): "/" and a path, its parameters no more than Flecs' parser holds,
    /// printable ASCII but a space.
    /// </summary>
    internal static bool IsValid(string target)
    {
        if (target.Length is 0 or > Native.ExplorerMaxRequest || target[0] != '/')
            return false;
        var marks = 0;
        foreach (var c in target)
        {
            if (c is < '!' or > '~')
                return false;
            if (c is '?' or '&' or '=')
                marks++;
        }
        return marks <= Native.ExplorerMaxParams;
    }

    // The Explorer's own site, or a page served on this machine (a copy of the Explorer).
    private static bool MayRead(string origin) =>
        Sites.AsValueEnumerable().Contains(origin, StringComparer.OrdinalIgnoreCase)
        || (
            Uri.TryCreate(origin, UriKind.Absolute, out var site)
            && site.Scheme is "http" or "https"
            && site.Host is "localhost" or "127.0.0.1"
        );

    private static byte[] Preflight(string? origin, bool privateNetwork) =>
        Reply(
            204,
            origin,
            [],
            "Access-Control-Allow-Methods: GET\r\nAccess-Control-Max-Age: 600\r\n"
                + (privateNetwork ? "Access-Control-Allow-Private-Network: true\r\n" : "")
        );

    private static byte[] Plain(int code, string? origin, string message) => Reply(code, origin, Error(message), "");

    private static byte[] Error(string message) => Encoding.UTF8.GetBytes($"{{\"error\": \"{message}\"}}");

    private static byte[] Reply(int code, string? origin, byte[] body, string headers)
    {
        var head = new StringBuilder();
        head.Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {code} {Reason(code)}\r\n");
        head.Append("Content-Type: application/json\r\n");
        head.Append(CultureInfo.InvariantCulture, $"Content-Length: {body.Length}\r\n");
        head.Append("Connection: close\r\n");
        if (origin is not null)
            head.Append(CultureInfo.InvariantCulture, $"Access-Control-Allow-Origin: {origin}\r\nVary: Origin\r\n");
        head.Append(headers).Append("\r\n");
        return [.. Encoding.ASCII.GetBytes(head.ToString()), .. body];
    }

    private static string Reason(int code) =>
        code switch
        {
            200 => "OK",
            204 => "No Content",
            400 => "Bad Request",
            403 => "Forbidden",
            404 => "Not Found",
            405 => "Method Not Allowed",
            421 => "Misdirected Request",
            431 => "Request Header Fields Too Large",
            500 => "Internal Server Error",
            503 => "Service Unavailable",
            _ => "Status",
        };
}
