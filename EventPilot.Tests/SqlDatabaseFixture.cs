using EventPilot.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Respawn;
using Respawn.Graph;
using Xunit;

namespace EventPilot.Tests;

// Creates and migrates one disposable database for the whole SQL test class, then empties it
// between tests with Respawn instead of creating and migrating a database per test.
public sealed class SqlDatabaseFixture : IAsyncLifetime
{
    public string DatabaseName { get; } = "EventPilot_SeatTests_" + Guid.NewGuid().ToString("N");
    public DbContextOptions<EventPilotDbContext> Options { get; }
    private readonly string connectionString;
    private Respawner respawner = null!;

    public SqlDatabaseFixture()
    {
        var connection = new SqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("EVENTPILOT_TEST_SQL")
            ?? "Server=localhost;Integrated Security=true;TrustServerCertificate=true")
        {
            InitialCatalog = DatabaseName
        };
        connectionString = connection.ConnectionString;
        Options = new DbContextOptionsBuilder<EventPilotDbContext>().UseSqlServer(connectionString).Options;
    }

    public async Task InitializeAsync()
    {
        await using (var db = new EventPilotDbContext(Options))
            await db.Database.MigrateAsync();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        respawner = await Respawner.CreateAsync(connection, new RespawnerOptions
        {
            DbAdapter = DbAdapter.SqlServer,
            // Roles are reset too (one test deletes the User role) and re-created in ResetAsync.
            TablesToIgnore = [new Table("__EFMigrationsHistory")],
            // Identity values restart, so the seeded users are always IDs 1-12.
            WithReseed = true
        });
    }

    public async Task ResetAsync()
    {
        // Drop pooled connections so no test inherits session state (for example DEADLOCK_PRIORITY).
        SqlConnection.ClearAllPools();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await respawner.ResetAsync(connection);
        // The same roles the AddUserAndOrganizerRoles migration seeds.
        await using var roles = connection.CreateCommand();
        roles.CommandText = """
            INSERT INTO [AspNetRoles] ([Name], [NormalizedName], [ConcurrencyStamp])
            VALUES (N'User', N'USER', CONVERT(nvarchar(36), NEWID())),
                   (N'Organizer', N'ORGANIZER', CONVERT(nvarchar(36), NEWID()));
            """;
        await roles.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = new EventPilotDbContext(Options);
        Assert.Equal(DatabaseName, db.Database.GetDbConnection().Database);
        Assert.StartsWith("EventPilot_SeatTests_", DatabaseName);
        SqlConnection.ClearAllPools();
        await db.Database.EnsureDeletedAsync();
    }
}
