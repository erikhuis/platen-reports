using System.Data.Common;

namespace PlatenReports.Sql;

/// <summary>Host-wide limits and policies for SQL-backed reports.</summary>
/// <remarks>
/// Fail-fast at construction (<see cref="Validate"/>), so a nonsensical value stops the host at
/// startup instead of surfacing as an odd render months later.
/// </remarks>
public sealed class SqlReportOptions
{
    /// <summary>Shared defaults.</summary>
    public static readonly SqlReportOptions Default = new();

    /// <summary>
    /// How long one data set's command may run. Enforced client-side for every dialect, and
    /// server-side too where the dialect can (PostgreSQL <c>statement_timeout</c>).
    /// </summary>
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Row cap for a <c>many</c> data set that does not declare <c>maxRows</c>.</summary>
    public int DefaultMaxRows { get; init; } = 1000;

    /// <summary>The highest <c>maxRows</c> a definition may declare.</summary>
    public int MaxRowsCeiling { get; init; } = 10_000;

    /// <summary>Longest string a single cell may carry, in characters; longer values are cut on a character boundary.</summary>
    public int MaxCellChars { get; init; } = 8_000;

    /// <summary>Largest binary value a single cell may carry, in bytes; longer values are cut.</summary>
    public int MaxCellBytes { get; init; } = 1_048_576;

    /// <summary>
    /// When set, every data set's SQL must reference <see cref="TenantParameterName"/>, and a
    /// definition that forgets is rejected when its provider is built.
    /// </summary>
    /// <remarks>
    /// <b>Named for what it does, not what you might hope.</b> It is trivially defeated by
    /// <c>OR {{__tenantId}} = {{__tenantId}}</c>, so it is not tenant isolation. What it does is
    /// turn the likely failure — a predicate someone forgot — into a hard error. Real isolation
    /// is row-level security or per-tenant credentials on the database side.
    /// </remarks>
    public bool RequireTenantParameterReference { get; init; }

    /// <summary>The ambient parameter carrying the caller's tenant, and that <c>tenantColumn</c> checks rows against.</summary>
    public string TenantParameterName { get; init; } = "__tenantId";

    /// <summary>Throws when a value is out of range.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A limit is not positive, or the ceiling is below the default.</exception>
    /// <exception cref="ArgumentException">The tenant parameter name is not an ambient (<c>__</c>-prefixed) identifier.</exception>
    public void Validate()
    {
        if (CommandTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(CommandTimeout), CommandTimeout, "Must be positive.");
        }

        if (DefaultMaxRows <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(DefaultMaxRows), DefaultMaxRows, "Must be positive.");
        }

        if (MaxRowsCeiling < DefaultMaxRows)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxRowsCeiling), MaxRowsCeiling, "Must be at least DefaultMaxRows.");
        }

        if (MaxCellChars <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxCellChars), MaxCellChars, "Must be positive.");
        }

        if (MaxCellBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxCellBytes), MaxCellBytes, "Must be positive.");
        }

        if (!SqlDataSetsParser.IsAmbientName(TenantParameterName))
        {
            throw new ArgumentException(
                "TenantParameterName must be an ambient parameter: '__' followed by an identifier.", nameof(TenantParameterName));
        }
    }
}

/// <summary>How the <see cref="DateTime"/> values a connection returns should be read.</summary>
/// <remarks>
/// <para>ADO.NET drivers mostly return <see cref="DateTimeKind.Unspecified"/> — SQLite, SQL
/// Server <c>datetime2</c>, PostgreSQL <c>timestamp without time zone</c>. The engine only
/// converts <see cref="DateTimeKind.Utc"/> values to the report's time zone, so an
/// unnormalised value prints as UTC while labelled local: a silent, plausible-looking wrong
/// timestamp on a printed document. This setting decides what the materialiser stamps.</para>
/// </remarks>
public enum SqlDateTimeHandling
{
    /// <summary>The database stores UTC. Values are marked UTC and converted to the report's zone. The default.</summary>
    Utc = 0,

    /// <summary>The database stores wall-clock values with no zone. They print exactly as stored, never converted.</summary>
    Unspecified = 1,

    /// <summary>The database stores the <em>application server's</em> local time. Values are converted to UTC, then to the report's zone.</summary>
    Local = 2,
}

/// <summary>One logical connection a definition may name.</summary>
/// <remarks>
/// A definition names a connection; it never carries one. The host decides what each name
/// means — and should point every one at a dedicated <b>read-only</b> database principal.
/// </remarks>
public sealed class SqlReportConnection
{
    /// <summary>Declares a connection.</summary>
    /// <param name="name">The name definitions use in <c>dataSets.connection</c>.</param>
    /// <param name="dialect">The database behind it.</param>
    /// <param name="factory">Creates a new, <b>unopened</b> connection. Called once per render.</param>
    /// <param name="dateTimeHandling">How to read the <see cref="DateTime"/> values it returns.</param>
    public SqlReportConnection(
        string name, SqlDialect dialect, Func<DbConnection> factory,
        SqlDateTimeHandling dateTimeHandling = SqlDateTimeHandling.Utc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(factory);
        Name = name;
        Dialect = dialect;
        Factory = factory;
        DateTimeHandling = dateTimeHandling;
    }

    /// <summary>The name definitions use.</summary>
    public string Name { get; }

    /// <summary>The database behind it.</summary>
    public SqlDialect Dialect { get; }

    /// <summary>Creates a new, unopened connection.</summary>
    public Func<DbConnection> Factory { get; }

    /// <summary>How to read the <see cref="DateTime"/> values it returns.</summary>
    public SqlDateTimeHandling DateTimeHandling { get; }
}

/// <summary>The allowlist of logical connections: the only connections a definition can reach.</summary>
public sealed class SqlReportConnections
{
    private readonly Dictionary<string, SqlReportConnection> _connections;

    /// <summary>Builds the allowlist.</summary>
    /// <param name="connections">The connections. Names must be unique, case-insensitively.</param>
    public SqlReportConnections(IEnumerable<SqlReportConnection> connections)
    {
        _connections = new Dictionary<string, SqlReportConnection>(StringComparer.OrdinalIgnoreCase);
        foreach (var connection in connections)
        {
            if (!_connections.TryAdd(connection.Name, connection))
            {
                throw new ArgumentException($"Duplicate report connection name '{connection.Name}'.", nameof(connections));
            }
        }
    }

    /// <summary>Finds a connection by name.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The connection, or <see langword="null"/>.</returns>
    public SqlReportConnection? Get(string name) => _connections.GetValueOrDefault(name);

    /// <summary>Every connection.</summary>
    public IReadOnlyCollection<SqlReportConnection> All => _connections.Values;
}

/// <summary>Supplies the host-owned, <c>__</c>-prefixed parameters for the current render.</summary>
/// <remarks>
/// <para>Ambient parameters are how facts only the host knows reach report SQL:
/// <c>{{__tenantId}}</c>, or <c>{{__canViewWorkOrders}}</c> for a cross-domain permission gate.
/// A definition can reference them but never declare them, and a value with the same name in a
/// render request is ignored — a caller cannot choose its own tenant.</para>
/// <para>Called once per render, on the render's thread, so an implementation can read the
/// current request (through <c>IHttpContextAccessor</c>, say) while being registered as a
/// singleton.</para>
/// </remarks>
public interface ISqlAmbientParameterSource
{
    /// <summary>The ambient values for the current render.</summary>
    /// <returns>Name (with its <c>__</c> prefix) to value. A <see langword="null"/> value binds SQL <c>NULL</c>.</returns>
    IReadOnlyDictionary<string, object?> GetAmbientParameters();
}

/// <summary>A data set's command failed in the database.</summary>
/// <remarks>
/// The <see cref="Exception.Message"/> is safe to show anyone: it names the data set and a
/// correlation id, never the SQL or the driver's text. The driver exception is the
/// <see cref="Exception.InnerException"/> — log it against <see cref="CorrelationId"/>, and
/// show it only to a caller allowed to author SQL.
/// </remarks>
public sealed class SqlReportExecutionException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="dataSet">The data set whose command failed.</param>
    /// <param name="isTimeout">Whether it ran out of time.</param>
    /// <param name="inner">The driver's exception.</param>
    public SqlReportExecutionException(string dataSet, bool isTimeout, Exception inner)
        : this(dataSet, isTimeout, Guid.NewGuid().ToString("N")[..12], inner)
    {
    }

    private SqlReportExecutionException(string dataSet, bool isTimeout, string correlationId, Exception inner)
        : base(
            isTimeout
                ? $"Report data set '{dataSet}' timed out (correlation id {correlationId})."
                : $"Report data set '{dataSet}' failed (correlation id {correlationId}).",
            inner)
    {
        DataSet = dataSet;
        IsTimeout = isTimeout;
        CorrelationId = correlationId;
    }

    /// <summary>The data set whose command failed.</summary>
    public string DataSet { get; }

    /// <summary>Whether it ran out of time.</summary>
    public bool IsTimeout { get; }

    /// <summary>Ties the safe message to the logged detail.</summary>
    public string CorrelationId { get; }
}

/// <summary>A row came back for a tenant other than the caller's. The render is refused.</summary>
public sealed class SqlReportTenantMismatchException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="dataSet">The data set that returned the row.</param>
    /// <param name="tenantColumn">The column that was checked.</param>
    public SqlReportTenantMismatchException(string dataSet, string tenantColumn)
        : base($"Report data set '{dataSet}' returned a row whose '{tenantColumn}' is not the caller's tenant. The render was refused.")
    {
        DataSet = dataSet;
        TenantColumn = tenantColumn;
    }

    /// <summary>The data set that returned the row.</summary>
    public string DataSet { get; }

    /// <summary>The column that was checked.</summary>
    public string TenantColumn { get; }
}
