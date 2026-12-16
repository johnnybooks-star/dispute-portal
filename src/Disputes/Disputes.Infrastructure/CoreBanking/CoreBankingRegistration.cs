using DisputePortal.Disputes.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Proto = DisputePortal.Contracts.CoreBanking.V1;

namespace DisputePortal.Disputes.Infrastructure.CoreBanking;

public static class CoreBankingRegistration
{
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
    /// Core banking over gRPC when <c>CoreBanking:Address</c> is set, otherwise the in-process simulation (the
    /// single-container demo and tests).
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
        return services.AddScoped<ICoreBanking>(provider => new GrpcCoreBanking(
            provider.GetRequiredService<Proto.CoreBanking.CoreBankingClient>(),
            provider.GetRequiredService<Polly.ResiliencePipeline>()));
    }
}
