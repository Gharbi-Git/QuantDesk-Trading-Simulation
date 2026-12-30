using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Infrastructure.Persistence;

namespace QuantDesk.IntegrationTests;

internal static class M03PostgreSqlTestDatabase
{
    public const string EnvironmentVariable =
        "QD_M03_TEST_CONNECTION_STRING";

    public const string DatabaseName =
        "quantdesk_m03_test";

    public static QuantDeskDbContext CreateContext()
    {
        var connectionString =
            Environment.GetEnvironmentVariable(
                EnvironmentVariable);

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"{EnvironmentVariable} is required for M03 PostgreSQL integration tests.");
        }

        var parsed =
            new NpgsqlConnectionStringBuilder(
                connectionString);

        // Never run M03 integration tests against
        // the application or another module's database.

        if (!string.Equals(
                parsed.Database,
                DatabaseName,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"M03 integration tests may only use {DatabaseName}.");
        }

        // Restrict the initial development test
        // environment to the local Docker server.

        if (parsed.Host != "127.0.0.1" &&
            parsed.Host != "localhost")
        {
            throw new InvalidOperationException(
                "M03 integration tests require a local PostgreSQL server.");
        }

        var options =
            new DbContextOptionsBuilder<QuantDeskDbContext>()
                .UseNpgsql(parsed.ConnectionString)
                .Options;

        return new QuantDeskDbContext(options);
    }

    public static async Task VerifyDatabaseAsync(
        QuantDeskDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var actualDatabase = await context.Database
            .SqlQueryRaw<string>(
                """
                SELECT current_database() AS "Value"
                """)
            .SingleAsync();

        if (!string.Equals(
                actualDatabase,
                DatabaseName,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The connected PostgreSQL database is not the dedicated M03 test database.");
        }

        var pendingMigrations =
            await context.Database
                .GetPendingMigrationsAsync();

        if (pendingMigrations.Any())
        {
            throw new InvalidOperationException(
                "The M03 test database has pending migrations.");
        }
    }
}