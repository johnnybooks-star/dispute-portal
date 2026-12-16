using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using DisputePortal.Contracts.Messaging;
using Microsoft.Extensions.Options;

namespace DisputePortal.BankSimulator.Messaging;

/// <summary>
/// Settings for the simulated messaging provider, under "Messaging". Faults are off by default, as for core banking.
/// </summary>
public sealed class MessagingProviderOptions
{
    public const string Section = "Messaging";

    /// <summary>The plain HTTP port the provider listens on, apart from the gRPC and management ports.</summary>
    [Range(1, 65535)]
    public int Port { get; set; } = 8082;

    /// <summary>The key callers must present as a bearer token. Empty refuses every call.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Added to every accepted call after it is recorded, so a caller that gives up has still been heard.</summary>
    [Range(0, 60_000)]
    public int LatencyMilliseconds { get; set; }

    /// <summary>The share of calls answered 503, from 0 (none) to 1 (all).</summary>
    [Range(0.0, 1.0)]
    public double FailureRate { get; set; }

    /// <summary>The first this many calls after start answer 503: a short outage on demand.</summary>
    [Range(0, 1_000_000)]
    public int FailFirstCalls { get; set; }
}

/// <summary>
/// Stands in for the bank's messaging gateway: accepts SMS and push messages over <see cref="MessagingApiV1"/> and
/// remembers them by idempotency key. Nothing is delivered anywhere; tests and the compose stack read what arrived.
/// </summary>
public sealed class SimulatedMessagingProvider
{
    private readonly ConcurrentDictionary<Guid, AcceptedMessage> _accepted = new();
    private int _calls;

    /// <summary>A message the provider accepted, once per idempotency key however often it was sent.</summary>
    public sealed record AcceptedMessage(string MessageId, SendMessageRequest Request);

    /// <summary>Every call that reached the provider, refused ones and repeats included.</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>The distinct messages accepted: what the client would have received.</summary>
    public IReadOnlyCollection<AcceptedMessage> Accepted => _accepted.Values.ToList();

    /// <summary>Maps the send endpoint. Over the network it is reached on <see cref="MessagingProviderOptions.Port"/>, the only HTTP/1 port besides management.</summary>
    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapPost(MessagingApiV1.SendPath, SendAsync);
    }

    private static async Task<IResult> SendAsync(
        HttpContext http,
        SendMessageRequest request,
        SimulatedMessagingProvider provider,
        IOptionsMonitor<MessagingProviderOptions> settings)
    {
        var options = settings.CurrentValue;
        var call = Interlocked.Increment(ref provider._calls);

        if (!Authorised(http.Request.Headers.Authorization.ToString(), options.ApiKey))
        {
            return Results.Unauthorized();
        }

        if (!Guid.TryParse(http.Request.Headers[MessagingApiV1.IdempotencyKeyHeader], out var key))
        {
            return Results.Problem($"The {MessagingApiV1.IdempotencyKeyHeader} header must be a UUID.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (Problem(request) is { } problem)
        {
            return Results.Problem(problem, statusCode: StatusCodes.Status400BadRequest);
        }

        // A random draw from the system's generator, not System.Random, to keep the project's predictable-random rule.
        if (call <= options.FailFirstCalls || (options.FailureRate > 0 && RandomNumberGenerator.GetInt32(1_000_000) < options.FailureRate * 1_000_000))
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        var accepted = provider._accepted.GetOrAdd(key, _ => new AcceptedMessage($"msg_{Guid.CreateVersion7():N}", request));
        if (accepted.Request != request)
        {
            return Results.Problem("This idempotency key was used for a different message.", statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        // The message is recorded before the delay, as a real provider would have accepted it, so a caller that times
        // out and tries again proves the idempotency key: the client still gets one message.
        if (options.LatencyMilliseconds > 0)
        {
            await Task.Delay(options.LatencyMilliseconds, http.RequestAborted);
        }

        return Results.Accepted(value: new SendMessageResponse(accepted.MessageId));
    }

    private static string? Problem(SendMessageRequest request) =>
        !MessagingApiV1.Channels.Contains(request.Channel) ? "Unknown channel."
        : request.Recipient == Guid.Empty ? "A recipient is required."
        : string.IsNullOrWhiteSpace(request.Body) || request.Body.Length > MessagingApiV1.MaxBodyLength ? "The body must be 1 to 160 characters."
        : null;

    // Compared as hashes in constant time, so the answer's timing says nothing about the key.
    private static bool Authorised(string header, string apiKey)
    {
        const string scheme = "Bearer ";
        if (apiKey.Length == 0 || !header.StartsWith(scheme, StringComparison.Ordinal))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(header[scheme.Length..])),
            SHA256.HashData(Encoding.UTF8.GetBytes(apiKey)));
    }
}
