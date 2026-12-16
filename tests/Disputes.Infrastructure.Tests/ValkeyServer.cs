using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace DisputePortal.Disputes.Infrastructure.Tests;

/// <summary>
/// A Valkey server set up like the compose stack's: nothing kept on disk, the default user switched off, and one user
/// each for the API and the gateway, each limited to its own keys and kept from dangerous commands.
/// </summary>
/// <remarks>
/// CI starts the same pinned image as docker compose. To run without Docker, start a Valkey or Redis 7+ server with
/// those users and set TEST_VALKEY_HOST (host:port), TEST_VALKEY_API_PASSWORD and TEST_VALKEY_GATEWAY_PASSWORD.
/// </remarks>
public sealed class ValkeyServer : IAsyncLifetime
{
    // Keep in step with docker-compose.yml.
    private const string Image = "valkey/valkey:9.2.2-alpine@sha256:ae04a5023e8dcdcf6aee74542ca38e1e55769bad888e7b2fb99c232b6a63b21a";

    private IContainer? _container;
    private string _host = string.Empty;
    private string _apiPassword = string.Empty;
    private string _gatewayPassword = string.Empty;

    /// <summary>The API's connection: it can read and write dp:api:* only.</summary>
    public string ApiConnection => $"{_host},user=api,password={_apiPassword},abortConnect=false";

    /// <summary>The gateway's connection: it can read and write dp:gateway:* only.</summary>
    public string GatewayConnection => $"{_host},user=gateway,password={_gatewayPassword},abortConnect=false";

    public async ValueTask InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("TEST_VALKEY_HOST") is { Length: > 0 } host)
        {
            _host = host;
            _apiPassword = Environment.GetEnvironmentVariable("TEST_VALKEY_API_PASSWORD") ?? string.Empty;
            _gatewayPassword = Environment.GetEnvironmentVariable("TEST_VALKEY_GATEWAY_PASSWORD") ?? string.Empty;
            return;
        }

        _apiPassword = Guid.NewGuid().ToString("N");
        _gatewayPassword = Guid.NewGuid().ToString("N");
        _container = new ContainerBuilder(Image)
            .WithCommand(
                "valkey-server", "--save", string.Empty, "--appendonly", "no",
                "--user", "default", "off",
                "--user", "api", "on", $">{_apiPassword}", "~dp:api:*", "&*", "+@all", "-@dangerous", "-@admin",
                "--user", "gateway", "on", $">{_gatewayPassword}", "~dp:gateway:*", "&*", "+@all", "-@dangerous", "-@admin")
            .WithPortBinding(6379, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
            .Build();
        await _container.StartAsync();
        _host = $"{_container.Hostname}:{_container.GetMappedPublicPort(6379)}";
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
