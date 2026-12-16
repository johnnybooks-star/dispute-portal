using DisputePortal.Disputes.Infrastructure.CoreBanking;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace DisputePortal.Disputes.Infrastructure.Tests.CoreBanking;

/// <summary>
/// The core banking cache shared through Valkey, as two API instances use it, with the API's own restricted user.
/// </summary>
public sealed class SharedCacheTests(ValkeyServer valkey) : IClassFixture<ValkeyServer>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task One_instance_s_core_banking_answer_serves_another_instance()
    {
        var bank = new CachedCoreBankingTests.Counting(new SimulatedCoreBanking(TimeProvider.System));
        var client = Guid.CreateVersion7();
        await using var first = Instance();
        await using var second = Instance();

        await Cached(first, bank).ListTransactionsAsync(client, Token);

        // The shared copy is written in the background; another instance asks moments later in practice.
        await using (var connection = await ConnectionMultiplexer.ConnectAsync(valkey.ApiConnection))
        {
            var key = $"{CoreBankingRegistration.ValkeyKeyPrefix}core-banking:transactions:{client:N}";
            for (var wait = 0; wait < 50 && !await connection.GetDatabase().KeyExistsAsync(key); wait++)
            {
                await Task.Delay(50, Token);
            }
        }

        await Cached(second, bank).ListTransactionsAsync(client, Token);

        bank.Lists.ShouldBe(1);
    }

    [Fact]
    public async Task The_api_s_valkey_user_can_reach_only_the_api_s_keys()
    {
        await using var connection = await ConnectionMultiplexer.ConnectAsync(valkey.ApiConnection);
        var database = connection.GetDatabase();

        (await database.StringSetAsync("dp:api:probe", "1", TimeSpan.FromSeconds(5))).ShouldBeTrue();
        await Should.ThrowAsync<RedisServerException>(() => database.StringSetAsync("dp:gateway:probe", "1"));
        (await Should.ThrowAsync<RedisServerException>(() => database.ExecuteAsync("SORT", "dp:api:probe"))).Message.ShouldContain("NOPERM");
    }

    private ServiceProvider Instance()
    {
        var services = new ServiceCollection();
        services.AddHybridCache();
        services.AddStackExchangeRedisCache(cache =>
        {
            cache.Configuration = valkey.ApiConnection;
            cache.InstanceName = CoreBankingRegistration.ValkeyKeyPrefix;
        });
        return services.BuildServiceProvider();
    }

    private static CachedCoreBanking Cached(ServiceProvider instance, CachedCoreBankingTests.Counting bank) =>
        new(bank, instance.GetRequiredService<HybridCache>(), new CoreBankingOptions());
}
