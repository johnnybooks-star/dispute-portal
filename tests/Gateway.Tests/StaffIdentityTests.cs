using System.Net.Http.Json;

namespace DisputePortal.Gateway.Tests;

/// <summary>
/// The API trusts the X-Staff-* headers to know which member of staff is acting and what their role allows, so only
/// the gateway may set them, only on the staff area, and never together with a client identity.
/// </summary>
public sealed class StaffIdentityTests
{
    private const string Johan = "0193f1a2-5a1e-7000-8000-00000000b001";
    private const string Lerato = "0193f1a2-5a1e-7000-8000-00000000a001";
    private const string DemoClient = "0193f1a2-5a1e-7000-8000-00000000d001";

    private static Dictionary<string, string> DemoStaff => new()
    {
        ["DemoIdentity:Staff:lerato:Id"] = Lerato,
        ["DemoIdentity:Staff:lerato:Role"] = "Agent",
        ["DemoIdentity:Staff:lerato:Name"] = "Lerato",
        ["DemoIdentity:Staff:johan:Id"] = Johan,
        ["DemoIdentity:Staff:johan:Role"] = "Supervisor",
        ["DemoIdentity:Staff:johan:Name"] = "Johan",
    };

    [Fact]
    public async Task Staff_headers_sent_by_the_browser_are_removed_on_every_route()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address, DemoCustomerId = DemoClient, Settings = DemoStaff };

        foreach (var path in new[] { FakeApi.HeadersPath, FakeApi.StaffHeadersPath })
        {
            var headers = await SendAsync(gateway, path, persona: null, forged: true);

            headers.ShouldNotContainKey("x-staff-id");
            headers.ShouldNotContainKey("x-staff-role");
            headers.ShouldNotContainKey("x-staff-name");
        }
    }

    [Fact]
    public async Task A_chosen_persona_signs_in_as_that_member_of_staff_on_the_staff_area_only()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address, DemoCustomerId = DemoClient, Settings = DemoStaff };

        var staff = await SendAsync(gateway, FakeApi.StaffHeadersPath, persona: "johan", forged: true);
        staff["x-staff-id"].ShouldBe(Johan);
        staff["x-staff-role"].ShouldBe("Supervisor");
        staff["x-staff-name"].ShouldBe("Johan");
        staff.ShouldNotContainKey("x-customer-id");
        staff.ShouldNotContainKey("x-demo-persona");

        var client = await SendAsync(gateway, FakeApi.HeadersPath, persona: "johan", forged: false);
        client.ShouldNotContainKey("x-staff-id");
        client["x-customer-id"].ShouldBe(DemoClient);
        client.ShouldNotContainKey("x-demo-persona");
    }

    [Fact]
    public async Task An_unknown_persona_or_none_configured_signs_nobody_in()
    {
        await using var api = await FakeApi.StartAsync();
        await using var withStaff = new GatewayFactory { ApiAddress = api.Address, DemoCustomerId = DemoClient, Settings = DemoStaff };
        await using var withoutStaff = new GatewayFactory { ApiAddress = api.Address, DemoCustomerId = DemoClient };

        (await SendAsync(withStaff, FakeApi.StaffHeadersPath, persona: "mallory", forged: false)).ShouldNotContainKey("x-staff-id");
        (await SendAsync(withoutStaff, FakeApi.StaffHeadersPath, persona: "johan", forged: false)).ShouldNotContainKey("x-staff-id");
    }

    [Theory]
    [InlineData("Id", "not-a-guid")]
    [InlineData("Role", "Admin")]
    [InlineData("Name", "")]
    public async Task A_badly_configured_persona_stops_the_gateway_from_starting(string field, string value)
    {
        var settings = DemoStaff;
        settings[$"DemoIdentity:Staff:johan:{field}"] = value;
        await using var gateway = new GatewayFactory { Settings = settings };

        Should.Throw<InvalidOperationException>(() => gateway.CreateClient());
    }

    private static async Task<Dictionary<string, string>> SendAsync(GatewayFactory gateway, string path, string? persona, bool forged)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (persona is not null)
        {
            request.Headers.Add("X-Demo-Persona", persona);
        }

        if (forged)
        {
            request.Headers.Add("X-Staff-Id", "0193f1a2-0000-7000-8000-00000000beef");
            request.Headers.Add("X-Staff-Role", "Supervisor");
            request.Headers.Add("X-Staff-Name", "Mallory");
        }

        var response = await gateway.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(TestContext.Current.CancellationToken))!;
    }
}
