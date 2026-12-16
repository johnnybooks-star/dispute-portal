using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DisputePortal.Contracts.Messaging;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using Polly.Telemetry;
using Polly.Timeout;

namespace DisputePortal.Notifications.Sending;

/// <summary>What became of one attempt to hand a message to the provider.</summary>
internal abstract record SendResult
{
    private SendResult()
    {
    }

    /// <summary>The provider has it.</summary>
    public sealed record Accepted(string ProviderMessageId) : SendResult;

    /// <summary>It didn't get through, and a later attempt might. <paramref name="RetryAfter"/> is the provider's own wait, if it gave one.</summary>
    public sealed record TryAgain(string Error, TimeSpan? RetryAfter = null) : SendResult;

    /// <summary>The circuit is open: the provider was not called, and this attempt does not count against the message.</summary>
    public sealed record NotTried(TimeSpan RetryAfter) : SendResult;

    /// <summary>The provider refused the message itself; another attempt would be refused too.</summary>
    public sealed record Refused(string Error) : SendResult;
}

/// <summary>
/// Calls the messaging provider over <see cref="MessagingApiV1"/>, with a timeout per attempt and a circuit breaker
/// shared by every call this instance makes. It never retries by itself: a failed message waits in the outbox, so a
/// retry survives a restart and is spaced out over minutes, not milliseconds.
/// </summary>
internal sealed class MessagingProviderClient(HttpClient http, MessagingProviderResilience resilience)
{
    public async Task<SendResult> SendAsync(Guid idempotencyKey, SendMessageRequest message, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await resilience.Pipeline.ExecuteAsync(
                static async (state, token) =>
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, MessagingApiV1.SendPath)
                    {
                        Content = JsonContent.Create(state.message),
                    };
                    request.Headers.Add(MessagingApiV1.IdempotencyKeyHeader, state.idempotencyKey.ToString());
                    return await state.http.SendAsync(request, token);
                },
                (http, message, idempotencyKey),
                cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadFromJsonAsync<SendMessageResponse>(cancellationToken);
                return string.IsNullOrWhiteSpace(body?.MessageId)
                    ? new SendResult.TryAgain("Unreadable answer")
                    : new SendResult.Accepted(body.MessageId);
            }

            var error = $"HTTP {(int)response.StatusCode}";
            return MessagingProviderResilience.IsTransient(response.StatusCode)
                ? new SendResult.TryAgain(error, response.Headers.RetryAfter?.Delta)
                : new SendResult.Refused(error);
        }
        catch (BrokenCircuitException open)
        {
            return new SendResult.NotTried(open.RetryAfter ?? resilience.BreakDuration);
        }
        catch (TimeoutRejectedException)
        {
            return new SendResult.TryAgain("Timeout");
        }
        catch (HttpRequestException)
        {
            return new SendResult.TryAgain("Unreachable");
        }
    }

    /// <summary>The address and the key, on every call.</summary>
    public static void Configure(HttpClient http, SendingOptions options)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        http.BaseAddress = options.ProviderAddress;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);

        // The pipeline's attempt timeout bounds each call; HttpClient's own 100 s would only hide it.
        http.Timeout = Timeout.InfiniteTimeSpan;
    }
}

/// <summary>
/// The circuit breaker and attempt timeout around the provider, one per instance, so every call shares the breaker's
/// view of whether the provider is up.
/// </summary>
internal sealed class MessagingProviderResilience
{
    public const string Name = "messaging-provider";

    public MessagingProviderResilience(IOptions<SendingOptions> options, TimeProvider clock, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(options);
        var settings = options.Value;
        BreakDuration = settings.BreakDuration;

        var failure = new PredicateBuilder<HttpResponseMessage>()
            .Handle<HttpRequestException>()
            .Handle<TimeoutRejectedException>()
            .HandleResult(response => IsTransient(response.StatusCode));

        Pipeline = new ResiliencePipelineBuilder<HttpResponseMessage> { Name = Name, TimeProvider = clock }
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions<HttpResponseMessage>
            {
                ShouldHandle = failure,
                FailureRatio = settings.FailureRatio,
                MinimumThroughput = settings.MinimumThroughput,
                SamplingDuration = settings.SamplingDuration,
                BreakDuration = settings.BreakDuration,
            })
            .AddTimeout(settings.AttemptTimeout)
            .ConfigureTelemetry(new TelemetryOptions
            {
                LoggerFactory = loggerFactory,

                // Only the status code is logged, never a response that could echo a message back.
                ResultFormatter = (_, result) => result is HttpResponseMessage response ? (int)response.StatusCode : result?.GetType().Name,

                // The service copes with an outage as designed: messages wait in the outbox. Alerts come from metrics.
                SeverityProvider = args => args.Event.Severity is ResilienceEventSeverity.Error or ResilienceEventSeverity.Critical
                    ? ResilienceEventSeverity.Warning
                    : args.Event.Severity,
            })
            .Build();
    }

    public ResiliencePipeline<HttpResponseMessage> Pipeline { get; }

    public TimeSpan BreakDuration { get; }

    /// <summary>
    /// Answers a later attempt could change: the provider struggling (5xx, 429, 408), and refused credentials (401,
    /// 403), which mean our key is wrong or being rotated. Throwing a message away for our own configuration mistake
    /// would punish the client for it, so those wait, and the error log says why.
    /// </summary>
    public static bool IsTransient(HttpStatusCode status) =>
        (int)status >= 500 || status is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout
            or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
}
