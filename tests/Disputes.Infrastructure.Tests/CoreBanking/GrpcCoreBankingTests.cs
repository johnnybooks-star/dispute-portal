using System.Diagnostics;
using DisputePortal.BankSimulator;
using DisputePortal.Contracts.CoreBanking.V1;
using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Infrastructure.CoreBanking;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DisputePortal.Disputes.Infrastructure.Tests.CoreBanking;

/// <summary>
/// The core banking adapter against the bank simulator over real gRPC (in memory): the contract carries every field,
/// a short outage is retried away, a slow or failing core banking system is given up on within a bounded time, and a
/// circuit breaker stops calling it while it is down.
/// </summary>
public sealed class GrpcCoreBankingTests
{
    private static readonly Guid Client = SimulatedCoreBanking.DemoCustomerId;

    // Short limits, so the tests are quick; production uses CoreBankingOptions' defaults.
    private static CoreBankingOptions FastOptions(int minimumThroughput = 100) => new()
    {
        AttemptTimeout = TimeSpan.FromSeconds(1),
        TotalTimeout = TimeSpan.FromSeconds(3),
        Retries = 2,
        RetryDelay = TimeSpan.FromMilliseconds(20),
        MinimumThroughput = minimumThroughput,
        BreakDuration = TimeSpan.FromSeconds(30),
    };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_contract_carries_the_client_and_every_field_of_their_transactions()
    {
        await using var bank = new Simulator();
        var adapter = bank.Adapter(FastOptions());
        var direct = new SimulatedCoreBanking(TimeProvider.System);

        (await adapter.FindCustomerAsync(Client, Token)).ShouldBe(await direct.FindCustomerAsync(Client, Token));
        var overGrpc = await adapter.ListTransactionsAsync(Client, Token);
        var inProcess = await direct.ListTransactionsAsync(Client, Token);
        overGrpc.Count.ShouldBe(inProcess.Count);
        for (var i = 0; i < inProcess.Count; i++)
        {
            overGrpc[i].ShouldBe(inProcess[i]);
        }

        (await adapter.FindTransactionAsync(Client, "TXN-D001-0102", Token)).ShouldBe(await direct.FindTransactionAsync(Client, "TXN-D001-0102", Token));
    }

    [Fact]
    public async Task Someone_core_banking_does_not_know_is_not_found_and_not_retried()
    {
        await using var bank = new Simulator();
        var adapter = bank.Adapter(FastOptions());

        (await adapter.FindCustomerAsync(Guid.CreateVersion7(), Token)).ShouldBeNull();
        (await adapter.FindTransactionAsync(Client, "TXN-NOT-MINE", Token)).ShouldBeNull();
        bank.Calls.ShouldBe(2);
    }

    [Fact]
    public async Task A_short_outage_is_retried_away()
    {
        await using var bank = new Simulator(failFirstCalls: 2);
        var adapter = bank.Adapter(FastOptions());

        (await adapter.FindCustomerAsync(Client, Token)).ShouldNotBeNull();
        bank.Calls.ShouldBe(3);
    }

    [Fact]
    public async Task Core_banking_that_keeps_failing_is_reported_unavailable_after_the_retries()
    {
        await using var bank = new Simulator(failFirstCalls: 1_000);
        var adapter = bank.Adapter(FastOptions());

        await Should.ThrowAsync<CoreBankingUnavailableException>(() => adapter.ListTransactionsAsync(Client, Token));
        bank.Calls.ShouldBe(3);
    }

    [Fact]
    public async Task Slow_core_banking_is_given_up_on_within_the_total_time_allowed()
    {
        await using var bank = new Simulator(latencyMilliseconds: 5_000);
        var adapter = bank.Adapter(FastOptions());
        var clock = Stopwatch.StartNew();

        await Should.ThrowAsync<CoreBankingUnavailableException>(() => adapter.ListTransactionsAsync(Client, Token));

        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(4.5));
    }

    [Fact]
    public async Task A_slow_attempt_is_cut_short_and_retried()
    {
        await using var bank = new Simulator(latencyMilliseconds: 1_500);
        var adapter = bank.Adapter(FastOptions() with { AttemptTimeout = TimeSpan.FromMilliseconds(400), TotalTimeout = TimeSpan.FromSeconds(5) });

        await Should.ThrowAsync<CoreBankingUnavailableException>(() => adapter.FindCustomerAsync(Client, Token));

        bank.Calls.ShouldBe(3);
    }

    [Fact]
    public async Task While_core_banking_is_down_the_circuit_opens_and_calls_stop_reaching_it()
    {
        await using var bank = new Simulator(failFirstCalls: 1_000);
        var adapter = bank.Adapter(FastOptions(minimumThroughput: 3) with { Retries = 0 });

        for (var i = 0; i < 3; i++)
        {
            await Should.ThrowAsync<CoreBankingUnavailableException>(() => adapter.FindCustomerAsync(Client, Token));
        }

        var reached = bank.Calls;
        await Should.ThrowAsync<CoreBankingUnavailableException>(() => adapter.FindCustomerAsync(Client, Token));
        bank.Calls.ShouldBe(reached);
    }

    [Fact]
    public async Task The_resilience_logs_never_contain_the_client_s_data_and_an_outage_is_a_warning_not_an_error()
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(builder =>
            builder.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Trace).AddProvider(logs));

        await using (var bank = new Simulator())
        {
            await bank.Adapter(FastOptions(), loggerFactory).ListTransactionsAsync(Client, Token);
        }

        await using (var down = new Simulator(failFirstCalls: 1_000))
        {
            await Should.ThrowAsync<CoreBankingUnavailableException>(
                () => down.Adapter(FastOptions(minimumThroughput: 2), loggerFactory).FindCustomerAsync(Client, Token));
        }

        logs.Messages.ShouldNotBeEmpty();
        logs.Messages.ShouldAllBe(m => !m.Text.Contains("Ubuntu Coffee") && !m.Text.Contains("4417") && !m.Text.Contains("Thandiwe"));
        logs.Messages.ShouldAllBe(m => m.Level < Microsoft.Extensions.Logging.LogLevel.Error);
    }

    private sealed class CapturingLoggerProvider : Microsoft.Extensions.Logging.ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentBag<(Microsoft.Extensions.Logging.LogLevel Level, string Text)> Messages { get; } = [];

        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose()
        {
        }

        private sealed class Logger(CapturingLoggerProvider owner) : Microsoft.Extensions.Logging.ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

            public void Log<TState>(
                Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                ArgumentNullException.ThrowIfNull(formatter);
                owner.Messages.Add((logLevel, formatter(state, exception)));
            }
        }
    }

    /// <summary>The bank simulator in memory, with its faults set for one test.</summary>
    private sealed class Simulator(int failFirstCalls = 0, int latencyMilliseconds = 0) : WebApplicationFactory<Program>
    {
        public int Calls => Services.GetRequiredService<ChaosState>().Calls;

        public GrpcCoreBanking Adapter(CoreBankingOptions options, Microsoft.Extensions.Logging.ILoggerFactory? loggerFactory = null)
        {
            var channelOptions = new GrpcChannelOptions { HttpHandler = Server.CreateHandler() };
            CoreBankingRegistration.ConfigureChannel(channelOptions);
            var channel = GrpcChannel.ForAddress(Server.BaseAddress, channelOptions);
            return new GrpcCoreBanking(
                new Contracts.CoreBanking.V1.CoreBanking.CoreBankingClient(channel),
                CoreBankingResilience.Build(options, TimeProvider.System, loggerFactory));
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Chaos:FailFirstCalls", failFirstCalls.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.UseSetting("Chaos:LatencyMilliseconds", latencyMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}
