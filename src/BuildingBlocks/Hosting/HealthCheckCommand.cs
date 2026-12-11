namespace DisputePortal.BuildingBlocks.Hosting;

/// <summary>
/// Lets a container check its own health. The runtime images contain no shell, curl or wget, so the container health
/// check runs the application itself, for example <c>dotnet DisputePortal.Gateway.dll --healthcheck</c>.
/// </summary>
/// <remarks>
/// <c>--healthcheck</c> calls the liveness endpoint. Some container platforms restart a container whose health check
/// fails, so the default must never depend on another system (see ADR-0016). <c>--healthcheck=ready</c> calls the
/// readiness endpoint instead, for tooling that only routes traffic and never restarts.
/// The process exits with 0 when healthy and 1 otherwise.
/// </remarks>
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

        var argument = args.FirstOrDefault(arg => arg.StartsWith(Argument, StringComparison.Ordinal));
        if (argument is null)
        {
            return null;
        }

        var endpoint = argument == $"{Argument}=ready" ? "/health/ready" : "/health/live";

        // Health answers only on the management port when one is set (see ServiceDefaults). Otherwise use the main
        // port: ASPNETCORE_HTTP_PORTS can list several, separated by semicolons, and the first is the main one.
        var port = Environment.GetEnvironmentVariable("Management__Port")
            ?? Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")?.Split(';', ',')[0].Trim()
            ?? "8080";

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        try
        {
            using var response = await http.GetAsync(new Uri($"http://localhost:{port}{endpoint}"));
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return 1;
        }
    }
}
