using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dhole.Operations.Api;

// Explicit staging-only command; no web host, workers, Redis or integrations.
internal static class OperationsStagingMigrator
{
    internal static async Task RunAsync()
    {
        if (Environment.GetEnvironmentVariable("OPERATIONS_MIGRATION_TARGET") != "dhole-staging")
            throw new InvalidOperationException("Refusing non-staging migration target.");
        var raw = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres");
        var server = Environment.GetEnvironmentVariable("OPERATIONS_MIGRATION_SYSTEM_ID");
        var oid = Environment.GetEnvironmentVariable("OPERATIONS_MIGRATION_DATABASE_OID");
        var name = Environment.GetEnvironmentVariable("OPERATIONS_MIGRATION_DATABASE");
        var major = Environment.GetEnvironmentVariable("OPERATIONS_MIGRATION_POSTGRES_MAJOR");
        if (major is not ("16" or "17"))
            throw new InvalidOperationException("Unverified PostgreSQL major version.");
        if (string.IsNullOrEmpty(raw) || string.IsNullOrEmpty(server) || string.IsNullOrEmpty(oid) || string.IsNullOrEmpty(name))
            throw new InvalidOperationException("Staging backup identity required.");
        var connection = new NpgsqlConnectionStringBuilder(raw) { Pooling = false, CommandTimeout = 180 };
        if (connection.Database != name)
            throw new InvalidOperationException("Unexpected database name.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>()
            .UseNpgsql(connection.ConnectionString).Options);
        await db.Database.OpenConnectionAsync();
        await using (var cmd = db.Database.GetDbConnection().CreateCommand())
        {
            cmd.CommandText = """
                SELECT current_database(), current_setting('server_version_num')::int / 10000,
                system_identifier::text, (SELECT oid::text FROM pg_database WHERE datname=current_database())
                FROM pg_control_system()
                """;
            await using var reader = await cmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync() || reader.GetString(0) != name || reader.GetInt32(1).ToString(System.Globalization.CultureInfo.InvariantCulture) != major ||
                reader.GetString(2) != server || reader.GetString(3) != oid)
                throw new InvalidOperationException("Backup and migration database identity differ.");
        }
        string[] allowed =
        [
            "202612220950_OperationsRelationalCargoShadow",
            "202612220951_OperationsRelationalOpeningShadow",
            "202612220952_OperationsRelationalTransitShadow",
            "202612220953_OperationsRelationalDestinationShadow",
            "202612220954_OperationsRelationalDraftShadow",
            "202612220955_OperationsRelationalReviewShadow",
            "202612220956_OperationsRelationalCargoAuthority",
            "202612220957_OperationsRelationalLegacyOrigin",
            "202612221000_OperationsRelationalManualDraftForm",
            "202612221001_OperationsRelationalOpeningExtensions",
            "202612221002_OperationsRelationalAuthority",
            "202612221003_OperationsRelationalOpeningWriterFields"
        ];
        var known = db.Database.GetMigrations().ToArray();
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToArray();
        if (applied.Length == 0 || applied.Except(known).Any() ||
            pending.Except(allowed).Any() || allowed.Except(known).Any())
            throw new InvalidOperationException("Unreviewed schema history or pending migrations.");
        await db.Database.MigrateAsync();
        if ((await db.Database.GetPendingMigrationsAsync()).Any())
            throw new InvalidOperationException("Pending migration remains.");
        Console.WriteLine($"Staging EF migration verified: {pending.Length} additive migrations applied.");
    }
}
