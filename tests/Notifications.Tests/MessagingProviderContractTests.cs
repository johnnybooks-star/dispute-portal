extern alias simulator;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DisputePortal.Contracts.Messaging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using SimulatorProgram = simulator::Program;

namespace DisputePortal.Notifications.Tests;

/// <summary>
/// The simulated messaging provider keeps the contract a real one would: callers must present the key, every send
/// carries an idempotency key, a repeat gets the first answer, and a key can't be reused for a different message.
/// </summary>
public sealed class MessagingProviderContractTests : IAsyncDisposable
{
    private const string Key = "contract-test-key-0123456789";
    private static readonly SendMessageRequest Message = new("Sms", Guid.CreateVersion7(), "We received your dispute.");
    private readonly Provider _provider = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_caller_without_the_key_is_refused()
    {
        using var response = await SendAsync(Message, Guid.CreateVersion7(), key: "not-the-key");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_send_without_an_idempotency_key_is_refused()
    {
        using var response = await SendAsync(Message, idempotencyKey: null);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_repeat_gets_the_first_answer_and_sends_nothing_new()
    {
        var key = Guid.CreateVersion7();
        using var first = await SendAsync(Message, key);
        using var repeat = await SendAsync(Message, key);

        first.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        repeat.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await repeat.Content.ReadFromJsonAsync<SendMessageResponse>(Token))!.MessageId
            .ShouldBe((await first.Content.ReadFromJsonAsync<SendMessageResponse>(Token))!.MessageId);
    }

    [Fact]
    public async Task A_key_reused_for_a_different_message_is_refused()
    {
        var key = Guid.CreateVersion7();
        using var first = await SendAsync(Message, key);
        using var different = await SendAsync(Message with { Body = "Something else." }, key);

        different.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Theory]
    [InlineData("Email", "Hello")]
    [InlineData("Sms", "")]
    public async Task A_message_outside_the_contract_is_refused(string channel, string body)
    {
        using var response = await SendAsync(new SendMessageRequest(channel, Guid.CreateVersion7(), body), Guid.CreateVersion7());

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    public async ValueTask DisposeAsync() => await _provider.DisposeAsync();

    private async Task<HttpResponseMessage> SendAsync(SendMessageRequest message, Guid? idempotencyKey, string key = Key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, MessagingApiV1.SendPath) { Content = JsonContent.Create(message) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (idempotencyKey is { } value)
        {
            request.Headers.Add(MessagingApiV1.IdempotencyKeyHeader, value.ToString());
        }

        return await _provider.CreateClient().SendAsync(request, Token);
    }

    private sealed class Provider : WebApplicationFactory<SimulatorProgram>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Messaging:ApiKey", Key);
        }
    }
}
