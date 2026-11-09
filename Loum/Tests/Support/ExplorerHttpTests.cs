using System.Net;
using System.Net.Sockets;
#if LOUM_EXPLORER
using System.Diagnostics;
using Loum.Ecs;
#endif

namespace Loum.Tests.Support;

/// <summary>
/// How <see cref="ExplorerHttp"/> reports a request that failed, for whoever reads a failed test, and
/// how long it waits: past the front's own patience (#82).
/// </summary>
public sealed class ExplorerHttpTests
{
    [Fact]
    public void A_request_with_no_answer_reads_as_a_timeout_naming_its_path_and_its_wait()
    {
        // The system accepts its connections and nothing ever answers them: a server stalled. The
        // short timeout is HttpClient's own, the one that cancels a send rather than faulting it.
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        using var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds(100) };
        var port = ((IPEndPoint)silent.LocalEndpoint).Port;

        var timeout = Assert.Throws<TimeoutException>(() =>
            ExplorerHttp.Send(port, HttpMethod.Get, "/silent", static () => { }, client)
        );

        Assert.Matches(
            @"^GET /silent: no answer after \d+ ms, 1 send\(s\), \d+ answer call\(s\), longest gap between them \d+ ms; "
                + @"thread pool: \d+ threads, \d+ items queued$",
            timeout.Message
        );
    }

    [Fact]
    public void A_connection_closed_unanswered_before_the_fronts_patience_is_not_sent_again_past_the_start()
    {
        // Only the front's own giving up is sent again: a server dropping requests early fails once
        // the few seconds it may take to start are over, never waiting out the whole timeout.
        using var closing = new TcpListener(IPAddress.Loopback, 0);
        closing.Start();
        var port = ((IPEndPoint)closing.LocalEndpoint).Port;
        void CloseWhatCame()
        {
            while (closing.Pending())
                closing.AcceptTcpClient().Dispose();
        }

        Assert.Throws<HttpRequestException>(() => ExplorerHttp.Send(port, HttpMethod.Get, "/closed", CloseWhatCame));
    }

#if LOUM_EXPLORER // decision 363: serving needs the REST server, which a release build's library lacks
    [Fact]
    public void A_request_held_past_the_fronts_patience_is_answered_once_the_world_is_back()
    {
        // The world's thread held up past the front's 10 s (#82), as on a busy machine: the front
        // closes the connection unanswered, HttpClient sends the GET again on a new one, and it is
        // answered once the thread is back. A 10 s timeout would have given up.
        using var world = new World();
        world.SealComponents();
        var port = ExplorerHttp.Open(p => world.OpenExplorer(p));
        var held = Stopwatch.StartNew();
        void AnswerOnceBack()
        {
            if (held.Elapsed > TimeSpan.FromSeconds(11))
                world.AnswerExplorer();
        }

        var (code, _) = ExplorerHttp.Send(port, HttpMethod.Get, "/nothing", AnswerOnceBack);

        Assert.Equal(HttpStatusCode.NotFound, code);
        Assert.True(held.Elapsed > TimeSpan.FromSeconds(11), $"answered after {held.Elapsed}");
    }
#endif
}
