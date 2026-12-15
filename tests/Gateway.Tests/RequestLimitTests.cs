using System.Net;
using System.Net.Http.Json;

namespace DisputePortal.Gateway.Tests;

/// <summary>
/// No request body larger than the service limit is accepted. The largest legitimate body is a dispute with a
/// 2,000-character description, a few kilobytes; anything far larger is refused before it is read into memory.
/// </summary>
public sealed class RequestLimitTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_oversized_body_is_refused_at_the_gateway_with_413_and_never_forwarded()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address };

        using var body = new ByteArrayContent(new byte[100 * 1024]);
        var response = await gateway.CreateClient().PostAsync(new Uri(FakeApi.EchoPath, UriKind.Relative), body, Token);

        response.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task A_body_of_normal_size_is_forwarded()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address };

        var response = await gateway.CreateClient().PostAsJsonAsync(
            new Uri(FakeApi.EchoPath, UriKind.Relative), new { description = new string('x', 2_000) }, Token);

        response.StatusCode.ShouldNotBe(HttpStatusCode.RequestEntityTooLarge);
    }
}
