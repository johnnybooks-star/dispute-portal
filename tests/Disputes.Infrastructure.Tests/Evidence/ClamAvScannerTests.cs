using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.Evidence;
using Microsoft.Extensions.Logging.Abstractions;

namespace DisputePortal.Disputes.Infrastructure.Tests.Evidence;

/// <summary>
/// The ClamAV client against a stand-in clamd that speaks the same INSTREAM protocol: a clean document passes, a
/// threat is reported by name, and a scanner that errs, refuses or hangs means the document is not kept. The real
/// ClamAV is exercised on the compose stack in CI, with the EICAR test file.
/// </summary>
public sealed class ClamAvScannerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_clean_document_passes_and_every_byte_reaches_the_scanner()
    {
        // Larger than one 64 KB chunk, so the document crosses chunk boundaries.
        var document = new byte[200_000];
        System.Security.Cryptography.RandomNumberGenerator.Fill(document);
        await using var clamd = FakeClamd.Start("stream: OK");

        var verdict = await Scanner(clamd).ScanAsync(document, Token);

        verdict.ShouldBe(MalwareVerdict.Clean);
        verdict.Scan.ShouldBe(MalwareScan.Clean);
        (await clamd.ReceivedAsync()).ShouldBe(document);
    }

    [Fact]
    public async Task A_threat_is_reported_by_name()
    {
        await using var clamd = FakeClamd.Start("stream: Win.Test.EICAR_HDB-1 FOUND");

        var verdict = await Scanner(clamd).ScanAsync(Encoding.ASCII.GetBytes("X5O!P%@AP"), Token);

        verdict.IsInfected.ShouldBeTrue();
        verdict.Threat.ShouldBe("Win.Test.EICAR_HDB-1");
    }

    [Fact]
    public async Task A_scanner_error_means_the_document_is_not_kept()
    {
        await using var clamd = FakeClamd.Start("INSTREAM size limit exceeded. ERROR");

        await Should.ThrowAsync<MalwareScannerUnavailableException>(() => Scanner(clamd).ScanAsync(new byte[10], Token));
    }

    [Fact]
    public async Task A_scanner_that_is_not_there_means_the_document_is_not_kept()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var scanner = new ClamAvScanner(new EvidenceOptions { ClamAv = $"127.0.0.1:{port}" }, NullLogger<ClamAvScanner>.Instance);

        await Should.ThrowAsync<MalwareScannerUnavailableException>(() => scanner.ScanAsync(new byte[10], Token));
    }

    [Fact]
    public async Task A_scanner_that_never_answers_times_out_and_the_document_is_not_kept()
    {
        await using var clamd = FakeClamd.Start(reply: null);
        var scanner = new ClamAvScanner(
            new EvidenceOptions { ClamAv = clamd.Address, Timeout = TimeSpan.FromMilliseconds(300) }, NullLogger<ClamAvScanner>.Instance);

        var started = DateTimeOffset.UtcNow;
        await Should.ThrowAsync<MalwareScannerUnavailableException>(() => scanner.ScanAsync(new byte[10], Token));
        (DateTimeOffset.UtcNow - started).ShouldBeLessThan(TimeSpan.FromSeconds(5));
    }

    private static ClamAvScanner Scanner(FakeClamd clamd) =>
        new(new EvidenceOptions { ClamAv = clamd.Address }, NullLogger<ClamAvScanner>.Instance);

    /// <summary>
    /// Accepts one connection, checks the INSTREAM command, reassembles the chunks and answers with
    /// <c>reply</c> (null: never answers).
    /// </summary>
    private sealed class FakeClamd : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task<byte[]> _received;
        private readonly CancellationTokenSource _stop = new();

        private FakeClamd(string? reply)
        {
            _listener.Start();
            _received = ServeAsync(reply);
        }

        public string Address => $"127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

        public static FakeClamd Start(string? reply) => new(reply);

        public Task<byte[]> ReceivedAsync() => _received;

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            try
            {
                await _received;
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or IOException)
            {
                // A test that never let the scan finish.
            }

            _stop.Dispose();
        }

        private async Task<byte[]> ServeAsync(string? reply)
        {
            using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
            await using var stream = client.GetStream();

            var command = new byte["zINSTREAM\0".Length];
            await stream.ReadExactlyAsync(command, _stop.Token);
            Encoding.ASCII.GetString(command).ShouldBe("zINSTREAM\0");

            using var document = new MemoryStream();
            var length = new byte[4];
            while (true)
            {
                await stream.ReadExactlyAsync(length, _stop.Token);
                var size = BinaryPrimitives.ReadUInt32BigEndian(length);
                if (size == 0)
                {
                    break;
                }

                var chunk = new byte[size];
                await stream.ReadExactlyAsync(chunk, _stop.Token);
                document.Write(chunk);
            }

            if (reply is null)
            {
                await Task.Delay(Timeout.Infinite, _stop.Token);
            }

            await stream.WriteAsync(Encoding.ASCII.GetBytes(reply + "\0"), _stop.Token);
            return document.ToArray();
        }
    }
}
