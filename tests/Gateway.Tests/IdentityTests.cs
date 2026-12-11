using System.Net.Http.Json;

namespace DisputePortal.Gateway.Tests;

/// <summary>
/// The API trusts the X-Customer-Id header to know whose data to return, so only the gateway may set it. A browser
/// that sends one must never reach another client's data.
/// </summary>
public sealed class IdentityTests
{
    private const string Victim = "0193f1a2-0000-7000-8000-00000000beef";
    private const string DemoClient = "0193f1a2-5a1e-7000-8000-00000000d001";

    [Fact]
    public async Task A_customer_id_sent_by_the_browser_is_removed_when_nobody_is_signed_in()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address };

        var echo = await SendAsCallerAsync(gateway, Victim);

        echo.CustomerId.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_gateway_replaces_a_customer_id_sent_by_the_browser_with_the_signed_in_client()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address, DemoCustomerId = DemoClient };

        var echo = await SendAsCallerAsync(gateway, Victim);

        echo.CustomerId.ShouldBe(DemoClient);
    }

    [Fact]
    public async Task A_customer_id_that_is_not_a_guid_stops_the_gateway_from_starting()
    {
        await using var gateway = new GatewayFactory { DemoCustomerId = "not-a-guid" };

        Should.Throw<InvalidOperationException>(() => gateway.CreateClient());
    }

    private static async Task<FakeApi.EchoResponse> SendAsCallerAsync(GatewayFactory gateway, string customerId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, FakeApi.EchoPath);
        request.Headers.Add("X-Customer-Id", customerId);
        var response = await gateway.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);
        return (await response.Content.ReadFromJsonAsync<FakeApi.EchoResponse>(TestContext.Current.CancellationToken))!;
    }
}
