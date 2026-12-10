using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DisputePortal.Disputes.Api.Tests;

/// <summary>
/// Hosts the API in memory with a database connection string that points at a closed port, so PostgreSQL is
/// "down" for every test unless a test supplies a real database.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public const string UnreachableDatabase =
        "Host=127.0.0.1;Port=1;Database=disputes;Username=disputes;Password=unused;Timeout=1";

    protected override void ConfigureWebHost(IWebHostBuilder builder) =>
        builder.UseSetting("ConnectionStrings:Disputes", UnreachableDatabase);
}
