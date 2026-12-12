using System.Collections;
using FluentAssertions;
using Npgsql;

namespace PlatenReports.Sql.Tests;

/// <summary>
/// Runs against a real PostgreSQL server when <c>PLATEN_TEST_POSTGRES</c> is set (CI sets it).
/// Each test gets its own schema and a read-only role that can only SELECT from it.
/// </summary>
public sealed class PostgresProviderTests
{
    private static SqlReportConnection Connection(string connectionString, string name = "reporting") =>
        new(name, SqlDialect.Postgres, () => new NpgsqlConnection(connectionString));

    private static SqlReportDataProviderFactory Factory(string connectionString, SqlReportOptions? options = null) =>
        new(new SqlReportConnections([Connection(connectionString)]), options, FixedAmbient.Tenant(TestData.TenantA));

    [PostgresFact]
    public async Task Loads_the_corpus_report()
    {
        var (_, ro) = TestData.CreatePostgres();
        var provider = Factory(ro).Create(TestData.WithDataSets(Corpus.WorkOrderPrint("postgres")));

        var data = await provider.LoadAsync(TestData.Params(("workOrderId", TestData.Order1.ToString())), default);

        var order = (Dictionary<string, object?>)data.Root["workOrder"]!;
        order["id"].Should().Be(TestData.Order1);
        order["dueDate"].Should().Be(new DateOnly(2026, 3, 5));
        order["createdAt"].Should().Be(new DateTime(2026, 3, 1, 9, 30, 0, DateTimeKind.Utc));
        ((List<object?>)order["lines"]!).Should().HaveCount(2);
    }

    /// <summary>
    /// The dialect-neutrality proof: one report, one SQL body per dialect, identical trees. This
    /// is the only test that backs the README's claim that the SQL body is the only thing that
    /// changes between databases.
    /// </summary>
    [PostgresFact]
    public async Task Postgres_and_sqlite_produce_identical_trees()
    {
        var (_, ro) = TestData.CreatePostgres();
        using var keeper = TestData.CreateSqlite();
        var parameters = TestData.Params(("workOrderId", TestData.Order1.ToString()));

        var pg = await Factory(ro).Create(TestData.WithDataSets(Corpus.WorkOrderPrint("postgres"))).LoadAsync(parameters, default);
        var lite = await new SqlReportDataProviderFactory(
                new SqlReportConnections([TestData.SqliteConnectionFor(keeper)]), null, FixedAmbient.Tenant(TestData.TenantA))
            .Create(TestData.WithDataSets(Corpus.WorkOrderPrint("sqlite"))).LoadAsync(parameters, default);

        AssertSameTree(pg.Root, lite.Root, "$");
    }

    [PostgresFact]
    public async Task The_read_only_role_passes_the_canary_and_the_superuser_fails_it()
    {
        var (_, ro) = TestData.CreatePostgres();

        (await SqlReadOnlyCanary.CanWriteAsync(Connection(ro))).Should().BeFalse();
        (await SqlReadOnlyCanary.CanWriteAsync(Connection(TestData.PostgresConnectionString!))).Should().BeTrue();
    }

    [PostgresFact]
    public async Task The_transaction_is_read_only_even_for_a_writable_principal()
    {
        var (schema, _) = TestData.CreatePostgres();
        var admin = new NpgsqlConnectionStringBuilder(TestData.PostgresConnectionString) { SearchPath = schema }.ConnectionString;
        var dataSets = new SqlDataSetsDefinition("reporting", SqlDialect.Postgres,
        [
            new SqlDataSetDefinition
            {
                Name = "evil",
                Statement = new PreparedSqlStatement("WITH d AS (DELETE FROM \"WorkOrders\" RETURNING 1) SELECT * FROM d", []),
                MaxRows = 10,
            },
        ], "x");
        var provider = new SqlReportDataProvider("evil", [], dataSets, Connection(admin), SqlReportOptions.Default);

        var act = () => provider.LoadAsync(ReportParameters.Empty, default);

        (await act.Should().ThrowAsync<SqlReportExecutionException>()).Which.InnerException!.Message
            .Should().Contain("read-only transaction");
    }

    [PostgresFact]
    public async Task A_slow_statement_times_out_server_side()
    {
        var (_, ro) = TestData.CreatePostgres();
        var definition = TestData.WithDataSets("""
        { "connection": "reporting", "dialect": "postgres",
          "sets": [ { "name": "slow", "sql": "SELECT count(*) AS n FROM generate_series(1, 2000000000)" } ] }
        """, "[]");
        var provider = Factory(ro, new SqlReportOptions { CommandTimeout = TimeSpan.FromMilliseconds(300) }).Create(definition);

        var act = () => provider.LoadAsync(ReportParameters.Empty, default);

        (await act.Should().ThrowAsync<SqlReportExecutionException>()).Which.IsTimeout.Should().BeTrue();
    }

    [PostgresFact]
    public async Task Optional_null_parameters_resolve_their_type()
    {
        var (_, ro) = TestData.CreatePostgres();
        var definition = TestData.WithDataSets("""
        { "connection": "reporting", "dialect": "postgres",
          "sets": [ { "name": "orders",
            "sql": "SELECT \"Number\" AS \"number\" FROM \"WorkOrders\" WHERE ({{from}} IS NULL OR \"CreatedAt\" >= {{from}}) AND ({{id}} IS NULL OR \"Id\" = {{id}}) AND \"TenantId\" = {{__tenantId}} ORDER BY 1" } ] }
        """, """[ { "name": "from", "type": "date", "required": false }, { "name": "id", "type": "guid", "required": false } ]""");
        var provider = Factory(ro).Create(definition);

        var all = await provider.LoadAsync(ReportParameters.Empty, default);
        var later = await provider.LoadAsync(TestData.Params(("from", "2026-03-02")), default);

        ((List<object?>)all.Root["orders"]!).Should().HaveCount(2);
        ((List<object?>)later.Root["orders"]!).Should().ContainSingle();
    }

    [PostgresFact]
    public void Probes_column_types_through_the_shared_vocabulary()
    {
        var (_, ro) = TestData.CreatePostgres();
        var definition = TestData.WithDataSets("""
        { "connection": "reporting", "dialect": "postgres",
          "sets": [ { "name": "order", "cardinality": "single",
            "sql": "SELECT \"Id\" AS \"id\", \"Number\" AS \"number\", \"CreatedAt\" AS \"createdAt\", \"Cost\" AS \"cost\", \"IsUrgent\" AS \"isUrgent\" FROM \"WorkOrders\" WHERE \"Id\" = {{workOrderId}}" } ] }
        """);

        var order = Factory(ro).Create(definition).DescribeFields().Children!.Single(c => c.Name == "order");

        order.Children!.Select(c => (c.Name, c.Type)).Should().Equal(
            ("id", "guid"), ("number", "string"), ("createdAt", "date"), ("cost", "number"), ("isUrgent", "bool"));
    }

    private static void AssertSameTree(object? expected, object? actual, string path)
    {
        switch (expected)
        {
            case IReadOnlyDictionary<string, object?> e:
                var a = actual.Should().BeAssignableTo<IReadOnlyDictionary<string, object?>>($"{path} is an object").Subject;
                a.Keys.Should().BeEquivalentTo(e.Keys, $"{path} has the same keys");
                foreach (var key in e.Keys)
                {
                    AssertSameTree(e[key], a[key], $"{path}.{key}");
                }

                break;
            case IList e:
                var list = actual.Should().BeAssignableTo<IList>($"{path} is a list").Subject;
                list.Count.Should().Be(e.Count, $"{path} has the same length");
                for (var i = 0; i < e.Count; i++)
                {
                    AssertSameTree(e[i], list[i], $"{path}[{i}]");
                }

                break;
            default:
                actual?.GetType().Should().Be(expected?.GetType(), $"{path} has the same type");
                actual.Should().Be(expected, $"{path} has the same value");
                if (expected is DateTime dt)
                {
                    ((DateTime)actual!).Kind.Should().Be(dt.Kind, $"{path} has the same kind");
                }

                break;
        }
    }
}
