using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace Cantus.Server.Tests.TestSupport;

/// <summary>
/// Gives each fixture its own SQLite file. Test classes run in parallel, and hosts that
/// shared the default cantus.db could fail with "database is locked" while migrating it.
/// Factories made with WithWebHostBuilder share their parent's file.
/// </summary>
public sealed class CantusWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cantus-server-tests", Guid.NewGuid().ToString("N"));

    public string DatabasePath => Path.Combine(_directory, "cantus.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:CantusDatabase", $"Data Source={DatabasePath}");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
        {
            return;
        }

        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
