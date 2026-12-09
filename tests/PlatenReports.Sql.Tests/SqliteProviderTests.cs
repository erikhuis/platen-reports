using FluentAssertions;
using Microsoft.Data.Sqlite;
using PlatenReports.Model;
using Xunit;

namespace PlatenReports.Sql.Tests;

public sealed class SqliteProviderTests : IDisposable
{
    private readonly SqliteConnection _keeper = TestData.CreateSqlite();

    public void Dispose() => _keeper.Dispose();

    private SqlReportDataProviderFactory Factory(SqlReportOptions? options = null, ISqlAmbientParameterSource? ambient = null) =>
        new(new SqlReportConnections([TestData.SqliteConnectionFor(_keeper)]), options, ambient ?? FixedAmbient.Tenant(TestData.TenantA));

    private static IReadOnlyDictionary<string, object?> AsRow(object? value) =>
        value.Should().BeAssignableTo<IReadOnlyDictionary<string, object?>>().Subject;

    [Fact]
    public async Task Loads_a_single_parent_with_its_children_in_the_binder_shape()
    {
        var provider = Factory().Create(TestData.WithDataSets(Corpus.WorkOrderPrint("sqlite")));

        var data = await provider.LoadAsync(TestData.Params(("workOrderId", TestData.Order1.ToString())), default);

        var order = AsRow(data.Root["workOrder"]);
        order.Should().BeOfType<Dictionary<string, object?>>();
        order["id"].Should().Be(TestData.Order1);
        order["number"].Should().Be("WO-001");
        order["cost"].Should().Be(125.5m);
        order["isUrgent"].Should().Be(true);
        order["dueDate"].Should().Be(new DateOnly(2026, 3, 5));
        order["createdAt"].Should().Be(new DateTime(2026, 3, 1, 9, 30, 0, DateTimeKind.Utc));
        ((DateTime)order["createdAt"]!).Kind.Should().Be(DateTimeKind.Utc);

        // The table binder requires exactly List<object?> of Dictionary<string, object?>.
        var lines = order["lines"].Should().BeOfType<List<object?>>().Subject;
        lines.Should().HaveCount(2).And.AllBeOfType<Dictionary<string, object?>>();
        AsRow(lines[0])["description"].Should().Be("Seal kit");
        AsRow(lines[1])["amount"].Should().Be(40.25m);
        AsRow(lines[1])["quantity"].Should().Be(2L);
        order["linesCount"].Should().Be(2);
        order["linesTruncated"].Should().Be(false);
    }

    [Fact]
    public async Task Required_single_with_no_row_is_not_found()
    {
        var provider = Factory().Create(TestData.WithDataSets(Corpus.WorkOrderPrint("sqlite")));

        var act = () => provider.LoadAsync(TestData.Params(("workOrderId", Guid.NewGuid().ToString())), default);

        await act.Should().ThrowAsync<KeyNotFoundException>();
    }

    [Fact]
    public async Task Another_tenants_record_is_not_found_because_the_predicate_uses_the_ambient_tenant()
    {
        var provider = Factory().Create(TestData.WithDataSets(Corpus.WorkOrderPrint("sqlite")));

        var act = () => provider.LoadAsync(TestData.Params(("workOrderId", TestData.OrderOtherTenant.ToString())), default);

        await act.Should().ThrowAsync<KeyNotFoundException>();
    }

    [Fact]
    public async Task A_request_parameter_cannot_choose_its_own_tenant()
    {
        var provider = Factory().Create(TestData.WithDataSets(Corpus.WorkOrderPrint("sqlite")));

        var act = () => provider.LoadAsync(TestData.Params(
            ("workOrderId", TestData.OrderOtherTenant.ToString()), ("__tenantId", TestData.TenantB.ToString())), default);

        await act.Should().ThrowAsync<KeyNotFoundException>();
    }

    [Fact]
    public async Task Tenant_column_mismatch_fails_the_render()
    {
        // The SQL forgets the tenant predicate; the per-row assertion catches it.
        var definition = TestData.WithDataSets("""
        { "connection": "reporting", "dialect": "sqlite",
          "sets": [ { "name": "orders", "tenantColumn": "tenantId",
                      "sql": "SELECT Id AS id, TenantId AS tenantId FROM WorkOrders" } ] }
        """, "[]");
        var provider = Factory().Create(definition);

        var act = () => provider.LoadAsync(ReportParameters.Empty, default);

        (await act.Should().ThrowAsync<SqlReportTenantMismatchException>()).Which.DataSet.Should().Be("orders");
    }

    [Fact]
    public async Task Missing_ambient_value_is_a_host_error()
    {
        var provider = Factory(ambient: new FixedAmbient(new Dictionary<string, object?>()))
            .Create(TestData.WithDataSets(Corpus.WorkOrderPrint("sqlite")));

        var act = () => provider.LoadAsync(TestData.Params(("workOrderId", TestData.Order1.ToString())), default);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*__tenantId*");
    }

    [Fact]
    public async Task Many_sets_cap_rows_and_say_so()
    {
        var definition = TestData.WithDataSets("""
        { "connection": "reporting", "dialect": "sqlite",
          "sets": [ { "name": "lines", "maxRows": 2,
                      "sql": "SELECT Description AS description FROM WorkOrderLines ORDER BY Description" } ] }
        """, "[]");
        var provider = Factory().Create(definition);

        var data = await provider.LoadAsync(ReportParameters.Empty, default);

        data.Root["lines"].Should().BeOfType<List<object?>>().Which.Should().HaveCount(2);
        data.Root["linesCount"].Should().Be(2);
        data.Root["linesTruncated"].Should().Be(true);
    }

    [Fact]
    public async Task Children_correlate_in_memory_with_one_command_per_set_and_orphans_are_dropped()
    {
        var definition = TestData.WithDataSets("""
        { "connection": "reporting", "dialect": "sqlite",
          "sets": [
            { "name": "orders", "sql": "SELECT Id AS id, Number AS number FROM WorkOrders WHERE TenantId = {{__tenantId}} ORDER BY Number" },
            { "name": "lines", "parent": "orders", "parentKey": "id", "childKey": "workOrderId",
              "sql": "SELECT WorkOrderId AS workOrderId, Description AS description FROM WorkOrderLines ORDER BY LineNo" } ] }
        """, "[]");
        var provider = Factory().Create(definition);

        var data = await provider.LoadAsync(ReportParameters.Empty, default);

        var orders = (List<object?>)data.Root["orders"]!;
        orders.Should().HaveCount(2);
        var first = AsRow(orders[0]);
        ((List<object?>)first["lines"]!).Select(l => AsRow(l)["description"]).Should().Equal("Seal kit", "Labour");
        first["linesCount"].Should().Be(2);
        ((List<object?>)AsRow(orders[1])["lines"]!).Should().ContainSingle();
        // The other tenant's line had no parent here and is nowhere in the tree.
        orders.SelectMany(o => (List<object?>)AsRow(o)["lines"]!).Select(l => AsRow(l)["description"])
            .Should().NotContain("Not yours");
    }

    [Fact]
    public async Task A_single_set_that_returns_two_rows_fails()
    {
        var definition = TestData.WithDataSets("""
        { "connection": "reporting", "dialect": "sqlite",
          "sets": [ { "name": "order", "cardinality": "single", "sql": "SELECT Id AS id FROM WorkOrders" } ] }
        """, "[]");

        var act = () => Factory().Create(definition).LoadAsync(ReportParameters.Empty, default);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*more than one row*");
    }

    [Fact]
    public async Task Parameters_are_bound_never_spliced()
    {
        var definition = TestData.WithDataSets("""
        { "connection": "reporting", "dialect": "sqlite",
          "sets": [ { "name": "orders", "sql": "SELECT Number AS number FROM WorkOrders WHERE Title = {{title}}" } ] }
        """, """[ { "name": "title", "type": "string", "required": true } ]""");
        var provider = Factory().Create(definition);
        const string hostile = "x' OR '1'='1";

        var data = await provider.LoadAsync(TestData.Params(("title", hostile)), default);

        provider.DataSets.Sets[0].Statement.CommandText.Should().NotContain(hostile).And.Contain("@p_title");
        ((List<object?>)data.Root["orders"]!).Should().BeEmpty();

        // A semicolon inside a bound value is data, not a statement separator.
        var semi = await provider.LoadAsync(TestData.Params(("title", "Inspect boiler; annual")), default);
        ((List<object?>)semi.Root["orders"]!).Should().ContainSingle();
    }

    [Fact]
    public async Task Optional_parameters_bind_null_for_the_is_null_or_pattern()
    {
        var definition = TestData.WithDataSets("""
        { "connection": "reporting", "dialect": "sqlite",
          "sets": [ { "name": "orders",
            "sql": "SELECT Number AS number FROM WorkOrders WHERE ({{urgent}} IS NULL OR IsUrgent = {{urgent}}) AND TenantId = {{__tenantId}}" } ] }
        """, """[ { "name": "urgent", "type": "bool", "required": false } ]""");
        var provider = Factory().Create(definition);

        var all = await provider.LoadAsync(ReportParameters.Empty, default);
        var urgent = await provider.LoadAsync(TestData.Params(("urgent", "true")), default);

        ((List<object?>)all.Root["orders"]!).Should().HaveCount(2);
        ((List<object?>)urgent.Root["orders"]!).Should().ContainSingle();
    }

    [Fact]
    public async Task Missing_required_parameter_is_a_parameter_error()
    {
        var provider = Factory().Create(TestData.WithDataSets(Corpus.WorkOrderPrint("sqlite")));

        var act = () => provider.LoadAsync(ReportParameters.Empty, default);

        await act.Should().ThrowAsync<ReportParameterException>();
    }

    [Fact]
    public async Task A_database_error_surfaces_with_a_correlation_id_and_no_sql()
    {
        var definition = TestData.WithDataSets("""
        { "connection": "reporting", "dialect": "sqlite",
          "sets": [ { "name": "orders", "sql": "SELECT NoSuchColumn FROM WorkOrders" } ] }
        """, "[]");

        var act = () => Factory().Create(definition).LoadAsync(ReportParameters.Empty, default);

        var error = (await act.Should().ThrowAsync<SqlReportExecutionException>()).Which;
        error.CorrelationId.Should().NotBeNullOrEmpty();
        error.Message.Should().Contain(error.CorrelationId).And.NotContain("NoSuchColumn");
        error.InnerException.Should().BeAssignableTo<System.Data.Common.DbException>();
        error.IsTimeout.Should().BeFalse();
    }

    [Fact]
    public async Task The_session_is_read_only_even_if_something_slipped_past_the_gate()
    {
        // Bypass the gate on purpose by building the definition by hand: the prelude must still
        // stop the write.
        var connection = TestData.SqliteConnectionFor(_keeper);
        var dataSets = new SqlDataSetsDefinition("reporting", SqlDialect.Sqlite,
        [
            new SqlDataSetDefinition
            {
                Name = "evil",
                Statement = new PreparedSqlStatement("DELETE FROM WorkOrders RETURNING Id", []),
                MaxRows = 10,
            },
        ], "x");
        var provider = new SqlReportDataProvider("evil", [], dataSets, connection, SqlReportOptions.Default);

        var act = () => provider.LoadAsync(ReportParameters.Empty, default);

        await act.Should().ThrowAsync<SqlReportExecutionException>();
        using var check = _keeper.CreateCommand();
        check.CommandText = "SELECT count(*) FROM WorkOrders";
        check.ExecuteScalar().Should().Be(3L);
    }

    [Fact]
    public async Task Dialect_mismatch_with_the_live_connection_fails_loudly()
    {
        // The host misconfigured the connection: declared postgres, actually SQLite.
        var lying = new SqlReportConnection("reporting", SqlDialect.Postgres, () => new SqliteConnection(_keeper.ConnectionString));
        var factory = new SqlReportDataProviderFactory(new SqlReportConnections([lying]));
        var provider = factory.Create(TestData.WithDataSets(
            """{ "connection": "reporting", "dialect": "postgres", "sets": [ { "name": "x", "sql": "SELECT 1 AS a" } ] }""", "[]"));

        var act = () => provider.LoadAsync(ReportParameters.Empty, default);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*declares dialect 'postgres'*");
    }

    [Fact]
    public void Describes_fields_from_declared_columns_with_no_database()
    {
        var connection = new SqlReportConnection("reporting", SqlDialect.Sqlite,
            () => throw new InvalidOperationException("must not connect"));
        var factory = new SqlReportDataProviderFactory(new SqlReportConnections([connection]));
        var provider = factory.Create(TestData.WithDataSets(Corpus.WorkOrderPrint("sqlite")));

        var root = provider.DescribeFields();

        ReportFieldNode.PathExists(root.Children!, "workOrder.number").Should().BeTrue();
        ReportFieldNode.PathExists(root.Children!, "workOrder.lines.amount").Should().BeTrue();
        ReportFieldNode.PathExists(root.Children!, "workOrder.linesCount").Should().BeTrue();
        ReportFieldNode.PathExists(root.Children!, "workOrder.linesTruncated").Should().BeTrue();
        ReportFieldNode.PathExists(root.Children!, "meta.generatedAt").Should().BeTrue();
        var order = root.Children!.Single(c => c.Name == "workOrder");
        order.Children!.Single(c => c.Name == "cost").Type.Should().Be("number");
        order.Children!.Single(c => c.Name == "lines").IsCollection.Should().BeTrue();
    }

    [Fact]
    public void Probes_undeclared_columns_once_and_caches_the_tree()
    {
        var opened = 0;
        var connection = new SqlReportConnection("reporting", SqlDialect.Sqlite, () =>
        {
            opened++;
            return new SqliteConnection(_keeper.ConnectionString);
        });
        var factory = new SqlReportDataProviderFactory(new SqlReportConnections([connection]));
        var provider = factory.Create(TestData.WithDataSets("""
        { "connection": "reporting", "dialect": "sqlite",
          "sets": [ { "name": "orders", "sql": "SELECT Number AS number, Cost AS cost FROM WorkOrders WHERE Id = {{workOrderId}}" } ] }
        """));

        var first = provider.DescribeFields();
        var second = provider.DescribeFields();

        second.Should().BeSameAs(first);
        opened.Should().Be(1);
        var orders = first.Children!.Single(c => c.Name == "orders");
        orders.Children!.Select(c => c.Name).Should().Equal("number", "cost");
    }

    [Fact]
    public void The_factory_caches_providers_per_definition_version()
    {
        var factory = Factory();
        var a = factory.Create(TestData.WithDataSets(Corpus.WorkOrderPrint("sqlite")));
        var b = factory.Create(TestData.WithDataSets(Corpus.WorkOrderPrint("sqlite")));

        b.Should().BeSameAs(a);
    }

    [Fact]
    public async Task A_writable_connection_fails_the_canary_and_a_read_only_one_passes()
    {
        var writable = TestData.SqliteConnectionFor(_keeper);
        (await SqlReadOnlyCanary.CanWriteAsync(writable)).Should().BeTrue();
        var ensure = () => SqlReadOnlyCanary.EnsureReadOnlyAsync(new SqlReportConnections([writable]));
        await ensure.Should().ThrowAsync<InvalidOperationException>().WithMessage("*refusing to start*");

        var path = Path.Combine(Path.GetTempPath(), $"platen-canary-{Guid.NewGuid():N}.db");
        try
        {
            using (var create = new SqliteConnection($"Data Source={path}"))
            {
                create.Open();
                TestData.Exec(create, "CREATE TABLE t (x INTEGER)");
            }

            var readOnly = new SqlReportConnection("ro", SqlDialect.Sqlite,
                () => new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False"));
            (await SqlReadOnlyCanary.CanWriteAsync(readOnly)).Should().BeFalse();
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }

        // The canary rolled back: nothing was left behind.
        using var check = _keeper.CreateCommand();
        check.CommandText = "SELECT count(*) FROM sqlite_master WHERE name LIKE 'platen_canary_%'";
        check.ExecuteScalar().Should().Be(0L);
    }

    [Fact]
    public async Task The_registry_serves_sql_definitions_and_prefers_hand_written_providers()
    {
        var sqlDefinition = TestData.WithDataSets(Corpus.WorkOrderPrint("sqlite"));
        var source = new PlatenReports.Definitions.InMemoryDefinitionSource(sqlDefinition.Document.ToJsonString());
        var registry = new SqlReportDataProviderRegistry(source, Factory());

        registry.Get("wo-print-sql").Should().BeOfType<SqlReportDataProvider>();
        registry.Get("WO-PRINT-SQL").Should().NotBeNull();
        registry.Get("nope").Should().BeNull();
        registry.All().Should().ContainSingle();

        var data = await registry.Get("wo-print-sql")!.LoadAsync(
            TestData.Params(("workOrderId", TestData.Order2.ToString())), default);
        AsRow(data.Root["workOrder"])["number"].Should().Be("WO-002");
    }

    [Fact]
    public async Task Renders_repeatedly_over_a_read_only_file_connection()
    {
        // Regression: Microsoft.Data.Sqlite's BeginTransaction() is BEGIN IMMEDIATE, which needs
        // the write lock and fails on Mode=ReadOnly once a pooled connection has query_only set.
        var path = Path.Combine(Path.GetTempPath(), $"platen-ro-{Guid.NewGuid():N}.db");
        try
        {
            using (var create = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                create.Open();
                TestData.Exec(create, "CREATE TABLE t (x INTEGER); INSERT INTO t VALUES (1), (2);");
            }

            var connection = new SqlReportConnection("reporting", SqlDialect.Sqlite,
                () => new SqliteConnection($"Data Source={path};Mode=ReadOnly"));
            var connections = new SqlReportConnections([connection]);
            await SqlReadOnlyCanary.EnsureReadOnlyAsync(connections);
            var provider = new SqlReportDataProviderFactory(connections).Create(TestData.WithDataSets("""
            { "connection": "reporting", "dialect": "sqlite", "sets": [ { "name": "xs", "sql": "SELECT x FROM t" } ] }
            """, "[]"));

            for (var i = 0; i < 3; i++)
            {
                var data = await provider.LoadAsync(ReportParameters.Empty, default);
                data.Root["xsCount"].Should().Be(2);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}
