using System.Data.Common;
using System.Globalization;

namespace PlatenReports.Sql;

/// <summary>
/// What differs between databases, as far as running a report's own SQL is concerned — and
/// deliberately nothing more.
/// </summary>
/// <remarks>
/// <para>A dialect knows how to spell a parameter, what to say at the start of a session to make
/// it read-only and bounded, how to recognise its own connection, and which lexical forms its
/// SQL allows (dollar quotes, bracketed identifiers, …) so the statement gate can read it.</para>
/// <para>There is <b>no paging or identifier-quoting abstraction</b>, on purpose. The engine never
/// composes SQL, so it has nowhere to inject a <c>LIMIT</c>; doing so would need a full parser
/// per dialect, which is where every "portable SQL layer" dies. Row caps are applied by the
/// reader instead. The SQL body of a definition is written for one dialect, and that dialect is
/// checked against the connection so a mismatch fails loudly at the first render.</para>
/// </remarks>
public abstract class SqlDialect
{
    private protected SqlDialect()
    {
    }

    /// <summary>PostgreSQL, through Npgsql.</summary>
    public static SqlDialect Postgres { get; } = new PostgresDialect();

    /// <summary>SQLite, through Microsoft.Data.Sqlite.</summary>
    public static SqlDialect Sqlite { get; } = new SqliteDialect();

    /// <summary>Every dialect this build understands.</summary>
    public static IReadOnlyList<SqlDialect> All { get; } = [Postgres, Sqlite];

    /// <summary>The name a definition's <c>dataSets.dialect</c> uses, e.g. <c>postgres</c>.</summary>
    public abstract string Name { get; }

    /// <summary>Finds a dialect by the name a definition uses.</summary>
    /// <param name="name">The name, matched case-insensitively.</param>
    /// <returns>The dialect, or <see langword="null"/> when this build has none by that name.</returns>
    public static SqlDialect? FromName(string? name) =>
        All.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));

    internal abstract SqlLexerFeatures LexerFeatures { get; }

    /// <summary>The text that stands for a bound parameter inside a command.</summary>
    /// <param name="parameterName">The portable placeholder name, e.g. <c>workOrderId</c>.</param>
    /// <returns>The native token, e.g. <c>@p_workOrderId</c>.</returns>
    public virtual string ParameterToken(string parameterName) => "@" + DbParameterName(parameterName);

    /// <summary>The <see cref="DbParameter.ParameterName"/> the token above binds to.</summary>
    /// <param name="parameterName">The portable placeholder name.</param>
    /// <returns>The provider-side name.</returns>
    /// <remarks>
    /// Prefixed so a placeholder can never collide with a provider's own reserved names, and so
    /// a reader of a logged command sees at a glance which tokens are bound values.
    /// </remarks>
    public virtual string DbParameterName(string parameterName) => "p_" + parameterName;

    /// <summary>
    /// Statements run once, inside the render's transaction and before any data set, to make the
    /// session read-only and bounded.
    /// </summary>
    /// <param name="timeout">The command timeout the session should enforce server-side.</param>
    /// <returns>The statements, in order.</returns>
    public abstract IReadOnlyList<string> SessionPrelude(TimeSpan timeout);

    /// <summary>A statement that must <b>fail</b> on a correctly provisioned read-only connection.</summary>
    /// <remarks>
    /// Run by <see cref="SqlReadOnlyCanary"/> inside a transaction that is always rolled back.
    /// It is a plain <c>CREATE TABLE</c> rather than a temporary one: PostgreSQL grants
    /// <c>TEMP</c> to <c>PUBLIC</c> by default, so a properly read-only role can still create
    /// temporary tables and the canary would cry wolf.
    /// </remarks>
    public virtual string CanaryStatement =>
        "CREATE TABLE platen_canary_" + Guid.NewGuid().ToString("N") + " (x INTEGER)";

    /// <summary>Whether a connection belongs to this dialect's database.</summary>
    /// <param name="connection">The connection a logical connection name resolved to.</param>
    /// <returns><see langword="true"/> when the connection talks to this dialect's database.</returns>
    /// <remarks>
    /// Matched on the connection's type name so this package needs no reference to any driver:
    /// a host brings its own Npgsql or Microsoft.Data.Sqlite version.
    /// </remarks>
    public abstract bool Matches(DbConnection connection);

    /// <summary>Begins the transaction a render (or probe, or canary) runs in.</summary>
    /// <param name="connection">An open connection.</param>
    /// <returns>The transaction.</returns>
    public virtual DbTransaction BeginTransaction(DbConnection connection) => connection.BeginTransaction();

    /// <summary>Converts a parameter value to the form the driver should bind.</summary>
    /// <param name="value">The typed value, never <see langword="null"/>.</param>
    /// <returns>The value to bind.</returns>
    public virtual object ConvertParameterValue(object value) => value;

    /// <summary>Whether a driver exception means the statement ran out of time.</summary>
    /// <param name="exception">The exception the driver raised.</param>
    /// <returns><see langword="true"/> for a timeout or a statement cancelled by the server.</returns>
    public virtual bool IsTimeout(DbException exception) => false;

    /// <inheritdoc />
    public override string ToString() => Name;

    private static bool TypeNameIs(DbConnection connection, string fullName) =>
        string.Equals(connection.GetType().FullName, fullName, StringComparison.Ordinal);

    private sealed class PostgresDialect : SqlDialect
    {
        public override string Name => "postgres";

        internal override SqlLexerFeatures LexerFeatures =>
            SqlLexerFeatures.DollarQuotes | SqlLexerFeatures.NestedBlockComments | SqlLexerFeatures.EscapeStringPrefix;

        public override IReadOnlyList<string> SessionPrelude(TimeSpan timeout) =>
        [
            "SET TRANSACTION READ ONLY",
            // SET LOCAL takes no bind parameters; the value is an integer we formatted ourselves.
            "SET LOCAL statement_timeout = "
                + ((long)Math.Max(1, timeout.TotalMilliseconds)).ToString(CultureInfo.InvariantCulture),
        ];

        public override bool Matches(DbConnection connection) =>
            TypeNameIs(connection, "Npgsql.NpgsqlConnection");

        // 57014 query_canceled: what statement_timeout raises.
        public override bool IsTimeout(DbException exception) => exception.SqlState == "57014";
    }

    private sealed class SqliteDialect : SqlDialect
    {
        public override string Name => "sqlite";

        internal override SqlLexerFeatures LexerFeatures =>
            SqlLexerFeatures.BracketIdentifiers | SqlLexerFeatures.BacktickIdentifiers;

        // query_only is connection-scoped, not transaction-scoped. A reporting connection is
        // only ever used for reporting, so leaving it set is the point rather than a leak.
        public override IReadOnlyList<string> SessionPrelude(TimeSpan timeout) => ["PRAGMA query_only = ON"];

        public override bool Matches(DbConnection connection) =>
            TypeNameIs(connection, "Microsoft.Data.Sqlite.SqliteConnection")
            || TypeNameIs(connection, "System.Data.SQLite.SQLiteConnection");

        // Microsoft.Data.Sqlite's BeginTransaction() issues BEGIN IMMEDIATE, which takes the write
        // lock — and so fails on a connection opened Mode=ReadOnly, the very connection a report
        // should use. Its BeginTransaction(bool deferred) overload issues a plain, read-friendly
        // BEGIN. Found by reflection so this package needs no reference to the driver.
        public override DbTransaction BeginTransaction(DbConnection connection)
        {
            var deferred = connection.GetType().GetMethod(
                "BeginTransaction", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance, [typeof(bool)]);
            return deferred?.Invoke(connection, [true]) as DbTransaction ?? connection.BeginTransaction();
        }

        // Microsoft.Data.Sqlite binds a Guid as a 16-byte BLOB, which never equals the TEXT form
        // SQLite schemas almost always store. Bind the canonical lowercase text instead.
        public override object ConvertParameterValue(object value) => value switch
        {
            Guid g => g.ToString("D"),
            _ => value,
        };
    }
}

/// <summary>Lexical forms a dialect allows, so the gate can read its SQL correctly.</summary>
[Flags]
internal enum SqlLexerFeatures
{
    None = 0,

    /// <summary>PostgreSQL <c>$$ … $$</c> and <c>$tag$ … $tag$</c> strings.</summary>
    DollarQuotes = 1,

    /// <summary><c>[identifier]</c>, as SQL Server and SQLite read it.</summary>
    BracketIdentifiers = 2,

    /// <summary><c>`identifier`</c>, as MySQL and SQLite read it.</summary>
    BacktickIdentifiers = 4,

    /// <summary>PostgreSQL nests <c>/* /* */ */</c>; most databases do not.</summary>
    NestedBlockComments = 8,

    /// <summary>PostgreSQL <c>E'…'</c> strings, where a backslash escapes the next character.</summary>
    EscapeStringPrefix = 16,
}
