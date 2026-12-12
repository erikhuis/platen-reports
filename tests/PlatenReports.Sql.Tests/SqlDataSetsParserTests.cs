using FluentAssertions;
using PlatenReports.Model;
using Xunit;

namespace PlatenReports.Sql.Tests;

public class SqlDataSetsParserTests
{
    private static readonly ReportParameterDefinition[] Declared = [new("workOrderId", "guid", true)];

    private static IReadOnlyList<string> Errors(string dataSets, SqlReportOptions? options = null,
        IReadOnlyList<ReportParameterDefinition>? parameters = null)
    {
        var doc = TestData.WithDataSets(dataSets).Document;
        try
        {
            SqlDataSetsParser.Parse(doc, parameters ?? Declared, options ?? SqlReportOptions.Default);
            return [];
        }
        catch (ReportValidationException e)
        {
            return e.Errors;
        }
    }

    private static string One(string set, string dialect = "postgres") =>
        $$"""{ "connection": "reporting", "dialect": "{{dialect}}", "sets": [ {{set}} ] }""";

    [Fact]
    public void The_corpus_definitions_are_valid()
    {
        Errors(Corpus.WorkOrderPrint("postgres")).Should().BeEmpty();
        Errors(Corpus.WorkOrderPrint("sqlite")).Should().BeEmpty();
    }

    [Theory]
    [InlineData("connectionString", "Host=evil;Password=x")]
    [InlineData("host", "db.example.com")]
    [InlineData("password", "hunter2")]
    [InlineData("Server", "x")]
    public void Connection_material_is_rejected_with_a_specific_error(string key, string value)
    {
        var json = $$"""{ "connection": "reporting", "dialect": "postgres", "{{key}}": "{{value}}", "sets": [ { "name": "a", "sql": "SELECT 1" } ] }""";

        Errors(json).Should().ContainSingle().Which.Should().Contain($"'{key}' is not allowed").And.Contain("logical connection");
    }

    [Fact]
    public void Connection_material_inside_a_set_is_rejected_too()
    {
        Errors(One("""{ "name": "a", "sql": "SELECT 1", "connectionString": "x" }"""))
            .Should().Contain(e => e.Contains("'connectionString' is not allowed"));
    }

    [Fact]
    public void Unknown_dialect_and_missing_connection_are_errors()
    {
        Errors("""{ "dialect": "oracle", "sets": [ { "name": "a", "sql": "SELECT 1" } ] }""")
            .Should().Contain(e => e.Contains("connection' is required"))
            .And.Contain(e => e.Contains("dialect' must be one of: postgres, sqlite"));
    }

    [Fact]
    public void An_undeclared_placeholder_is_an_error_but_an_ambient_one_is_not()
    {
        Errors(One("""{ "name": "a", "sql": "SELECT 1 WHERE x = {{nope}} AND t = {{__tenantId}}" }"""))
            .Should().ContainSingle().Which.Should().Contain("{{nope}}").And.Contain("not a declared parameter");
    }

    [Fact]
    public void A_definition_cannot_declare_an_ambient_parameter()
    {
        Errors(One("""{ "name": "a", "sql": "SELECT 1" }"""), parameters: [new("__tenantId", "guid", true)])
            .Should().ContainSingle().Which.Should().Contain("reserved for host-supplied");
    }

    [Fact]
    public void Gate_errors_are_reported_against_the_set()
    {
        Errors(One("""{ "name": "a", "sql": "WITH x AS (DELETE FROM t RETURNING *) SELECT * FROM x" }"""))
            .Should().ContainSingle().Which.Should().StartWith("dataSets.sets[0] ('a').sql: Forbidden keyword 'DELETE'");
    }

    [Fact]
    public void Sql_may_be_an_array_of_lines()
    {
        Errors(One("""{ "name": "a", "sql": [ "SELECT 1", "WHERE {{workOrderId}} IS NOT NULL" ] }""")).Should().BeEmpty();
    }

    [Fact]
    public void Require_tenant_parameter_reference_turns_a_forgotten_predicate_into_an_error()
    {
        var strict = new SqlReportOptions { RequireTenantParameterReference = true };

        Errors(One("""{ "name": "a", "sql": "SELECT 1" }"""), strict)
            .Should().ContainSingle().Which.Should().Contain("must reference {{__tenantId}}");
        Errors(One("""{ "name": "a", "sql": "SELECT 1 WHERE t = {{__tenantId}}" }"""), strict).Should().BeEmpty();
    }

    [Fact]
    public void A_child_needs_an_earlier_parent_and_both_keys()
    {
        var json = """
        { "connection": "reporting", "dialect": "postgres", "sets": [
          { "name": "child", "parent": "later", "sql": "SELECT 1" },
          { "name": "later", "sql": "SELECT 1" } ] }
        """;

        Errors(json).Should().Contain(e => e.Contains("must be a data set declared earlier"))
            .And.Contain(e => e.Contains("needs both 'parentKey' and 'childKey'"));
    }

    [Fact]
    public void Declared_columns_must_cover_the_join_and_tenant_columns()
    {
        var json = """
        { "connection": "reporting", "dialect": "postgres", "sets": [
          { "name": "p", "sql": "SELECT 1", "columns": [ { "name": "id", "type": "guid" } ] },
          { "name": "c", "parent": "p", "parentKey": "nope", "childKey": "pid", "tenantColumn": "t",
            "sql": "SELECT 1", "columns": [ { "name": "x", "type": "string" } ] } ] }
        """;

        Errors(json).Should().HaveCount(3)
            .And.Contain(e => e.Contains("childKey 'pid'"))
            .And.Contain(e => e.Contains("tenantColumn 't'"))
            .And.Contain(e => e.Contains("parentKey (on 'p') 'nope'"));
    }

    [Fact]
    public void Emitted_names_may_not_collide()
    {
        var json = """
        { "connection": "reporting", "dialect": "postgres", "sets": [
          { "name": "lines", "sql": "SELECT 1" },
          { "name": "linesCount", "cardinality": "single", "sql": "SELECT 1" },
          { "name": "meta", "cardinality": "single", "sql": "SELECT 1" } ] }
        """;

        Errors(json).Should().Contain(e => e.Contains("'linesCount' is produced twice"))
            .And.Contain(e => e.Contains("'meta' is reserved"));
    }

    [Theory]
    [InlineData(""" "maxRows": 0 """)]
    [InlineData(""" "maxRows": 10001 """)]
    [InlineData(""" "maxRows": "ten" """)]
    [InlineData(""" "cardinality": "several" """)]
    [InlineData(""" "required": true """)]
    public void Bad_set_options_are_errors(string extra)
    {
        Errors(One($$"""{ "name": "a", "sql": "SELECT 1", {{extra}} }""")).Should().NotBeEmpty();
    }

    [Fact]
    public void Every_problem_is_reported_at_once()
    {
        Errors("""
            { "connection": "reporting", "dialect": "postgres", "sets": [
              { "name": "1bad", "sql": "DELETE FROM t" }, { "sql": "SELECT {{x | y}}" } ] }
            """)
            .Should().HaveCountGreaterThan(3);
    }

    [Fact]
    public void The_hash_changes_with_the_block()
    {
        var a = SqlDataSetsParser.Parse(TestData.WithDataSets(One("""{ "name": "a", "sql": "SELECT 1" }""")).Document, Declared, SqlReportOptions.Default);
        var b = SqlDataSetsParser.Parse(TestData.WithDataSets(One("""{ "name": "a", "sql": "SELECT 2" }""")).Document, Declared, SqlReportOptions.Default);

        a.Hash.Should().NotBe(b.Hash);
    }

    [Fact]
    public void A_definition_with_dataSets_still_parses_as_a_report_definition()
    {
        // dataSets is an additive property: the core parser ignores it, so no schemaVersion bump.
        var act = () => ReportDefinitionParser.Parse(TestData.WithDataSets(Corpus.WorkOrderPrint("postgres")).Document);

        act.Should().NotThrow();
    }

    [Fact]
    public void Options_fail_fast()
    {
        new Action(() => new SqlReportOptions { DefaultMaxRows = 0 }.Validate()).Should().Throw<ArgumentOutOfRangeException>();
        new Action(() => new SqlReportOptions { DefaultMaxRows = 50, MaxRowsCeiling = 10 }.Validate()).Should().Throw<ArgumentOutOfRangeException>();
        new Action(() => new SqlReportOptions { TenantParameterName = "tenantId" }.Validate()).Should().Throw<ArgumentException>();
        new Action(() => new SqlReportOptions { CommandTimeout = TimeSpan.Zero }.Validate()).Should().Throw<ArgumentOutOfRangeException>();
    }
}
