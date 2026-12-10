using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DisputePortal.Disputes.Api.Tests;

/// <summary>
/// An unhandled exception becomes a 500 problem details response with a trace id, and nothing about the exception
/// (message, type or stack trace) reaches the caller.
/// </summary>
public sealed class ErrorHandlingTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private const string FailingPath = "/test/throw";
    private const string SecretDetail = "connection-string-with-secret";

    [Fact]
    public async Task Unhandled_exceptions_return_problem_details_without_exception_details()
    {
        using var failingApi = api.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddTransient<IStartupFilter, ThrowingEndpointFilter>()));

        var response = await failingApi.CreateClient().GetAsync(
            new Uri(FailingPath, UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldNotContain(SecretDetail);
        body.ShouldNotContain(nameof(InvalidOperationException));
        body.ShouldNotContain("   at ");

        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
    }

    /// <summary>
    /// Adds a request handler that throws, after the application's own pipeline, so the exception passes through the
    /// real error handling.
    /// </summary>
    private sealed class ThrowingEndpointFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Map(FailingPath, branch => branch.Run(_ => throw new InvalidOperationException(SecretDetail)));
        };
    }
}
