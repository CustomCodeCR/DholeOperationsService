using System.Text.Json;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

// Intentionally no API/worker host, dependency injection, Redis, or public network endpoint.
if (args.Length != 3 || args[0] != "--work-dir" || args[2] != "--acknowledge-isolated-restore")
{
    Console.Error.WriteLine("Usage: --work-dir <private verified restore> --acknowledge-isolated-restore");
    return 1;
}
try
{
    var root = Path.GetFullPath(args[1]);
    using var document = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root, "restore-proof.json")));
    var proof = document.RootElement;
    const string database = "operations_clone_verified";
    if (!proof.GetProperty("source_snapshot_matches_restore").GetBoolean() ||
        proof.GetProperty("postgres_major").GetInt32() != 16 ||
        proof.GetProperty("clone_database").GetString() != database ||
        !File.Exists(Path.Combine(root, "baseline.json")))
        throw new InvalidOperationException("Verified restore proof required.");

    var socket = Path.Combine(root, "socket");
    if (!Directory.Exists(socket) || !Path.IsPathFullyQualified(socket))
        throw new InvalidOperationException("Private socket required.");

    var connectionString = new NpgsqlConnectionStringBuilder
    {
        Host = socket, Port = 55432, Database = database, Username = "operations_clone_admin",
        Pooling = false, Timeout = 10, CommandTimeout = 120, IncludeErrorDetail = false,
        ApplicationName = "operations-isolated-clone-migrator"
    };
    await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>()
        .UseNpgsql(connectionString.ConnectionString).Options);
    await db.Database.OpenConnectionAsync();
    await using (var cmd = db.Database.GetDbConnection().CreateCommand())
    {
        cmd.CommandText = """
            SELECT current_database(), inet_server_addr() IS NULL,
              current_setting('server_version_num')::int / 10000,
              system_identifier::text,
              (SELECT oid::text FROM pg_database WHERE datname=current_database())
            FROM pg_control_system()
            """;
        await using var identity = await cmd.ExecuteReaderAsync();
        if (!await identity.ReadAsync() || identity.GetString(0) != database || !identity.GetBoolean(1) ||
            identity.GetInt32(2) != 16 ||
            identity.GetString(3) != proof.GetProperty("clone_system_identifier").GetString() ||
            identity.GetString(4) != proof.GetProperty("clone_database_oid").GetString())
            throw new InvalidOperationException("Restore identity does not match verified local cluster.");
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
        "202612221000_OperationsRelationalManualDraftForm"
    ];
    var known = db.Database.GetMigrations().ToArray();
    var applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
    var pending = (await db.Database.GetPendingMigrationsAsync()).ToArray();
    if (applied.Length == 0 || applied.Except(known).Any() ||
        allowed.Except(known).Any() || pending.Except(allowed).Any())
        throw new InvalidOperationException("Unreviewed schema history or pending migration; stop.");
    // The connection remains open to the previously verified local server.
    await db.Database.MigrateAsync();
    if ((await db.Database.GetPendingMigrationsAsync()).Any())
        throw new InvalidOperationException("Pending migrations remain.");
    await db.Database.CloseConnectionAsync();
    Console.WriteLine(JsonSerializer.Serialize(new { cloneMigrationApplied = true, applied = pending.Length }));
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("Clone migration stopped: " + ex.GetType().Name + ". Do not promote.");
    return 1;
}
