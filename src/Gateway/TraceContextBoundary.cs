using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;

namespace DisputePortal.Gateway;

/// <summary>
/// Makes the gateway the trust boundary for tracing. Trace context sent by callers on the internet (the traceparent,
/// tracestate and baggage headers) is ignored, so every request starts a new trace inside the gateway. Otherwise a
/// caller could choose the trace id recorded in internal logs and audit records, force sampling, or send baggage to
/// every internal service. The gateway still passes its own trace on to the services it calls.
/// </summary>
internal static class TraceContextBoundary
{
    public static WebApplicationBuilder AddTraceContextBoundary(this WebApplicationBuilder builder)
    {
        // ASP.NET Core reads incoming trace context through the registered propagator. This one reads nothing.
        builder.Services.AddSingleton<DistributedContextPropagator>(new IgnoreInboundContextPropagator());

        // OpenTelemetry's ASP.NET Core instrumentation would otherwise read the same headers again with its own
        // propagator; it skips that when the default is the plain W3C propagator. The setting is process-wide, which
        // is why only the gateway applies it.
        Sdk.SetDefaultTextMapPropagator(new TraceContextPropagator());

        return builder;
    }

    /// <summary>Ignores trace context on incoming requests while writing it normally on outgoing ones.</summary>
    private sealed class IgnoreInboundContextPropagator : DistributedContextPropagator
    {
        private static readonly DistributedContextPropagator Outbound = CreateDefaultPropagator();

        public override IReadOnlyCollection<string> Fields => Outbound.Fields;

        public override void Inject(Activity? activity, object? carrier, PropagatorSetterCallback? setter) =>
            Outbound.Inject(activity, carrier, setter);

        public override void ExtractTraceIdAndState(
            object? carrier,
            PropagatorGetterCallback? getter,
            out string? traceId,
            out string? traceState)
        {
            traceId = null;
            traceState = null;
        }

        public override IEnumerable<KeyValuePair<string, string?>>? ExtractBaggage(
            object? carrier,
            PropagatorGetterCallback? getter) => null;
    }
}
