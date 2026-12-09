using System.Data;
using System.Data.Common;
using System.Globalization;
using PlatenReports.Model;

namespace PlatenReports.Sql;

/// <summary>
/// An <see cref="IReportDataProvider"/> for one report definition, answering from that
/// definition's own <c>dataSets</c>.
/// </summary>
/// <remarks>
/// <para>Built per definition by <see cref="SqlReportDataProviderFactory"/>; <c>Key</c>,
/// <c>Parameters</c> and <c>DescribeFields()</c> all come from the definition it was built
/// with, so the provider interface needed no new members to support SQL.</para>
/// <para>A render opens one connection and one transaction, runs the dialect's read-only
/// prelude, then <b>one command per data set</b> — never one per parent row. Child rows are
/// matched to their parents in memory by <c>parentKey</c>/<c>childKey</c>; a child row with no
/// matching parent is dropped. The transaction is always rolled back.</para>
/// <para>Output shape: a <c>single</c> set becomes a <c>Dictionary&lt;string, object?&gt;</c> (or
/// <see langword="null"/>); a <c>many</c> set becomes a <c>List&lt;object?&gt;</c> of them, with
/// <c>&lt;name&gt;Count</c> and <c>&lt;name&gt;Truncated</c> beside it. That is exactly the shape
/// the table binder requires; anything else renders an empty table without complaint.</para>
/// </remarks>
public sealed class SqlReportDataProvider : IReportDataProvider
{
    private readonly SqlReportConnection _connection;
    private readonly SqlReportOptions _options;
    private readonly ISqlAmbientParameterSource? _ambient;
    private readonly HashSet<string> _ambientNames;
    private readonly Lock _describeLock = new();
    private ReportFieldNode? _fields;

    /// <summary>Builds the provider. Prefer <see cref="SqlReportDataProviderFactory"/>, which validates the definition first.</summary>
    /// <param name="key">The definition's <c>dataSource</c>.</param>
    /// <param name="parameters">The definition's declared parameters.</param>
    /// <param name="dataSets">The definition's validated <c>dataSets</c>.</param>
    /// <param name="connection">The logical connection <paramref name="dataSets"/> names.</param>
    /// <param name="options">Host limits and policies.</param>
    /// <param name="ambient">Host-supplied <c>__</c> parameters, if the host has any.</param>
    public SqlReportDataProvider(
        string key,
        IReadOnlyList<ReportParameterDefinition> parameters,
        SqlDataSetsDefinition dataSets,
        SqlReportConnection connection,
        SqlReportOptions options,
        ISqlAmbientParameterSource? ambient = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        Key = key;
        Parameters = parameters;
        DataSets = dataSets;
        _connection = connection;
        _options = options;
        _ambient = ambient;
        _ambientNames = dataSets.Sets
            .SelectMany(s => s.Statement.ParameterNames)
            .Where(SqlDataSetsParser.IsAmbientName)
            .ToHashSet(StringComparer.Ordinal);
        if (dataSets.Sets.Any(s => s.TenantColumn is not null))
        {
            _ambientNames.Add(options.TenantParameterName);
        }
    }

    /// <inheritdoc />
    public string Key { get; }

    /// <inheritdoc />
    public IReadOnlyList<ReportParameterDefinition> Parameters { get; }

    /// <summary>The data sets this provider runs.</summary>
    public SqlDataSetsDefinition DataSets { get; }

    /// <inheritdoc />
    /// <remarks>
    /// Declared <c>columns[]</c> are used as-is and need no database. A set without them is
    /// probed once with <see cref="CommandBehavior.SchemaOnly"/> — every parameter bound to
    /// <c>NULL</c>, nothing read — and the whole tree is cached for the provider's lifetime,
    /// because the designer asks on every autocomplete keystroke. A probe that fails leaves
    /// that set without columns and is retried on the next call.
    /// </remarks>
    public ReportFieldNode DescribeFields()
    {
        lock (_describeLock)
        {
            if (_fields is not null)
            {
                return _fields;
            }

            var probeFailed = false;
            var columns = new Dictionary<string, IReadOnlyList<ReportFieldNode>>(StringComparer.Ordinal);
            foreach (var set in DataSets.Sets)
            {
                if (set.Columns is not null)
                {
                    columns[set.Name] = set.Columns.Select(c => ReportFieldNode.Scalar(c.Name, c.Type)).ToList();
                }
                else if (TryProbe(set, out var probed))
                {
                    columns[set.Name] = probed;
                }
                else
                {
                    columns[set.Name] = [];
                    probeFailed = true;
                }
            }

            var root = ReportFieldNode.Object("root", [.. Level(parent: null), ReportFieldDescriber.MetaNode()]);
            if (!probeFailed)
            {
                _fields = root;
            }

            return root;

            IEnumerable<ReportFieldNode> Level(string? parent)
            {
                foreach (var set in DataSets.Sets.Where(s => s.Parent == parent))
                {
                    var children = columns[set.Name].Concat(Level(set.Name)).ToArray();
                    if (set.Cardinality == SqlDataSetCardinality.Single)
                    {
                        yield return ReportFieldNode.Object(set.Name, children);
                    }
                    else
                    {
                        yield return ReportFieldNode.Collection(set.Name, children);
                        yield return ReportFieldNode.Scalar(set.Name + "Count", "number");
                        yield return ReportFieldNode.Scalar(set.Name + "Truncated", "bool");
                    }
                }
            }
        }
    }

    /// <inheritdoc />
    public async Task<ReportDataContext> LoadAsync(ReportParameters parameters, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var values = BindValues(parameters);

        await using var connection = OpenGuarded();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var statement in DataSets.Dialect.SessionPrelude(_options.CommandTimeout))
            {
                await using var prelude = connection.CreateCommand();
                prelude.Transaction = transaction;
                prelude.CommandText = statement;
                await prelude.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            var materializer = new SqlRowMaterializer(_connection.DateTimeHandling, _options);
            var results = new Dictionary<string, (List<Dictionary<string, object?>> Rows, bool Truncated)>(StringComparer.Ordinal);
            foreach (var set in DataSets.Sets)
            {
                var result = await RunAsync(connection, transaction, set, values, materializer, ct).ConfigureAwait(false);
                CheckTenant(set, result.Rows, values);
                results[set.Name] = result;
            }

            return new ReportDataContext(Assemble(results));
        }
        finally
        {
            // Never commit. The prelude already made the transaction read-only where the
            // dialect can; rolling back is the second half of that promise.
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e) when (e is DbException or InvalidOperationException)
            {
                // The connection broke mid-render; the original exception is the one that matters.
            }
        }
    }

    private DbConnection OpenGuarded()
    {
        var connection = _connection.Factory()
            ?? throw new InvalidOperationException($"Report connection '{_connection.Name}' factory returned null.");
        if (!DataSets.Dialect.Matches(connection))
        {
            var type = connection.GetType().FullName;
            connection.Dispose();
            throw new InvalidOperationException(
                $"Report '{Key}' declares dialect '{DataSets.Dialect.Name}', but connection '{_connection.Name}' "
                + $"is a {type}. The SQL is written for one database; refusing to run it against another.");
        }

        return connection;
    }

    private Dictionary<string, object?> BindValues(ReportParameters parameters)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var p in Parameters)
        {
            values[p.Name] = (p.Type.ToLowerInvariant(), p.Required) switch
            {
                ("guid", true) => parameters.GetRequiredGuid(p.Name),
                ("guid", false) => parameters.GetGuid(p.Name),
                ("int", true) => parameters.GetRequiredInt(p.Name),
                ("int", false) => parameters.GetInt(p.Name),
                ("decimal", true) => parameters.GetRequiredDecimal(p.Name),
                ("decimal", false) => parameters.GetDecimal(p.Name),
                ("date", true) => parameters.GetRequiredDate(p.Name),
                ("date", false) => parameters.GetDate(p.Name),
                ("bool", true) => parameters.GetRequiredBool(p.Name),
                ("bool", false) => parameters.GetBool(p.Name),
                (_, true) => parameters.GetString(p.Name)
                    ?? throw new ReportParameterException($"Required parameter '{p.Name}' is missing."),
                _ => parameters.GetString(p.Name),
            };
        }

        if (_ambientNames.Count > 0)
        {
            // Only from the host. A request parameter named '__tenantId' never reaches here:
            // the loop above reads declared names only, and '__' names cannot be declared.
            var ambient = _ambient?.GetAmbientParameters()
                ?? throw new InvalidOperationException(
                    $"Report '{Key}' references ambient parameters ({string.Join(", ", _ambientNames)}) but the host "
                    + $"registered no {nameof(ISqlAmbientParameterSource)}.");
            foreach (var name in _ambientNames)
            {
                if (!ambient.TryGetValue(name, out var value))
                {
                    throw new InvalidOperationException(
                        $"Report '{Key}' references ambient parameter '{name}', which the host did not supply.");
                }

                values[name] = value;
            }
        }

        return values;
    }

    private async Task<(List<Dictionary<string, object?>> Rows, bool Truncated)> RunAsync(
        DbConnection connection, DbTransaction transaction, SqlDataSetDefinition set,
        Dictionary<string, object?> values, SqlRowMaterializer materializer, CancellationToken ct)
    {
        await using var command = CreateCommand(connection, transaction, set, values);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_options.CommandTimeout);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(timeout.Token).ConfigureAwait(false);
            var declared = set.Columns?.ToDictionary(c => c.Name, c => c.Type, StringComparer.Ordinal);
            return await materializer.ReadAsync(reader, set.MaxRows, declared, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new SqlReportExecutionException(set.Name, isTimeout: true, e);
        }
        catch (DbException e)
        {
            var timedOut = DataSets.Dialect.IsTimeout(e) || (timeout.IsCancellationRequested && !ct.IsCancellationRequested);
            throw new SqlReportExecutionException(set.Name, timedOut, e);
        }
    }

    private DbCommand CreateCommand(
        DbConnection connection, DbTransaction? transaction, SqlDataSetDefinition set, IReadOnlyDictionary<string, object?> values)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = set.Statement.CommandText;
        command.CommandTimeout = (int)Math.Ceiling(_options.CommandTimeout.TotalSeconds);
        var declaredTypes = Parameters.ToDictionary(p => p.Name, p => p.Type, StringComparer.Ordinal);
        foreach (var name in set.Statement.ParameterNames)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@" + DataSets.Dialect.DbParameterName(name);
            var value = values.GetValueOrDefault(name);
            if (value is null)
            {
                parameter.Value = DBNull.Value;
                // A typed null, so '(@p IS NULL OR col = @p)' can resolve the parameter's type.
                if (declaredTypes.TryGetValue(name, out var type) && NullDbType(type) is { } dbType)
                {
                    parameter.DbType = dbType;
                }
            }
            else
            {
                parameter.Value = DataSets.Dialect.ConvertParameterValue(value);
            }

            command.Parameters.Add(parameter);
        }

        return command;
    }

    private static DbType? NullDbType(string type) => type.ToLowerInvariant() switch
    {
        "guid" => DbType.Guid,
        "int" => DbType.Int32,
        "decimal" => DbType.Decimal,
        "bool" => DbType.Boolean,
        "date" => DbType.DateTime,
        "string" => DbType.String,
        _ => null,
    };

    private bool TryProbe(SqlDataSetDefinition set, out IReadOnlyList<ReportFieldNode> columns)
    {
        columns = [];
        try
        {
            using var connection = OpenGuarded();
            connection.Open();
            using var transaction = connection.BeginTransaction();
            try
            {
                foreach (var statement in DataSets.Dialect.SessionPrelude(_options.CommandTimeout))
                {
                    using var prelude = connection.CreateCommand();
                    prelude.Transaction = transaction;
                    prelude.CommandText = statement;
                    prelude.ExecuteNonQuery();
                }

                using var command = CreateCommand(connection, transaction, set, new Dictionary<string, object?>());
                using var reader = command.ExecuteReader(CommandBehavior.SchemaOnly);
                columns = reader.GetColumnSchema()
                    .Select(c => ReportFieldNode.Scalar(c.ColumnName, KindOf(c.DataType)))
                    .ToList();
                return true;
            }
            finally
            {
                transaction.Rollback();
            }
        }
        catch (Exception e) when (e is DbException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    private static string KindOf(Type? type)
    {
        if (type is null || type == typeof(byte[]) || type == typeof(object))
        {
            return "string";
        }

        return ReportFieldDescriber.ScalarKindOf(type);
    }

    private void CheckTenant(SqlDataSetDefinition set, List<Dictionary<string, object?>> rows, Dictionary<string, object?> values)
    {
        if (set.TenantColumn is not { } column)
        {
            return;
        }

        var expected = KeyOf(values.GetValueOrDefault(_options.TenantParameterName))
            ?? throw new InvalidOperationException(
                $"Data set '{set.Name}' declares tenantColumn '{column}', but the host supplied no "
                + $"'{_options.TenantParameterName}' value to check it against.");
        foreach (var row in rows)
        {
            if (!row.TryGetValue(column, out var actual))
            {
                throw new InvalidOperationException(
                    $"Data set '{set.Name}' declares tenantColumn '{column}', but its SQL does not return that column.");
            }

            if (!Equals(KeyOf(actual), expected))
            {
                throw new SqlReportTenantMismatchException(set.Name, column);
            }
        }
    }

    private Dictionary<string, object?> Assemble(
        Dictionary<string, (List<Dictionary<string, object?>> Rows, bool Truncated)> results)
    {
        var root = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var set in DataSets.Sets)
        {
            var (rows, truncated) = results[set.Name];
            if (set.Cardinality == SqlDataSetCardinality.Single && truncated)
            {
                throw new InvalidOperationException(
                    $"Data set '{set.Name}' is declared 'single' but its SQL returned more than one row.");
            }

            if (set.Parent is null)
            {
                if (set.Cardinality == SqlDataSetCardinality.Single)
                {
                    if (rows.Count == 0 && set.Required)
                    {
                        throw new KeyNotFoundException($"No '{set.Name}' record matches the report parameters.");
                    }

                    root[set.Name] = rows.FirstOrDefault();
                }
                else
                {
                    Place(root, set, rows.Cast<object?>().ToList(), truncated);
                }

                continue;
            }

            AttachChildren(set, results[set.Parent].Rows, rows, truncated);
        }

        return root;
    }

    private static void AttachChildren(
        SqlDataSetDefinition set, List<Dictionary<string, object?>> parents,
        List<Dictionary<string, object?>> children, bool truncated)
    {
        var byKey = new Dictionary<object, List<object?>>();
        foreach (var parent in parents)
        {
            if (!parent.TryGetValue(set.ParentKey!, out var raw))
            {
                throw new InvalidOperationException(
                    $"Data set '{set.Name}' joins on parentKey '{set.ParentKey}', which parent '{set.Parent}' does not return.");
            }

            var list = new List<object?>();
            if (KeyOf(raw) is { } key)
            {
                byKey.TryAdd(key, list);
                list = byKey[key];
            }

            if (set.Cardinality == SqlDataSetCardinality.Many)
            {
                Place(parent, set, list, truncated);
            }
            else
            {
                parent[set.Name] = null;
            }
        }

        foreach (var child in children)
        {
            if (!child.TryGetValue(set.ChildKey!, out var raw))
            {
                throw new InvalidOperationException(
                    $"Data set '{set.Name}' joins on childKey '{set.ChildKey}', which its SQL does not return.");
            }

            // Orphans — rows with no matching parent — are dropped.
            if (KeyOf(raw) is { } key && byKey.TryGetValue(key, out var siblings))
            {
                siblings.Add(child);
            }
        }

        foreach (var parent in parents)
        {
            if (KeyOf(parent[set.ParentKey!]) is not { } key || !byKey.TryGetValue(key, out var list))
            {
                continue;
            }

            if (set.Cardinality == SqlDataSetCardinality.Many)
            {
                parent[set.Name + "Count"] = list.Count;
            }
            else
            {
                parent[set.Name] = list.FirstOrDefault();
            }
        }
    }

    private static void Place(Dictionary<string, object?> holder, SqlDataSetDefinition set, List<object?> rows, bool truncated)
    {
        holder[set.Name] = rows;
        holder[set.Name + "Count"] = rows.Count;
        holder[set.Name + "Truncated"] = truncated;
    }

    /// <summary>A join or tenant key, compared across the types different drivers return for the same value.</summary>
    internal static object? KeyOf(object? value) => value switch
    {
        null or DBNull => null,
        Guid g => g,
        string s when Guid.TryParse(s, out var g) => g,
        string s => s,
        sbyte or byte or short or ushort or int or uint or long => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        decimal d when d == decimal.Truncate(d) && d is >= long.MinValue and <= long.MaxValue => (long)d,
        byte[] { Length: 16 } b => new Guid(b),
        _ => value,
    };
}
