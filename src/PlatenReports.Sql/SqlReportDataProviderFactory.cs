using System.Collections.Concurrent;
using PlatenReports.Model;

namespace PlatenReports.Sql;

/// <summary>Builds a <see cref="SqlReportDataProvider"/> from a report definition that carries <c>dataSets</c>.</summary>
/// <remarks>
/// <para><b>Feed it published definitions only.</b> The SQL a provider runs comes from the
/// definition it was built from. The reporting service already resolves providers by the
/// <em>published</em> definition's <c>dataSource</c> — customisation overlays and preview drafts
/// never reach this factory, so a customer administrator cannot change a query.</para>
/// <para>Providers are cached per <c>(key, version, dataSets hash)</c>, so the field-tree probe
/// runs once per definition version, not once per request.</para>
/// </remarks>
public sealed class SqlReportDataProviderFactory
{
    private const int CacheLimit = 1000;

    private readonly SqlReportConnections _connections;
    private readonly SqlReportOptions _options;
    private readonly ISqlAmbientParameterSource? _ambient;
    private readonly ConcurrentDictionary<string, SqlReportDataProvider> _cache = new(StringComparer.Ordinal);

    /// <summary>Creates the factory.</summary>
    /// <param name="connections">The connection allowlist.</param>
    /// <param name="options">Host limits and policies; validated here.</param>
    /// <param name="ambient">Host-supplied <c>__</c> parameters, if any.</param>
    public SqlReportDataProviderFactory(
        SqlReportConnections connections, SqlReportOptions? options = null, ISqlAmbientParameterSource? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(connections);
        _connections = connections;
        _options = options ?? SqlReportOptions.Default;
        _options.Validate();
        _ambient = ambient;
    }

    /// <summary>Whether a definition is SQL-backed.</summary>
    /// <param name="definition">The definition.</param>
    /// <returns><see langword="true"/> when it carries a <c>dataSets</c> block.</returns>
    public static bool IsSqlDefinition(ReportDefinition definition) =>
        SqlDataSetsParser.HasDataSets(definition.Document);

    /// <summary>Builds (or returns the cached) provider for a definition.</summary>
    /// <param name="definition">A published definition with a <c>dataSets</c> block.</param>
    /// <returns>The provider; its <see cref="IReportDataProvider.Key"/> is the definition's <c>dataSource</c>.</returns>
    /// <exception cref="ReportValidationException">The definition or its <c>dataSets</c> is invalid, or names an unknown connection.</exception>
    public SqlReportDataProvider Create(ReportDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!IsSqlDefinition(definition))
        {
            throw new ReportValidationException($"Report '{definition.Key}' has no '{SqlDataSetsParser.PropertyName}' block.");
        }

        var parameters = ReportDefinitionParser.Parse(definition.Document).Parameters;
        var dataSets = SqlDataSetsParser.Parse(definition.Document, parameters, _options);
        var cacheKey = $"{definition.Key}\n{definition.Version}\n{dataSets.Hash}";
        if (_cache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var connection = _connections.Get(dataSets.Connection)
            ?? throw new ReportValidationException(
                $"Report '{definition.Key}' names connection '{dataSets.Connection}', which this host does not configure.");
        if (connection.Dialect != dataSets.Dialect)
        {
            throw new ReportValidationException(
                $"Report '{definition.Key}' declares dialect '{dataSets.Dialect.Name}', but connection "
                + $"'{connection.Name}' is configured as '{connection.Dialect.Name}'.");
        }

        var provider = new SqlReportDataProvider(definition.DataSource, parameters, dataSets, connection, _options, _ambient);
        if (_cache.Count >= CacheLimit)
        {
            _cache.Clear();
        }

        return _cache.GetOrAdd(cacheKey, provider);
    }
}

/// <summary>
/// An <see cref="IReportDataProviderRegistry"/> that serves SQL-backed definitions from a
/// definition source, alongside any hand-written providers.
/// </summary>
/// <remarks>
/// Hand-written providers win on a key clash, so adding <c>dataSets</c> to a definition can
/// never silently replace a provider a host already relies on. Definitions are re-listed on
/// each lookup, so a source whose definitions change at runtime is picked up; the providers
/// themselves are cached by the factory.
/// </remarks>
public sealed class SqlReportDataProviderRegistry : IReportDataProviderRegistry
{
    private readonly IReportDefinitionSource _definitions;
    private readonly SqlReportDataProviderFactory _factory;
    private readonly ReportDataProviderRegistry _others;

    /// <summary>Creates the registry.</summary>
    /// <param name="definitions">Where the published definitions live.</param>
    /// <param name="factory">Builds the SQL providers.</param>
    /// <param name="others">Hand-written providers to serve too.</param>
    public SqlReportDataProviderRegistry(
        IReportDefinitionSource definitions, SqlReportDataProviderFactory factory, IEnumerable<IReportDataProvider>? others = null)
    {
        _definitions = definitions;
        _factory = factory;
        _others = new ReportDataProviderRegistry(others ?? []);
    }

    /// <inheritdoc />
    public IReportDataProvider? Get(string key)
    {
        if (_others.Get(key) is { } other)
        {
            return other;
        }

        var matches = _definitions.ListReports()
            .Where(d => SqlReportDataProviderFactory.IsSqlDefinition(d)
                && string.Equals(d.DataSource, key, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return matches.Count switch
        {
            0 => null,
            1 => _factory.Create(matches[0]),
            // The SQL lives in the definition, so two definitions sharing a dataSource would
            // each render with whichever one's SQL won. Refuse instead of guessing.
            _ => throw new InvalidOperationException(
                $"Reports {string.Join(", ", matches.Select(d => $"'{d.Key}'"))} carry dataSets under the same "
                + $"dataSource '{key}'. A SQL-backed report needs a dataSource of its own."),
        };
    }

    /// <inheritdoc />
    public IReadOnlyList<IReportDataProvider> All()
    {
        var all = _others.All().ToList();
        var keys = all.Select(p => p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var key in _definitions.ListReports()
                     .Where(SqlReportDataProviderFactory.IsSqlDefinition)
                     .Select(d => d.DataSource)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (keys.Add(key) && Get(key) is { } provider)
            {
                all.Add(provider);
            }
        }

        return all;
    }
}
