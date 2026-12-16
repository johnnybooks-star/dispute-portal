using Microsoft.AspNetCore.DataProtection;
using StackExchange.Redis;

namespace DisputePortal.Gateway;

/// <summary>
/// The gateway's use of Valkey, when <c>ConnectionStrings:Valkey</c> is set: the keys that encrypt session cookies,
/// so every gateway can read a session another one made, and the shared rate-limit counter (<see cref="SharedWindowRateLimiter"/>).
/// Its Valkey user can reach only <c>dp:gateway:*</c> keys and no dangerous commands.
/// </summary>
internal static class Valkey
{
    public const string KeyPrefix = "dp:gateway:";

    public static WebApplicationBuilder AddValkey(this WebApplicationBuilder builder)
    {
        var keys = builder.Services.AddDataProtection().SetApplicationName("dispute-portal-gateway");
        if (builder.Configuration.GetConnectionString("Valkey") is { Length: > 0 } configuration)
        {
            // abortConnect=false: the gateway starts, and keeps serving, while Valkey is down; the rate limiter falls
            // back to counting locally meanwhile.
            var options = ConfigurationOptions.Parse(configuration);
            options.AbortOnConnectFail = false;
            var connection = ConnectionMultiplexer.Connect(options);
            builder.Services.AddSingleton<IConnectionMultiplexer>(connection);
            keys.PersistKeysToStackExchangeRedis(connection, $"{KeyPrefix}data-protection-keys");
        }
        else if (builder.Configuration["DataProtection:KeyDirectory"] is { Length: > 0 } directory)
        {
            keys.PersistKeysToFileSystem(new DirectoryInfo(directory));
        }

        return builder;
    }
}
