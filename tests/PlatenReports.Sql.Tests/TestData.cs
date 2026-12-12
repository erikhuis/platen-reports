using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Npgsql;
using Xunit;

namespace PlatenReports.Sql.Tests;

/// <summary>One small work-order dataset, loadable into SQLite and PostgreSQL.</summary>
internal static class TestData
{
    public static readonly Guid TenantA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid TenantB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    public static readonly Guid Order1 = Guid.Parse("11111111-0000-0000-0000-000000000001");
    public static readonly Guid Order2 = Guid.Parse("22222222-0000-0000-0000-000000000002");
    public static readonly Guid OrderOtherTenant = Guid.Parse("33333333-0000-0000-0000-000000000003");

    // (id, tenant, number, title, createdAt, dueDate, cost, urgent)
    private static readonly (Guid, Guid, string, string, string, string, decimal, bool)[] Orders =
    [
        (Order1, TenantA, "WO-001", "Replace pump seal", "2026-03-01 09:30:00", "2026-03-05", 125.5m, true),
        (Order2, TenantA, "WO-002", "Inspect boiler; annual", "2026-03-02 14:00:00", "2026-03-09", 80m, false),
        (OrderOtherTenant, TenantB, "WO-900", "Other tenant's order", "2026-03-03 08:00:00", "2026-03-10", 10m, false),
    ];

    // (workOrderId, tenant, lineNo, description, quantity, amount)
    private static readonly (Guid, Guid, int, string, int, decimal)[] Lines =
    [
        (Order1, TenantA, 1, "Seal kit", 1, 45m),
        (Order1, TenantA, 2, "Labour", 2, 40.25m),
        (Order2, TenantA, 1, "Inspection", 1, 80m),
        (OrderOtherTenant, TenantB, 1, "Not yours", 1, 10m),
    ];

    public static SqliteConnection CreateSqlite()
    {
        // A uniquely named shared in-memory database: lives while 'keeper' stays open, and every
        // connection the provider opens with the same name sees it.
        var name = "platen_" + Guid.NewGuid().ToString("N");
        var keeper = new SqliteConnection($"Data Source={name};Mode=Memory;Cache=Shared");
        keeper.Open();
        Exec(keeper, """
            CREATE TABLE WorkOrders (Id TEXT PRIMARY KEY, TenantId TEXT NOT NULL, Number TEXT NOT NULL,
              Title TEXT NOT NULL, CreatedAt TEXT NOT NULL, DueDate TEXT NOT NULL, Cost REAL NOT NULL, IsUrgent INTEGER NOT NULL);
            CREATE TABLE WorkOrderLines (WorkOrderId TEXT NOT NULL, TenantId TEXT NOT NULL, LineNo INTEGER NOT NULL,
              Description TEXT NOT NULL, Quantity INTEGER NOT NULL, Amount REAL NOT NULL);
            """);
        foreach (var (id, tenant, number, title, created, due, cost, urgent) in Orders)
        {
            Exec(keeper, "INSERT INTO WorkOrders VALUES ($id, $t, $n, $title, $c, $d, $cost, $u)",
                ("$id", id.ToString()), ("$t", tenant.ToString()), ("$n", number), ("$title", title),
                ("$c", created), ("$d", due), ("$cost", (double)cost), ("$u", urgent ? 1 : 0));
        }

        foreach (var (order, tenant, no, description, quantity, amount) in Lines)
        {
            Exec(keeper, "INSERT INTO WorkOrderLines VALUES ($o, $t, $no, $d, $q, $a)",
                ("$o", order.ToString()), ("$t", tenant.ToString()), ("$no", no), ("$d", description),
                ("$q", quantity), ("$a", (double)amount));
        }

        return keeper;
    }

    public static SqlReportConnection SqliteConnectionFor(SqliteConnection keeper, string name = "reporting") =>
        new(name, SqlDialect.Sqlite, () => new SqliteConnection(keeper.ConnectionString));

    public static string? PostgresConnectionString => Environment.GetEnvironmentVariable("PLATEN_TEST_POSTGRES");

    /// <summary>Creates a fresh schema holding the dataset, and a read-only role that can only SELECT from it.</summary>
    public static (string Schema, string ReadOnlyConnectionString) CreatePostgres()
    {
        var schema = "platen_" + Guid.NewGuid().ToString("N")[..12];
        var role = schema + "_ro";
        using var admin = new NpgsqlConnection(PostgresConnectionString);
        admin.Open();
        Exec(admin, $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}."WorkOrders" ("Id" uuid PRIMARY KEY, "TenantId" uuid NOT NULL, "Number" text NOT NULL,
              "Title" text NOT NULL, "CreatedAt" timestamp NOT NULL, "DueDate" date NOT NULL, "Cost" numeric(12,2) NOT NULL,
              "IsUrgent" boolean NOT NULL);
            CREATE TABLE {schema}."WorkOrderLines" ("WorkOrderId" uuid NOT NULL, "TenantId" uuid NOT NULL, "LineNo" int NOT NULL,
              "Description" text NOT NULL, "Quantity" int NOT NULL, "Amount" numeric(12,2) NOT NULL);
            CREATE ROLE {role} LOGIN PASSWORD 'platen_ro';
            GRANT USAGE ON SCHEMA {schema} TO {role};
            GRANT SELECT ON ALL TABLES IN SCHEMA {schema} TO {role};
            ALTER ROLE {role} SET search_path = {schema};
            """);
        foreach (var (id, tenant, number, title, created, due, cost, urgent) in Orders)
        {
            Exec(admin, $"INSERT INTO {schema}.\"WorkOrders\" VALUES (@id, @t, @n, @title, @c::timestamp, @d::date, @cost, @u)",
                ("id", id), ("t", tenant), ("n", number), ("title", title), ("c", created), ("d", due), ("cost", cost), ("u", urgent));
        }

        foreach (var (order, tenant, no, description, quantity, amount) in Lines)
        {
            Exec(admin, $"INSERT INTO {schema}.\"WorkOrderLines\" VALUES (@o, @t, @no, @d, @q, @a)",
                ("o", order), ("t", tenant), ("no", no), ("d", description), ("q", quantity), ("a", amount));
        }

        var builder = new NpgsqlConnectionStringBuilder(PostgresConnectionString)
        {
            Username = role, Password = "platen_ro", SearchPath = schema,
        };
        return (schema, builder.ConnectionString);
    }

    public static void Exec(System.Data.Common.DbConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (n, v) in parameters)
        {
            var p = command.CreateParameter();
            p.ParameterName = n;
            p.Value = v;
            command.Parameters.Add(p);
        }

        command.ExecuteNonQuery();
    }

    public static ReportDefinition Definition(string json)
    {
        var doc = (JsonObject)JsonNode.Parse(json)!;
        return new ReportDefinition(
            doc["key"]!.GetValue<string>(), doc["version"]!.GetValue<string>(),
            doc["dataSource"]!.GetValue<string>(), null, doc);
    }

    /// <summary>Wraps a dataSets block in a minimal valid definition.</summary>
    public static ReportDefinition WithDataSets(string dataSetsJson, string parametersJson = """[ { "name": "workOrderId", "type": "guid", "required": true } ]""") =>
        Definition($$"""
        {
          "schemaVersion": 1, "key": "wo-print", "version": "1.0.0", "title": "Work order",
          "dataSource": "wo-print-sql",
          "parameters": {{parametersJson}},
          "dataSets": {{dataSetsJson}},
          "body": [ { "id": "t", "type": "text", "text": "x" } ]
        }
        """);

    public static ReportParameters Params(params (string Key, string Value)[] values) =>
        new(values.ToDictionary(v => v.Key, v => v.Value));
}

internal sealed class FixedAmbient(IReadOnlyDictionary<string, object?> values) : ISqlAmbientParameterSource
{
    public IReadOnlyDictionary<string, object?> GetAmbientParameters() => values;

    public static FixedAmbient Tenant(Guid tenant) => new(new Dictionary<string, object?> { ["__tenantId"] = tenant });
}

/// <summary>Runs only when PLATEN_TEST_POSTGRES names a PostgreSQL server the tests may create schemas and roles on.</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(TestData.PostgresConnectionString))
        {
            Skip = "Set PLATEN_TEST_POSTGRES to a superuser connection string to run the PostgreSQL suite.";
        }
    }
}
