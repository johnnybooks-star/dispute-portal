namespace DisputePortal.Disputes.Api.Tests;

/// <summary>
/// The cookie policy (docs/legal/cookie-policy.md) says the portal sets no cookies until sign-in is added. The API's
/// responses, including errors, are checked here; the gateway's own responses are checked in the gateway tests.
/// </summary>
public sealed class CookieTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client = api.CreateClient();

    [Theory]
    [InlineData("/api/v1/status")]
    [InlineData("/api/v2/status")]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task No_response_sets_a_cookie(string path)
    {
        using var response = await _client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

        response.Headers.Contains("Set-Cookie").ShouldBeFalse();
    }
}
