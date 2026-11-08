#if LOUM_EXPLORER
using System.Net;
using System.Net.Sockets;
using System.Text;
using Loum.Ecs;
using Loum.Interop;
using Loum.Tests.Support;

namespace Loum.Tests.Ecs;

/// <summary>
/// Loum's own front for the Explorer (decision 362): GET only, its parsing bounded, what isn't a
/// GET the Explorer may make refused before the world hears of it, and a browser page reading the
/// world only from the Explorer's site or this machine.
/// </summary>
public sealed class ExplorerFrontTests
{
    private static (World World, int Port) Serving()
    {
        var world = new World();
        world.SealComponents();
        return (world, ExplorerHttp.Open(p => world.OpenExplorer(p)));
    }

    // Sends `request` as bytes, answering until its reply has come whole; the reply as text.
    private static string Raw(int port, string request, Action answer)
    {
        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, port);
        using var stream = client.GetStream();
        stream.Write(
            Encoding.Latin1.GetBytes(
                request
                    .Replace("HOST", $"127.0.0.1:{port}", StringComparison.Ordinal)
                    .Replace("PORT", $"{port}", StringComparison.Ordinal)
            )
        );
        var reply = new MemoryStream();
        var copied = stream.CopyToAsync(reply); // the front closes after its reply
        while (!copied.Wait(5))
            answer();
        return Encoding.UTF8.GetString(reply.ToArray());
    }

    private static HttpResponseMessage Send(
        int port,
        HttpMethod method,
        string path,
        Action answer,
        params (string Name, string Value)[] headers
    )
    {
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(method, $"http://127.0.0.1:{port}{path}");
        foreach (var (name, value) in headers)
            request.Headers.Add(name, value);
        var sent = client.SendAsync(request);
        while (!sent.Wait(5))
            answer();
        return sent.Result;
    }

    [Theory]
    [InlineData("https://www.flecs.dev")]
    [InlineData("https://flecs.dev")]
    [InlineData("http://localhost:5173")] // a copy of the Explorer served on this machine
    public void A_page_of_the_explorers_site_may_read_and_its_preflight_is_answered(string origin)
    {
        var (world, port) = Serving();
        using (world)
        {
            using var preflight = Send(
                port,
                HttpMethod.Options,
                "/world",
                world.AnswerExplorer,
                ("Origin", origin),
                ("Access-Control-Request-Method", "GET"),
                ("Access-Control-Request-Private-Network", "true")
            );
            using var read = Send(port, HttpMethod.Get, "/world", world.AnswerExplorer, ("Origin", origin));

            Assert.Equal(HttpStatusCode.NoContent, preflight.StatusCode);
            Assert.Equal(origin, Assert.Single(preflight.Headers.GetValues("Access-Control-Allow-Origin")));
            Assert.Equal("GET", Assert.Single(preflight.Headers.GetValues("Access-Control-Allow-Methods")));
            Assert.Equal("true", Assert.Single(preflight.Headers.GetValues("Access-Control-Allow-Private-Network")));
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            Assert.Equal(origin, Assert.Single(read.Headers.GetValues("Access-Control-Allow-Origin")));
        }
    }

    [Fact]
    public void A_page_of_another_site_may_not_read_the_world()
    {
        var (world, port) = Serving();
        using (world)
        {
            using var read = Send(
                port,
                HttpMethod.Get,
                "/world",
                world.AnswerExplorer,
                ("Origin", "https://elsewhere.example")
            );

            Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
            Assert.False(read.Headers.Contains("Access-Control-Allow-Origin"));
        }
    }

    [Theory]
    [InlineData("HELLO\r\n\r\n", "400 Bad Request")]
    [InlineData("GET /world HTTP/2\r\nHost: HOST\r\n\r\n", "400 Bad Request")]
    [InlineData("GET /world\r\n\r\n", "400 Bad Request")]
    [InlineData("GET world HTTP/1.1\r\nHost: HOST\r\n\r\n", "400 Bad Request")]
    [InlineData("GET /world HTTP/1.1\r\n\r\n", "421 Misdirected Request")] // no host named
    [InlineData("GET /world HTTP/1.1\r\nHost: elsewhere.example:PORT\r\n\r\n", "421 Misdirected Request")] // a page rebinding its own name to this machine
    public void A_request_that_isnt_one_the_explorer_takes_is_refused_at_once(string request, string status)
    {
        // Refused by the front itself: no answer of the world's is needed.
        var (world, port) = Serving();
        using (world)
        {
            var reply = Raw(port, request, static () => { });

            Assert.StartsWith($"HTTP/1.1 {status}", reply, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_target_is_taken_up_to_its_bounds_and_no_further()
    {
        var marks = "/query?" + string.Join("&", ValueEnumerable.Range(0, 16).Select(static i => $"k{i}=v")); // 32
        string[] taken = [marks, "/!~", "/" + new string('a', Native.ExplorerMaxRequest - 1)];
        string[] refused =
        [
            "",
            "world",
            marks + "&",
            "/ world",
            "/w\u007f",
            "/w\u00e9",
            "/" + new string('a', Native.ExplorerMaxRequest),
        ];

        Assert.All(taken, static t => Assert.True(ExplorerFront.IsValid(t), t));
        Assert.All(refused, static t => Assert.False(ExplorerFront.IsValid(t), t));
    }

    [Fact]
    public void A_host_is_named_with_its_port_but_on_port_80_where_a_browser_leaves_it_out()
    {
        Assert.Equal(["127.0.0.1:27750", "localhost:27750"], ExplorerFront.HostsOf(27750));
        Assert.Equal(["127.0.0.1:80", "localhost:80", "127.0.0.1", "localhost"], ExplorerFront.HostsOf(80));
    }

    [Theory]
    // Flecs' decoding runs past a value's end into the next key: this is one named `vars`, which
    // the filter refuses by name. Sent as bytes: an HTTP client would escape the `%`.
    [InlineData("/query?a=%7&xxvars=b", "404")]
    [InlineData("/query?a=%", "404")]
    [InlineData("/world?a=%zz", "404")]
    [InlineData("/entity/%7", "404")]
    [InlineData("/query?expr=%28ChildOf%2C%20flecs%29", "200")] // well written: read as Flecs decodes it
    public void A_percent_short_of_two_hex_digits_is_refused_as_flecs_would_read_another_key(
        string target,
        string status
    )
    {
        var (world, port) = Serving();
        using (world)
        {
            var reply = Raw(port, $"GET {target} HTTP/1.1\r\nHost: HOST\r\n\r\n", world.AnswerExplorer);

            Assert.StartsWith($"HTTP/1.1 {status}", reply, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Too_many_parameters_and_too_long_a_head_are_refused_before_any_parser_of_flecs()
    {
        var (world, port) = Serving();
        using (world)
        {
            var parameters = string.Join("&", ValueEnumerable.Range(0, 40).Select(static i => $"k{i}=v"));
            var many = Raw(port, $"GET /query?{parameters} HTTP/1.1\r\nHost: HOST\r\n\r\n", static () => { });
            var head = Raw(port, $"GET /world HTTP/1.1\r\nX-Long: {new string('a', 20_000)}\r\n\r\n", static () => { });

            Assert.StartsWith("HTTP/1.1 400 Bad Request", many, StringComparison.Ordinal);
            Assert.StartsWith("HTTP/1.1 431 Request Header Fields Too Large", head, StringComparison.Ordinal);
            Assert.StartsWith(
                "HTTP/1.1 200 OK",
                Raw(port, "GET /world HTTP/1.1\r\nHost: localhost:PORT\r\n\r\n", world.AnswerExplorer),
                StringComparison.Ordinal
            );
        }
    }
}
#endif
