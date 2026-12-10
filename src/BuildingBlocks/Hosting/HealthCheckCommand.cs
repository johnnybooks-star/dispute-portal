namespace DisputePortal.BuildingBlocks.Hosting;

/// <summary>
/// Lets a container check its own health. The runtime images contain no shell, curl or wget, so the container health
/// check runs the application itself: <c>dotnet DisputePortal.Gateway.dll --healthcheck</c>. It calls the local
/// readiness endpoint and exits with 0 when healthy and 1 otherwise.
/// </summary>
public static class HealthCheckCommand
{
    public const string Argument = "--healthcheck";

    /// <summary>
    /// Runs the health check when <see cref="Argument"/> is present and returns the process exit code;
    /// returns <c>null</c> when the application should start normally.
    /// </summary>
    public static async Task<int?> TryRunAsync(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (!args.Contains(Argument, StringComparer.Ordinal))
        {
            return null;
        }

        // ASPNETCORE_HTTP_PORTS can list several ports separated by semicolons; the first is the main one.
        var port = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")?.Split(';', ',')[0].Trim() ?? "8080";

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        try
        {
            using var response = await http.GetAsync(new Uri($"http://localhost:{port}/health/ready"));
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return 1;
        }
    }
}
