using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Loum.Authoring;

/// <summary>
/// The language server's wire (decision 81): JSON-RPC messages framed as LSP frames them, a
/// <c>Content-Length</c> header, a blank line, then that many bytes of UTF-8 JSON. Hand-rolled on
/// <c>System.Text.Json</c>, so Loum takes no package for it.
/// </summary>
internal sealed class LspConnection(Stream input, Stream output)
{
    private const string LengthHeader = "Content-Length";

    // The longest header line read: a client's headers are a few dozen bytes; more is a broken stream.
    private const int MaxHeaderLine = 1024;

    private readonly Lock _writing = new(); // only the main loop writes today: kept so a frame is never interleaved

    /// <summary>
    /// The next message, or null at the end of the input. A frame with no
    /// <c>Content-Length</c> or with a body that isn't a JSON object throws <see cref="InvalidDataException"/>.
    /// </summary>
    public JsonObject? Read()
    {
        int? length = null;
        while (true)
        {
            if (ReadHeaderLine() is not { } line)
                return null;
            if (line.Length == 0)
                break;
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
                throw new InvalidDataException($"`{line}` isn't an LSP header: `Name: value`.");
            if (
                string.Equals(line[..colon].Trim(), LengthHeader, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(line[(colon + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            )
            {
                length = n;
            }
        }
        if (length is not { } size)
            throw new InvalidDataException($"An LSP frame needs its `{LengthHeader}` header.");
        var body = new byte[size];
        input.ReadExactly(body);
        return JsonNode.Parse(body) as JsonObject ?? throw new InvalidDataException("An LSP message is a JSON object.");
    }

    /// <summary>Writes <paramref name="message"/> as one frame and flushes it.</summary>
    public void Write(JsonObject message)
    {
        var body = Encoding.UTF8.GetBytes(message.ToJsonString());
        var header = Encoding.ASCII.GetBytes(
            string.Create(CultureInfo.InvariantCulture, $"{LengthHeader}: {body.Length}\r\n\r\n")
        );
        lock (_writing)
        {
            output.Write(header);
            output.Write(body);
            output.Flush();
        }
    }

    // One header line, its `\r\n` removed; null at the end of the input before any byte of it.
    private string? ReadHeaderLine()
    {
        var bytes = new List<byte>();
        while (true)
        {
            var b = input.ReadByte();
            if (b < 0)
            {
                return bytes.Count == 0
                    ? null
                    : throw new EndOfStreamException("The input ended inside an LSP header.");
            }
            if (b == '\n')
                break;
            if (bytes.Count == MaxHeaderLine)
                throw new InvalidDataException("An LSP header line is too long.");
            bytes.Add((byte)b);
        }
        if (bytes.Count > 0 && bytes[^1] == '\r')
            bytes.RemoveAt(bytes.Count - 1);
        return Encoding.ASCII.GetString([.. bytes]);
    }
}
