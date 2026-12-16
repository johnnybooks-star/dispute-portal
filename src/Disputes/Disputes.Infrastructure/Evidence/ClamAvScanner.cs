using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using DisputePortal.Disputes.Application;
using Microsoft.Extensions.Logging;

namespace DisputePortal.Disputes.Infrastructure.Evidence;

/// <summary>
/// Scans documents with a ClamAV daemon over its INSTREAM command: the bytes are sent in chunks, each with its length
/// first, ending with a zero length, and clamd answers "stream: OK" or "stream: &lt;signature&gt; FOUND". Nothing is
/// written to disk on either side. If clamd doesn't answer in time, the document is not kept.
/// </summary>
internal sealed partial class ClamAvScanner(EvidenceOptions options, ILogger<ClamAvScanner> logger) : IMalwareScanner
{
    private const int ChunkSize = 64 * 1024;

    public async Task<MalwareVerdict> ScanAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        var (host, port) = Endpoint(options.ClamAv!);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Timeout);

        string reply;
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, timeout.Token);
            await using var stream = client.GetStream();

            // "z" commands end with a null byte, and so does the reply.
            await stream.WriteAsync("zINSTREAM\0"u8.ToArray(), timeout.Token);
            var length = new byte[4];
            for (var offset = 0; offset < content.Length; offset += ChunkSize)
            {
                var chunk = content.Slice(offset, Math.Min(ChunkSize, content.Length - offset));
                BinaryPrimitives.WriteUInt32BigEndian(length, (uint)chunk.Length);
                await stream.WriteAsync(length, timeout.Token);
                await stream.WriteAsync(chunk, timeout.Token);
            }

            BinaryPrimitives.WriteUInt32BigEndian(length, 0);
            await stream.WriteAsync(length, timeout.Token);
            reply = await ReadReplyAsync(stream, timeout.Token);
        }
        catch (Exception e) when (e is SocketException or IOException
            || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new MalwareScannerUnavailableException("The malware scanner did not answer.", e);
        }

        if (reply.EndsWith(" OK", StringComparison.Ordinal))
        {
            return MalwareVerdict.Clean;
        }

        if (reply.EndsWith(" FOUND", StringComparison.Ordinal))
        {
            var threat = reply["stream: ".Length..^" FOUND".Length];
            LogFound(logger, threat);
            return MalwareVerdict.Infected(threat);
        }

        // "INSTREAM size limit exceeded. ERROR" and the like: the scan did not happen, so nothing is kept.
        throw new MalwareScannerUnavailableException($"The malware scanner could not scan the document: {reply}");
    }

    private static async Task<string> ReadReplyAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var reply = new List<byte>();
        var buffer = new byte[256];
        while (reply.Count < 4096)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                break;
            }

            var end = Array.IndexOf(buffer, (byte)0, 0, read);
            reply.AddRange(buffer.AsSpan(0, end < 0 ? read : end).ToArray());
            if (end >= 0)
            {
                break;
            }
        }

        return Encoding.ASCII.GetString([.. reply]).Trim();
    }

    private static (string Host, int Port) Endpoint(string address)
    {
        var colon = address.LastIndexOf(':');
        return colon > 0 && int.TryParse(address[(colon + 1)..], out var port)
            ? (address[..colon], port)
            : (address, 3310);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The malware scanner refused a document: {Threat}")]
    private static partial void LogFound(ILogger logger, string threat);
}

/// <summary>For local environments without a scanner, where <see cref="EvidenceOptions.AllowUnscanned"/> is set.</summary>
internal sealed class NoMalwareScanner : IMalwareScanner
{
    public Task<MalwareVerdict> ScanAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken) =>
        Task.FromResult(MalwareVerdict.NotScanned);
}
