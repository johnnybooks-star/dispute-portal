using System.Net;
using DisputePortal.Disputes.Infrastructure.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DisputePortal.Worker.Tests;

/// <summary>
/// The worker as it really starts: configuration is checked before it runs, and its readiness reflects the outbox
/// database. Its relay takes the leader lock, so these run with the other relay tests, one at a time.
/// </summary>
[Collection(OutboxRelayGroup.Name)]
public sealed class WorkerHostTests(PostgresDatabase database, KafkaBroker kafka)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void The_worker_refuses_to_start_without_a_kafka_address()
    {
        using var worker = new WorkerFactory(database.RelayConnectionString, kafkaBootstrap: null);

        Should.Throw<Exception>(() => worker.CreateClient()).ToString().ShouldContain("BootstrapServers");
    }

    [Fact]
    public void The_worker_refuses_to_start_with_a_kafka_setting_that_could_change_delivery()
    {
        using var worker = new WorkerFactory(database.RelayConnectionString, kafka.BootstrapServers, ("Kafka:Settings:acks", "0"));

        Should.Throw<Exception>(() => worker.CreateClient()).ToString().ShouldContain("Kafka:Settings:acks");
    }

    [Fact]
    public void The_worker_refuses_to_start_without_its_database()
    {
        using var worker = new WorkerFactory(connectionString: null, kafka.BootstrapServers);

        Should.Throw<Exception>(() => worker.CreateClient()).ToString().ShouldContain("ConnectionStrings:Outbox");
    }

    [Fact]
    public async Task The_running_worker_is_ready_when_it_can_reach_the_outbox_database()
    {
        await database.ExecuteAsync("TRUNCATE disputes.outbox_messages", asOwner: true);
        await using var worker = new WorkerFactory(database.RelayConnectionString, kafka.BootstrapServers);

        var ready = await worker.CreateClient().GetAsync(new Uri("/health/ready", UriKind.Relative), Token);

        ready.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private sealed class WorkerFactory(string? connectionString, string? kafkaBootstrap, params (string Key, string Value)[] settings)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            if (connectionString is not null)
            {
                builder.UseSetting("ConnectionStrings:Outbox", connectionString);
            }

            if (kafkaBootstrap is not null)
            {
                builder.UseSetting("Kafka:BootstrapServers", kafkaBootstrap);
            }

            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }
        }
    }
}
