using Grpc.Core;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Telemetry;
using Polly.Timeout;

namespace DisputePortal.Disputes.Infrastructure.CoreBanking;

/// <summary>
/// The resilience around every core banking call, outermost first: a total timeout, retries, a circuit breaker, and a
/// timeout per attempt. Only failures that another attempt could fix are retried or counted by the breaker; "not
/// found" and "invalid argument" are answers, not failures.
/// </summary>
public static class CoreBankingResilience
{
    public const string Name = "core-banking";

    public static ResiliencePipeline Build(CoreBankingOptions options, TimeProvider clock, ILoggerFactory? loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(options);
        var transient = new PredicateBuilder()
            .Handle<RpcException>(e => e.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded
                or StatusCode.Aborted or StatusCode.ResourceExhausted or StatusCode.Internal)
            .Handle<TimeoutRejectedException>()
            .Handle<HttpRequestException>();

        var builder = new ResiliencePipelineBuilder { Name = Name, TimeProvider = clock }.AddTimeout(options.TotalTimeout);
        if (options.Retries > 0)
        {
            builder.AddRetry(new RetryStrategyOptions
            {
                ShouldHandle = transient,
                MaxRetryAttempts = options.Retries,
                Delay = options.RetryDelay,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
            });
        }

        builder
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions
            {
                ShouldHandle = transient,
                FailureRatio = options.FailureRatio,
                MinimumThroughput = options.MinimumThroughput,
                SamplingDuration = options.SamplingDuration,
                BreakDuration = options.BreakDuration,
            })
            .AddTimeout(options.AttemptTimeout);

        // Retries, timeouts and the breaker opening are logged and counted (the "Polly" meter), so an outage shows up
        // on the dashboard before clients notice.
        if (loggerFactory is not null)
        {
            builder.ConfigureTelemetry(new TelemetryOptions
            {
                LoggerFactory = loggerFactory,

                // Polly would log each call's result, and here that is a client's transactions: personal financial
                // data that must never reach a log. Only the kind of result is logged.
                ResultFormatter = (_, result) => result?.GetType().Name,

                // A failed attempt or the circuit opening is a warning, not an error: the API copes with the outage as
                // designed, and the alert for an outage comes from the metrics, not from error logs.
                SeverityProvider = args => args.Event.Severity is ResilienceEventSeverity.Error or ResilienceEventSeverity.Critical
                    ? ResilienceEventSeverity.Warning
                    : args.Event.Severity,
            });
        }

        return builder.Build();
    }
}
