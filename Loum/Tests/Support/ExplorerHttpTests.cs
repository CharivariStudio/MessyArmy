using System.Net;
using System.Net.Sockets;

namespace Loum.Tests.Support;

/// <summary>How <see cref="ExplorerHttp"/> reports a request that failed, for whoever reads a failed test.</summary>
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

        Assert.Matches(@"^GET /silent: no answer after \d+ ms$", timeout.Message);
    }
}
