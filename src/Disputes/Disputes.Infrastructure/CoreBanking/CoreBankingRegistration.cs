using DisputePortal.Disputes.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Proto = DisputePortal.Contracts.CoreBanking.V1;

namespace DisputePortal.Disputes.Infrastructure.CoreBanking;

public static class CoreBankingRegistration
{
    /// <summary>Every key the API writes to Valkey starts with this; its Valkey user can reach no others.</summary>
    public const string ValkeyKeyPrefix = "dp:api:";

    /// <summary>
    /// An attempt cut short by its timeout must surface as .NET's own cancellation, which the resilience pipeline
    /// recognises as a timeout and retries; by default gRPC reports it as a CANCELLED status it would not retry.
    /// </summary>
    public static void ConfigureChannel(Grpc.Net.Client.GrpcChannelOptions channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        channel.ThrowOperationCanceledOnCancellation = true;
    }

    /// <summary>
    /// Core banking over gRPC, with a short cache in front of it, when <c>CoreBanking:Address</c> is set; otherwise
    /// the in-process simulation (the single-container demo and tests).
    /// </summary>
    public static IServiceCollection AddCoreBanking(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(CoreBankingOptions.Section).Get<CoreBankingOptions>() ?? new CoreBankingOptions();
        if (options.Address is null)
        {
            return services.AddSingleton<ICoreBanking, SimulatedCoreBanking>();
        }

        services.AddOptions<CoreBankingOptions>().BindConfiguration(CoreBankingOptions.Section).ValidateDataAnnotations().ValidateOnStart();
        services.AddGrpcClient<Proto.CoreBanking.CoreBankingClient>(client => client.Address = options.Address)
            .ConfigureChannel(ConfigureChannel);
        services.AddSingleton(provider => CoreBankingResilience.Build(
            provider.GetRequiredService<IOptions<CoreBankingOptions>>().Value,
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILoggerFactory>()));
        // A short cache in front of it: in memory on each instance, and shared through Valkey when it is configured,
        // under keys only the API's Valkey user can reach (dp:api:*).
        services.AddHybridCache();
        if (configuration.GetConnectionString("Valkey") is { Length: > 0 } valkey)
        {
            services.AddStackExchangeRedisCache(cache =>
            {
                cache.Configuration = valkey;
                cache.InstanceName = ValkeyKeyPrefix;
            });
        }

        return services.AddScoped<ICoreBanking>(provider => new CachedCoreBanking(
            new GrpcCoreBanking(
                provider.GetRequiredService<Proto.CoreBanking.CoreBankingClient>(),
                provider.GetRequiredService<Polly.ResiliencePipeline>()),
            provider.GetRequiredService<Microsoft.Extensions.Caching.Hybrid.HybridCache>(),
            provider.GetRequiredService<IOptions<CoreBankingOptions>>().Value));
    }
}
