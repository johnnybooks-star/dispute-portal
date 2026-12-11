using System.Net;

namespace DisputePortal.Gateway.Tests;

/// <summary>
/// The gateway limits how often one client can call the API, with a smaller budget for changes than for reads. Every
/// change writes timeline and audit rows that can never be deleted, so an unlimited client could flood them.
/// </summary>
public sealed class RateLimitTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Changes_beyond_the_budget_are_refused_with_429_and_a_time_to_wait()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address, Settings = { ["RateLimits:ChangesPerMinute"] = "3" } };
        var client = gateway.CreateClient();

        for (var i = 0; i < 3; i++)
        {
            (await client.PostAsync(FakeApi.EchoPath, null, Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var refused = await client.PostAsync(FakeApi.EchoPath, null, Token);

        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        refused.Headers.RetryAfter!.Delta!.Value.ShouldBeGreaterThan(TimeSpan.Zero);
        refused.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        refused.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
    }

    [Fact]
    public async Task Reads_have_their_own_larger_budget()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory
        {
            ApiAddress = api.Address,
            Settings = { ["RateLimits:ChangesPerMinute"] = "1", ["RateLimits:ReadsPerMinute"] = "5" },
        };
        var client = gateway.CreateClient();

        (await client.PostAsync(FakeApi.EchoPath, null, Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.PostAsync(FakeApi.EchoPath, null, Token)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);

        // Used-up changes do not stop the client reading.
        for (var i = 0; i < 5; i++)
        {
            (await client.GetAsync(FakeApi.EchoPath, Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await client.GetAsync(FakeApi.EchoPath, Token)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task The_web_app_itself_is_not_limited()
    {
        await using var gateway = new GatewayFactory { Settings = { ["RateLimits:ReadsPerMinute"] = "1" } };
        var client = gateway.CreateClient();

        for (var i = 0; i < 5; i++)
        {
            (await client.GetAsync(new Uri("/", UriKind.Relative), Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }
}
