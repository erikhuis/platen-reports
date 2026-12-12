using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PlatenReports.Model;

namespace PlatenReports.Sql;

/// <summary>Whether a data set yields one row or a list.</summary>
public enum SqlDataSetCardinality
{
    /// <summary>A list of rows, capped at <c>maxRows</c>.</summary>
    Many = 0,

    /// <summary>At most one row: an object, or <see langword="null"/> when there is none.</summary>
    Single = 1,
}

/// <summary>A declared result column. Lets the field tree be described with no database.</summary>
/// <param name="Name">The column alias, exactly as the SQL spells it and as paths bind it.</param>
/// <param name="Type">One of <c>string</c>, <c>number</c>, <c>date</c>, <c>bool</c>, <c>guid</c>.</param>
public sealed record SqlColumnDefinition(string Name, string Type);

/// <summary>One named query in a definition's <c>dataSets</c>.</summary>
public sealed record SqlDataSetDefinition
{
    /// <summary>The key the rows appear under in the data tree.</summary>
    public required string Name { get; init; }

    /// <summary>One row, or a list.</summary>
    public SqlDataSetCardinality Cardinality { get; init; }

    /// <summary>For a <c>single</c> set: no row means the record does not exist, and the render fails as not-found.</summary>
    public bool Required { get; init; }

    /// <summary>The statement after the gate.</summary>
    public required PreparedSqlStatement Statement { get; init; }

    /// <summary>The set whose rows this one's rows nest under, if any.</summary>
    public string? Parent { get; init; }

    /// <summary>The column on the parent's rows that children match.</summary>
    public string? ParentKey { get; init; }

    /// <summary>The column on this set's rows that matches <see cref="ParentKey"/>.</summary>
    public string? ChildKey { get; init; }

    /// <summary>Row cap for the whole set, across every parent.</summary>
    public int MaxRows { get; init; }

    /// <summary>A column every row must carry with the caller's tenant id.</summary>
    public string? TenantColumn { get; init; }

    /// <summary>Declared columns, or <see langword="null"/> when the set does not declare them.</summary>
    public IReadOnlyList<SqlColumnDefinition>? Columns { get; init; }
}

/// <summary>A definition's whole <c>dataSets</c> block, validated.</summary>
/// <param name="Connection">The logical connection name.</param>
/// <param name="Dialect">The dialect the SQL is written for.</param>
/// <param name="Sets">The data sets, parents before children.</param>
/// <param name="Hash">A stable hash of the block's JSON: part of the field-probe cache key.</param>
public sealed record SqlDataSetsDefinition(
    string Connection, SqlDialect Dialect, IReadOnlyList<SqlDataSetDefinition> Sets, string Hash);

/// <summary>Reads and validates the <c>dataSets</c> block of a report definition.</summary>
/// <remarks>
/// <para><b><c>{{name}}</c> in SQL is a bound parameter, not Scriban.</b> Everywhere else in a
/// definition, <c>{{ }}</c> is a template expression. Inside <c>sql</c> it is a placeholder for
/// one declared parameter, rewritten to the dialect's native token and bound as a real
/// <c>DbParameter</c>. Only a bare name is allowed: <c>{{ workOrderId }}</c> works,
/// <c>{{ workOrderId | upcase }}</c> is a validation error.</para>
/// </remarks>
public static class SqlDataSetsParser
{
    /// <summary>The definition property this parser reads.</summary>
    public const string PropertyName = "dataSets";

    private static readonly HashSet<string> ColumnTypes = new(StringComparer.Ordinal)
        { "string", "number", "date", "bool", "guid" };

    // A definition names a connection. If one of these shows up it is somebody trying to carry
    // one, and it must not quietly "work" — or quietly be ignored either.
    private static readonly HashSet<string> ConnectionMaterialKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "connectionString", "connection_string", "connString", "dsn", "dataSource", "data source",
        "host", "hostname", "server", "port", "database", "initialCatalog",
        "user", "username", "userId", "user id", "uid", "password", "pwd",
    };

    /// <summary>Whether a definition carries a <c>dataSets</c> block at all.</summary>
    /// <param name="document">The definition document.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool HasDataSets(JsonObject document) => document[PropertyName] is not null;

    /// <summary>Whether <paramref name="name"/> is an ambient parameter name: <c>__</c> then an identifier.</summary>
    /// <param name="name">The name.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsAmbientName(string? name) =>
        name is { Length: > 2 } && name.StartsWith("__", StringComparison.Ordinal) && SqlLexer.IsIdentifier(name);

    /// <summary>Parses and validates the block.</summary>
    /// <param name="document">The definition document.</param>
    /// <param name="parameters">The definition's declared parameters, which placeholders may reference.</param>
    /// <param name="options">Host limits and policies.</param>
    /// <returns>The validated block.</returns>
    /// <exception cref="ReportValidationException">Anything is wrong; every problem is listed.</exception>
    public static SqlDataSetsDefinition Parse(
        JsonObject document, IReadOnlyList<ReportParameterDefinition> parameters, SqlReportOptions options)
    {
        var errors = new List<string>();
        if (document[PropertyName] is not JsonObject block)
        {
            throw new ReportValidationException($"'{PropertyName}' must be an object.");
        }

        RejectConnectionMaterial(block, PropertyName, errors);

        var connection = ReadString(block, "connection", PropertyName, errors);
        if (string.IsNullOrWhiteSpace(connection))
        {
            errors.Add($"'{PropertyName}.connection' is required: the name of a connection the host configured.");
        }

        var dialectName = ReadString(block, "dialect", PropertyName, errors);
        var dialect = SqlDialect.FromName(dialectName);
        if (dialect is null)
        {
            errors.Add(
                $"'{PropertyName}.dialect' must be one of: {string.Join(", ", SqlDialect.All.Select(d => d.Name))}"
                + (dialectName is null ? "." : $"; got '{dialectName}'."));
        }

        foreach (var parameter in parameters)
        {
            if (parameter.Name.StartsWith("__", StringComparison.Ordinal))
            {
                errors.Add($"Parameter '{parameter.Name}': names starting with '__' are reserved for host-supplied ambient values.");
            }
        }

        var declared = parameters.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var sets = new List<SqlDataSetDefinition>();
        if (block["sets"] is not JsonArray setArray || setArray.Count == 0)
        {
            errors.Add($"'{PropertyName}.sets' must be a non-empty array.");
        }
        else if (dialect is not null)
        {
            for (var i = 0; i < setArray.Count; i++)
            {
                var where = $"{PropertyName}.sets[{i}]";
                if (setArray[i] is not JsonObject setObj)
                {
                    errors.Add($"{where} must be an object.");
                    continue;
                }

                var set = ParseSet(setObj, where, dialect, declared, sets, options, errors);
                if (set is not null)
                {
                    sets.Add(set);
                }
            }

            CheckSiblingNames(sets, errors);
        }

        if (errors.Count > 0)
        {
            throw new ReportValidationException(errors);
        }

        return new SqlDataSetsDefinition(connection!, dialect!, sets, HashOf(block));
    }

    private static SqlDataSetDefinition? ParseSet(
        JsonObject obj, string where, SqlDialect dialect, HashSet<string> declared,
        List<SqlDataSetDefinition> earlier, SqlReportOptions options, List<string> errors)
    {
        RejectConnectionMaterial(obj, where, errors);
        var before = errors.Count;

        var name = ReadString(obj, "name", where, errors);
        if (name is null || !SqlLexer.IsIdentifier(name) || name.StartsWith("__", StringComparison.Ordinal))
        {
            errors.Add($"{where}: 'name' is required and must be an identifier not starting with '__'.");
            name = null;
        }
        else if (earlier.Any(s => s.Name == name))
        {
            errors.Add($"{where}: duplicate data set name '{name}'.");
        }

        where = name is null ? where : $"{where} ('{name}')";

        var cardinalityText = ReadString(obj, "cardinality", where, errors) ?? "many";
        SqlDataSetCardinality cardinality;
        switch (cardinalityText)
        {
            case "many":
                cardinality = SqlDataSetCardinality.Many;
                break;
            case "single":
                cardinality = SqlDataSetCardinality.Single;
                break;
            default:
                errors.Add($"{where}: 'cardinality' must be 'single' or 'many'.");
                cardinality = SqlDataSetCardinality.Many;
                break;
        }

        var required = ReadBool(obj, "required", where, errors) ?? false;
        if (required && cardinality != SqlDataSetCardinality.Single)
        {
            errors.Add($"{where}: 'required' applies only to a 'single' data set.");
        }

        var sql = obj["sql"] switch
        {
            JsonValue v when v.TryGetValue<string>(out var s) => s,
            // JSON has no multi-line strings; an array of lines reads better in a definition file.
            JsonArray lines when lines.All(l => l is JsonValue lv && lv.TryGetValue<string>(out _)) =>
                string.Join('\n', lines.Select(l => l!.GetValue<string>())),
            _ => null,
        };
        PreparedSqlStatement? statement = null;
        if (sql is null)
        {
            errors.Add($"{where}: 'sql' is required: a string, or an array of lines.");
        }
        else
        {
            var sqlErrors = new List<string>();
            statement = SqlStatementGate.Prepare(sql, dialect, sqlErrors);
            errors.AddRange(sqlErrors.Select(e => $"{where}.sql: {e}"));
            if (statement is not null)
            {
                foreach (var placeholder in statement.ParameterNames)
                {
                    if (!IsAmbientName(placeholder) && !declared.Contains(placeholder))
                    {
                        errors.Add(
                            $"{where}.sql: '{{{{{placeholder}}}}}' is not a declared parameter. Declare it under "
                            + "'parameters', or use a host-supplied ambient name starting with '__'.");
                    }
                }

                if (options.RequireTenantParameterReference
                    && !statement.ParameterNames.Contains(options.TenantParameterName, StringComparer.Ordinal))
                {
                    errors.Add(
                        $"{where}.sql: must reference {{{{{options.TenantParameterName}}}}} — this host requires every "
                        + "data set to filter on the caller's tenant.");
                }
            }
        }

        var parent = ReadString(obj, "parent", where, errors);
        var parentKey = ReadString(obj, "parentKey", where, errors);
        var childKey = ReadString(obj, "childKey", where, errors);
        if (parent is null)
        {
            if (parentKey is not null || childKey is not null)
            {
                errors.Add($"{where}: 'parentKey' and 'childKey' need a 'parent'.");
            }
        }
        else
        {
            if (earlier.All(s => s.Name != parent))
            {
                errors.Add($"{where}: parent '{parent}' must be a data set declared earlier in 'sets'.");
            }

            if (parentKey is null || childKey is null)
            {
                errors.Add($"{where}: a child data set needs both 'parentKey' and 'childKey'.");
            }

            if (required)
            {
                errors.Add($"{where}: 'required' applies only to a top-level data set.");
            }
        }

        var maxRows = ReadInt(obj, "maxRows", where, errors);
        if (maxRows is not null && (maxRows <= 0 || maxRows > options.MaxRowsCeiling))
        {
            errors.Add($"{where}: 'maxRows' must be between 1 and {options.MaxRowsCeiling}.");
        }

        var tenantColumn = ReadString(obj, "tenantColumn", where, errors);

        List<SqlColumnDefinition>? columns = null;
        if (obj["columns"] is JsonArray columnArray)
        {
            columns = [];
            for (var c = 0; c < columnArray.Count; c++)
            {
                var cw = $"{where}.columns[{c}]";
                if (columnArray[c] is not JsonObject col)
                {
                    errors.Add($"{cw} must be an object.");
                    continue;
                }

                var colName = ReadString(col, "name", cw, errors);
                var colType = ReadString(col, "type", cw, errors) ?? "string";
                if (string.IsNullOrWhiteSpace(colName))
                {
                    errors.Add($"{cw}: 'name' is required.");
                    continue;
                }

                if (!ColumnTypes.Contains(colType))
                {
                    errors.Add($"{cw}: 'type' must be one of {string.Join(", ", ColumnTypes)}.");
                }

                if (columns.Any(x => x.Name == colName))
                {
                    errors.Add($"{cw}: duplicate column '{colName}'.");
                }

                columns.Add(new SqlColumnDefinition(colName, colType));
            }

            CheckDeclaredColumn(columns, childKey, "childKey", where, errors);
            CheckDeclaredColumn(columns, tenantColumn, "tenantColumn", where, errors);
        }
        else if (obj["columns"] is not null)
        {
            errors.Add($"{where}: 'columns' must be an array.");
        }

        if (parent is not null && parentKey is not null
            && earlier.FirstOrDefault(s => s.Name == parent) is { Columns: { } parentColumns } parentSet)
        {
            CheckDeclaredColumn(parentColumns, parentKey, $"parentKey (on '{parentSet.Name}')", where, errors);
        }

        if (errors.Count > before || name is null || statement is null)
        {
            return null;
        }

        return new SqlDataSetDefinition
        {
            Name = name,
            Cardinality = cardinality,
            Required = required,
            Statement = statement,
            Parent = parent,
            ParentKey = parentKey,
            ChildKey = childKey,
            MaxRows = cardinality == SqlDataSetCardinality.Single ? 1 : maxRows ?? options.DefaultMaxRows,
            TenantColumn = tenantColumn,
            Columns = columns,
        };
    }

    /// <summary>
    /// The names a set contributes to the object that holds it — itself, plus the Count and
    /// Truncated siblings of a list — must not collide with anything else there.
    /// </summary>
    private static void CheckSiblingNames(List<SqlDataSetDefinition> sets, List<string> errors)
    {
        foreach (var group in sets.GroupBy(s => s.Parent))
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var parentColumns = group.Key is null
                ? null
                : sets.FirstOrDefault(s => s.Name == group.Key)?.Columns?.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var set in group)
            {
                foreach (var emitted in EmittedNames(set))
                {
                    if (!seen.Add(emitted))
                    {
                        errors.Add($"Data set '{set.Name}': the name '{emitted}' is produced twice at the same level.");
                    }

                    if (parentColumns?.Contains(emitted) == true)
                    {
                        errors.Add($"Data set '{set.Name}': '{emitted}' collides with a column of parent '{group.Key}'.");
                    }

                    if (group.Key is null && emitted == "meta")
                    {
                        errors.Add($"Data set '{set.Name}': 'meta' is reserved for the engine's render metadata.");
                    }
                }
            }
        }
    }

    internal static IEnumerable<string> EmittedNames(SqlDataSetDefinition set)
    {
        yield return set.Name;
        if (set.Cardinality == SqlDataSetCardinality.Many)
        {
            yield return set.Name + "Count";
            yield return set.Name + "Truncated";
        }
    }

    private static void CheckDeclaredColumn(
        IReadOnlyList<SqlColumnDefinition> columns, string? column, string what, string where, List<string> errors)
    {
        if (column is not null && columns.All(c => c.Name != column))
        {
            errors.Add($"{where}: {what} '{column}' is not among the declared columns.");
        }
    }

    private static void RejectConnectionMaterial(JsonObject obj, string where, List<string> errors)
    {
        foreach (var (key, _) in obj)
        {
            if (ConnectionMaterialKeys.Contains(key))
            {
                errors.Add(
                    $"{where}: '{key}' is not allowed. A definition names a logical connection in "
                    + $"'{PropertyName}.connection'; connection details, hosts and credentials belong to the host's "
                    + "configuration and are never read from a definition.");
            }
        }
    }

    private static string? ReadString(JsonObject obj, string key, string where, List<string> errors)
    {
        var node = obj[key];
        if (node is null)
        {
            return null;
        }

        if (node is JsonValue v && v.TryGetValue<string>(out var s))
        {
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }

        errors.Add($"{where}: '{key}' must be a string.");
        return null;
    }

    private static bool? ReadBool(JsonObject obj, string key, string where, List<string> errors)
    {
        var node = obj[key];
        if (node is null)
        {
            return null;
        }

        if (node is JsonValue v && v.TryGetValue<bool>(out var b))
        {
            return b;
        }

        errors.Add($"{where}: '{key}' must be true or false.");
        return null;
    }

    private static int? ReadInt(JsonObject obj, string key, string where, List<string> errors)
    {
        var node = obj[key];
        if (node is null)
        {
            return null;
        }

        if (node is JsonValue v && v.TryGetValue<int>(out var i))
        {
            return i;
        }

        if (node is JsonValue d && d.TryGetValue<double>(out var dbl) && dbl == Math.Floor(dbl) && dbl is >= int.MinValue and <= int.MaxValue)
        {
            return (int)dbl;
        }

        errors.Add($"{where}: '{key}' must be a whole number.");
        return null;
    }

    private static string HashOf(JsonObject block)
    {
        var json = block.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..16];
    }
}
