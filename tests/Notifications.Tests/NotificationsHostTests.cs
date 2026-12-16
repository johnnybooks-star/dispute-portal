using System.Net;
using Microsoft.AspNetCore.Hosting;
using DisputePortal.Worker.Tests;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DisputePortal.Notifications.Tests;

/// <summary>
/// The service as it really starts: configuration is checked before it consumes anything, and readiness reflects its
/// database.
/// </summary>
public sealed class NotificationsHostTests(NotificationsDatabase database, KafkaBroker kafka)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void The_service_refuses_to_start_without_a_kafka_address()
    {
        using var service = new ServiceFactory(database.AppConnectionString, kafkaBootstrap: null);

        Should.Throw<Exception>(() => service.CreateClient()).ToString().ShouldContain("BootstrapServers");
    }

    [Fact]
    public void The_service_refuses_to_start_with_a_kafka_setting_that_could_change_delivery()
    {
        using var service = new ServiceFactory(database.AppConnectionString, kafka.BootstrapServers, ("Kafka:Settings:enable.auto.commit", "true"));

        Should.Throw<Exception>(() => service.CreateClient()).ToString().ShouldContain("Kafka:Settings:enable.auto.commit");
    }

    [Fact]
    public void The_service_refuses_to_start_without_the_messaging_provider_s_address()
    {
        using var service = new ServiceFactory(database.AppConnectionString, kafka.BootstrapServers, ("Sending:ProviderAddress", ""));

        Should.Throw<Exception>(() => service.CreateClient()).ToString().ShouldContain("ProviderAddress");
    }

    [Fact]
    public void The_service_refuses_to_start_without_the_messaging_provider_s_key()
    {
        using var service = new ServiceFactory(database.AppConnectionString, kafka.BootstrapServers, ("Sending:ApiKey", ""));

        Should.Throw<Exception>(() => service.CreateClient()).ToString().ShouldContain("ApiKey");
    }

    [Fact]
    public void The_service_refuses_to_start_without_its_database()
    {
        using var service = new ServiceFactory(connectionString: null, kafka.BootstrapServers);

        Should.Throw<Exception>(() => service.CreateClient()).ToString().ShouldContain("ConnectionStrings:Notifications");
    }

    [Fact]
    public async Task The_running_service_is_ready_when_it_can_reach_its_database()
    {
        var topic = $"notifications-host-{Guid.NewGuid():N}";
        await kafka.CreateTopicAsync(topic);
        await using var service = new ServiceFactory(
            database.AppConnectionString, kafka.BootstrapServers, ("Kafka:Topic", topic), ("Kafka:GroupId", topic));

        var ready = await service.CreateClient().GetAsync(new Uri("/health/ready", UriKind.Relative), Token);

        ready.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private sealed class ServiceFactory(string? connectionString, string? kafkaBootstrap, params (string Key, string Value)[] settings)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");

            // A provider nothing listens on: these tests are about starting up, not sending.
            builder.UseSetting("Sending:ProviderAddress", "http://127.0.0.1:9");
            builder.UseSetting("Sending:ApiKey", "host-test-key-0123456789");
            if (connectionString is not null)
            {
                builder.UseSetting("ConnectionStrings:Notifications", connectionString);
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
