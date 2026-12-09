using FluentAssertions;
using Xunit;

namespace PlatenReports.Sql.Tests;

public class SqlStatementGateTests
{
    private static (PreparedSqlStatement? Statement, List<string> Errors) Prepare(string sql, SqlDialect? dialect = null)
    {
        var errors = new List<string>();
        var statement = SqlStatementGate.Prepare(sql, dialect ?? SqlDialect.Postgres, errors);
        return (statement, errors);
    }

    [Theory]
    [InlineData("SELECT 1")]
    [InlineData("select * from t")]
    [InlineData("WITH x AS (SELECT 1 AS a) SELECT a FROM x")]
    [InlineData("(SELECT 1) UNION ALL (SELECT 2)")]
    [InlineData("VALUES (1), (2)")]
    [InlineData("SELECT 1;")]
    [InlineData("SELECT 1; -- trailing comment")]
    [InlineData("SELECT 1 /* block */ ;  ")]
    public void Accepts_a_single_read_statement(string sql)
    {
        var (statement, errors) = Prepare(sql);
        errors.Should().BeEmpty();
        statement.Should().NotBeNull();
    }

    [Theory]
    // The origin console split on IndexOf(';') and rejected this as two statements.
    [InlineData("SELECT * FROM t WHERE name = 'a;b'")]
    [InlineData("SELECT * FROM t WHERE name = 'it''s; fine'")]
    [InlineData("SELECT \"weird;name\" FROM t")]
    [InlineData("SELECT 1 -- a; b\n")]
    [InlineData("SELECT 1 /* a; b */")]
    [InlineData("SELECT $$a;b$$")]
    [InlineData("SELECT $tag$ ; DELETE FROM t; $tag$")]
    [InlineData("SELECT E'it\\'s; ok'")]
    public void A_semicolon_or_keyword_inside_a_literal_or_comment_is_not_code(string sql)
    {
        var (_, errors) = Prepare(sql);
        errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData("SELECT 1; SELECT 2")]
    [InlineData("SELECT 1; DELETE FROM t")]
    [InlineData("SELECT 1;;")]
    public void Rejects_more_than_one_statement(string sql)
    {
        var (statement, errors) = Prepare(sql);
        statement.Should().BeNull();
        errors.Should().Contain(e => e.Contains("single statement"));
    }

    [Theory]
    [InlineData("DELETE FROM t")]
    [InlineData("UPDATE t SET a = 1")]
    [InlineData("INSERT INTO t VALUES (1)")]
    [InlineData("DROP TABLE t")]
    [InlineData("COMMENT ON TABLE t IS 'x'")]
    [InlineData("CALL p()")]
    [InlineData("EXPLAIN ANALYZE SELECT 1")]
    public void Rejects_anything_that_is_not_a_query(string sql)
    {
        var (statement, errors) = Prepare(sql);
        statement.Should().BeNull();
        errors.Should().NotBeEmpty();
    }

    [Theory]
    // Starts with WITH, so a leading-token check alone accepts it.
    [InlineData("WITH x AS (DELETE FROM t RETURNING *) SELECT * FROM x")]
    [InlineData("WITH x AS (UPDATE t SET a = 1 RETURNING *) SELECT * FROM x")]
    [InlineData("SELECT * INTO new_table FROM t")]
    [InlineData("SELECT * FROM t FOR UPDATE")]
    [InlineData("select 1 from t where exists (insert into t values (1) returning 1)")]
    public void Scans_the_whole_statement_for_forbidden_keywords(string sql)
    {
        var (statement, errors) = Prepare(sql);
        statement.Should().BeNull();
        errors.Should().Contain(e => e.Contains("Forbidden keyword"));
    }

    [Fact]
    public void A_qualified_or_quoted_name_that_spells_a_keyword_is_allowed()
    {
        Prepare("SELECT t.update, \"delete\" FROM t").Errors.Should().BeEmpty();
    }

    [Fact]
    public void Common_column_names_that_are_statement_verbs_elsewhere_are_allowed()
    {
        Prepare("SELECT comment, owner, lock FROM t").Errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData("SELECT pg_sleep(10)")]
    [InlineData("SELECT pg_read_file('/etc/passwd')")]
    [InlineData("SELECT * FROM dblink('host=x', 'select 1') AS t(a int)")]
    [InlineData("SELECT query_to_xml('delete from t', true, true, '')")]
    [InlineData("SELECT set_config('role', 'admin', true)")]
    [InlineData("SELECT PG_SLEEP (1)")]
    public void Rejects_denied_functions(string sql)
    {
        var (statement, errors) = Prepare(sql);
        statement.Should().BeNull();
        errors.Should().Contain(e => e.Contains("is not allowed"));
    }

    [Fact]
    public void Rejects_sqlite_extension_loading()
    {
        Prepare("SELECT load_extension('evil')", SqlDialect.Sqlite).Errors.Should().NotBeEmpty();
    }

    [Fact]
    public void A_denied_function_name_used_as_a_column_is_not_a_call()
    {
        Prepare("SELECT t.sleep, edit FROM t").Errors.Should().BeEmpty();
    }

    [Fact]
    public void Rewrites_placeholders_to_native_tokens_and_lists_them_once()
    {
        var (statement, errors) = Prepare(
            "SELECT * FROM t WHERE a = {{x}} AND (b IS NULL OR b = {{ y }}) AND c = {{x}}");
        errors.Should().BeEmpty();
        statement!.CommandText.Should().Be(
            "SELECT * FROM t WHERE a = @p_x AND (b IS NULL OR b = @p_y) AND c = @p_x");
        statement.ParameterNames.Should().Equal("x", "y");
    }

    [Fact]
    public void Postgres_casts_survive_the_rewrite()
    {
        var (statement, _) = Prepare("SELECT {{id}}::uuid, a::text FROM t");
        statement!.CommandText.Should().Be("SELECT @p_id::uuid, a::text FROM t");
    }

    [Fact]
    public void Drops_the_trailing_semicolon()
    {
        Prepare("SELECT 1 ;").Statement!.CommandText.Should().Be("SELECT 1");
    }

    [Theory]
    [InlineData("SELECT {{ a | upcase }}")]
    [InlineData("SELECT {{a.b}}")]
    [InlineData("SELECT {{1a}}")]
    [InlineData("SELECT {{}}")]
    [InlineData("SELECT {{a")]
    public void Only_a_bare_name_is_a_placeholder_not_a_scriban_expression(string sql)
    {
        var (statement, errors) = Prepare(sql);
        statement.Should().BeNull();
        errors.Should().ContainSingle();
    }

    [Theory]
    [InlineData("SELECT * FROM t WHERE a = '{{x}}'")]
    [InlineData("SELECT * FROM t WHERE a LIKE '%{{x}}%'")]
    [InlineData("SELECT 1 -- {{x}}")]
    [InlineData("SELECT 1 /* {{x}} */")]
    [InlineData("SELECT \"{{x}}\" FROM t")]
    [InlineData("SELECT $$ {{x}} $$")]
    public void A_placeholder_inside_a_literal_or_comment_is_an_error(string sql)
    {
        var (statement, errors) = Prepare(sql);
        statement.Should().BeNull();
        errors.Should().Contain(e => e.Contains("Placeholder inside"));
    }

    [Theory]
    [InlineData("SELECT 'unterminated")]
    [InlineData("SELECT /* unterminated")]
    [InlineData("SELECT $x$ unterminated")]
    public void Rejects_unterminated_literals_and_comments(string sql)
    {
        Prepare(sql).Errors.Should().NotBeEmpty();
    }

    [Fact]
    public void Postgres_nests_block_comments()
    {
        Prepare("SELECT 1 /* outer /* inner */ still comment; DELETE */").Errors.Should().BeEmpty();
    }

    [Fact]
    public void Sqlite_reads_brackets_and_backticks_as_identifiers()
    {
        Prepare("SELECT [delete;], `update` FROM t", SqlDialect.Sqlite).Errors.Should().BeEmpty();
    }

    [Fact]
    public void A_positional_dollar_parameter_is_not_a_dollar_quote()
    {
        // $1 is not '$tag$', and must not swallow the rest of the statement.
        Prepare("SELECT $1, 'a;b'").Errors.Should().BeEmpty();
    }
}
