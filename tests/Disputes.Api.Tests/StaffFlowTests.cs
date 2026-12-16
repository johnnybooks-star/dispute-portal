using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DisputePortal.Disputes.Infrastructure.Tests;
using static DisputePortal.Disputes.Infrastructure.Tests.TestDisputes;

namespace DisputePortal.Disputes.Api.Tests;

/// <summary>
/// The staff workbench through the API, against a real PostgreSQL: who can reach it, what each role may do, and the
/// four-eyes rule on large credits. Each test works on its own case, added straight to the database for a client the
/// demo does not use.
/// </summary>
public sealed class StaffFlowTests(PostgresDatabase database) : IAsyncLifetime
{
    private const long OverThreshold = 650_000;

    private readonly CustomerApiFactory _api = new(database);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task Only_a_member_of_staff_can_reach_the_workbench()
    {
        var id = await AddCaseAsync(25_000);
        var path = new Uri($"/api/v1/staff/disputes/{id}", UriKind.Relative);

        (await _api.CreateClient().GetAsync(path, Token)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await _api.ClientFor(CustomerApiFactory.DemoClient).GetAsync(path, Token)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await _api.StaffFor(AgentLerato, "Admin").GetAsync(path, Token)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await _api.StaffFor(AgentLerato, "Agent").GetAsync(path, Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_large_credit_needs_a_supervisor_who_is_not_the_agent()
    {
        var id = await AddCaseAsync(OverThreshold);
        var lerato = _api.StaffFor(AgentLerato, "Agent", "Lerato");
        var johan = _api.StaffFor(SupervisorJohan, "Supervisor", "Johan");

        var (claimed, etag) = await ActAsync(lerato, id, "claim", null, (await GetAsync(lerato, id)).ETag);
        claimed.GetProperty("summary").GetProperty("assignedTo").GetString().ShouldBe("Staff 00a1");
        claimed.GetProperty("actions").GetProperty("canDecide").GetBoolean().ShouldBeTrue();
        claimed.GetProperty("approvalNote").GetString()!.ShouldContain("supervisor");

        var (upheld, upheldTag) = await ActAsync(lerato, id, "uphold", null, etag);
        upheld.GetProperty("summary").GetProperty("status").GetString().ShouldBe("PendingApproval");

        // The agent cannot approve their own credit, or anyone's: approving is a supervisor's job.
        var selfApproval = await SendAsync(lerato, id, "approve", null, upheldTag);
        selfApproval.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await selfApproval.Content.ReadAsStringAsync(Token)).ShouldContain("supervisor");

        var (approved, _) = await ActAsync(johan, id, "approve", null, upheldTag);
        approved.GetProperty("summary").GetProperty("status").GetString().ShouldBe("Upheld");
        approved.GetProperty("timeline").EnumerateArray()
            .ShouldContain(e => e.GetProperty("by").GetString() == "Staff 00b1");
    }

    [Fact]
    public async Task A_question_goes_to_the_client_and_shows_as_waiting()
    {
        var id = await AddCaseAsync(25_000);
        var sipho = _api.StaffFor(AgentSipho, "Agent", "Sipho");
        var (_, etag) = await ActAsync(sipho, id, "claim", null, (await GetAsync(sipho, id)).ETag);

        var (asked, _) = await ActAsync(sipho, id, "request-info", new { text = "Do you have the till slip for both charges?" }, etag);

        asked.GetProperty("summary").GetProperty("status").GetString().ShouldBe("AwaitingClientInfo");
        var work = await GetWorkAsync(sipho);
        work.GetProperty("waitingOnClients").EnumerateArray().ShouldContain(c => c.GetProperty("id").GetGuid() == id);
        work.GetProperty("mine").EnumerateArray().ShouldNotContain(c => c.GetProperty("id").GetGuid() == id);
    }

    [Fact]
    public async Task Every_change_needs_the_version_it_was_made_against()
    {
        var id = await AddCaseAsync(25_000);
        var lerato = _api.StaffFor(AgentLerato, "Agent");
        var (_, current) = await GetAsync(lerato, id);

        (await SendAsync(lerato, id, "claim", null, ifMatch: null)).StatusCode.ShouldBe(HttpStatusCode.PreconditionRequired);
        (await SendAsync(lerato, id, "claim", null, "\"999\"")).StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
        (await SendAsync(lerato, id, "claim", null, current)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_decline_needs_reasons_the_client_can_understand()
    {
        var id = await AddCaseAsync(25_000);
        var lerato = _api.StaffFor(AgentLerato, "Agent");
        var (_, etag) = await ActAsync(lerato, id, "claim", null, (await GetAsync(lerato, id)).ETag);

        var response = await SendAsync(lerato, id, "decline", new { reasons = "", considered = "" }, etag);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    private async Task<Guid> AddCaseAsync(long cents)
    {
        var dispute = New(cents: cents, customerId: Guid.CreateVersion7());
        await using var context = database.CreateContext();
        context.Disputes.Add(dispute);
        await context.SaveChangesAsync(Token);
        return dispute.Id;
    }

    private static async Task<JsonElement> GetWorkAsync(HttpClient staff)
    {
        var response = await staff.GetAsync(new Uri("/api/v1/staff/work", UriKind.Relative), Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Token);
    }

    private static async Task<(JsonElement Json, string ETag)> GetAsync(HttpClient staff, Guid id)
    {
        var response = await staff.GetAsync(new Uri($"/api/v1/staff/disputes/{id}", UriKind.Relative), Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Token), response.Headers.ETag!.Tag);
    }

    private static async Task<(JsonElement Json, string ETag)> ActAsync(HttpClient staff, Guid id, string action, object? body, string ifMatch)
    {
        var response = await SendAsync(staff, id, action, body, ifMatch);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Token), response.Headers.ETag!.Tag);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient staff, Guid id, string action, object? body, string? ifMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/staff/disputes/{id}/{action}", UriKind.Relative))
        {
            Content = body is null ? null : JsonContent.Create(body),
        };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await staff.SendAsync(request, Token);
    }
}
