using Microsoft.AspNetCore.Hosting;

namespace MesLocalLlm.Tests;

/// <summary>
/// Startup refuses to run without ConnectionStrings:DefaultConnection. WebApplicationFactory tests
/// replace the DbContext with SQLite, so this string only has to be valid; nothing connects to it.
/// </summary>
internal static class TestHostDefaults
{
    public const string UnusedConnectionString =
        "Host=127.0.0.1;Port=1;Database=unused_test;Username=test;Password=unused-test-password";

    public static IWebHostBuilder UseTestConnectionString(this IWebHostBuilder builder) =>
        builder.UseSetting("ConnectionStrings:DefaultConnection", UnusedConnectionString);
}
