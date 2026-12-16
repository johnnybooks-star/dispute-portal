using System.Diagnostics;
using System.Net;
using DisputePortal.Disputes.Infrastructure.Tests;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;

namespace DisputePortal.Gateway.Tests;

/// <summary>
/// Several gateways sharing Valkey: one rate-limit budget per client across all of them, and one set of session keys,
/// so a session made on one gateway works on the next. If Valkey is down, each gateway still limits on its own.
/// </summary>
public sealed class SharedValkeyTests(ValkeyServer valkey) : IClassFixture<ValkeyServer>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_client_s_budget_is_shared_by_every_gateway()
    {
        await using var api = await FakeApi.StartAsync();
        var client = Guid.CreateVersion7().ToString();
        await using var first = Gateway(api.Address, client, valkey.GatewayConnection);
        await using var second = Gateway(api.Address, client, valkey.GatewayConnection);

        (await first.CreateClient().PostAsync(FakeApi.EchoPath, null, Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await first.CreateClient().PostAsync(FakeApi.EchoPath, null, Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await second.CreateClient().PostAsync(FakeApi.EchoPath, null, Token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var refused = await second.CreateClient().PostAsync(FakeApi.EchoPath, null, Token);
        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        refused.Headers.RetryAfter!.Delta!.Value.ShouldBeGreaterThan(TimeSpan.Zero);
    }

    [Fact]
    public async Task Without_valkey_each_gateway_still_limits_and_requests_are_not_slowed()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = Gateway(api.Address, Guid.CreateVersion7().ToString(), "127.0.0.1:1,abortConnect=false,connectTimeout=200");
        var browser = gateway.CreateClient();
        var clock = Stopwatch.StartNew();

        for (var i = 0; i < 3; i++)
        {
            (await browser.PostAsync(FakeApi.EchoPath, null, Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await browser.PostAsync(FakeApi.EchoPath, null, Token)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task A_session_made_on_one_gateway_is_read_by_another()
    {
        await using var api = await FakeApi.StartAsync();
        await using var first = Gateway(api.Address, Guid.CreateVersion7().ToString(), valkey.GatewayConnection);
        await using var second = Gateway(api.Address, Guid.CreateVersion7().ToString(), valkey.GatewayConnection);
        _ = first.CreateClient();
        _ = second.CreateClient();

        var sealedOnFirst = first.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Protect("session");

        second.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Unprotect(sealedOnFirst).ShouldBe("session");
    }

    private static GatewayFactory Gateway(string api, string client, string valkeyConnection) => new()
    {
        ApiAddress = api,
        DemoCustomerId = client,
        Settings = { ["RateLimits:ChangesPerMinute"] = "3", ["ConnectionStrings:Valkey"] = valkeyConnection },
    };
}
