using Microsoft.Extensions.DependencyInjection.Extensions;
using PlatenReports;
using PlatenReports.Sql;

// Declared in the DI namespace, like the other Add* extensions, so they surface in Program.cs
// without importing a Platen namespace.
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers SQL-backed report data providers.</summary>
public static class SqlReportsServiceCollectionExtensions
{
    /// <summary>
    /// Serves every definition with a <c>dataSets</c> block from SQL, over the logical
    /// connections given here.
    /// </summary>
    /// <remarks>
    /// <para>Registers <see cref="IReportDataProviderRegistry"/> as a
    /// <see cref="SqlReportDataProviderRegistry"/> (with <c>TryAdd</c>, so a registry the host
    /// registered first wins), which also serves every <see cref="IReportDataProvider"/> the host
    /// registered by hand. Register an <see cref="ISqlAmbientParameterSource"/> if any definition
    /// uses <c>__</c> parameters or <c>tenantColumn</c>.</para>
    /// <para>Call <see cref="SqlReadOnlyCanary.EnsureReadOnlyAsync"/> at startup — see the README.</para>
    /// </remarks>
    /// <param name="services">The service collection.</param>
    /// <param name="connections">The logical connections definitions may name.</param>
    /// <param name="options">Limits and policies; defaults when omitted.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddSqlReportDataProviders(
        this IServiceCollection services, IEnumerable<SqlReportConnection> connections, SqlReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(connections);
        var resolved = options ?? SqlReportOptions.Default;
        resolved.Validate();

        services.TryAddSingleton(new SqlReportConnections(connections));
        services.TryAddSingleton(resolved);
        services.TryAddSingleton(sp => new SqlReportDataProviderFactory(
            sp.GetRequiredService<SqlReportConnections>(),
            sp.GetRequiredService<SqlReportOptions>(),
            sp.GetService<ISqlAmbientParameterSource>()));
        services.TryAddSingleton<IReportDataProviderRegistry>(sp => new SqlReportDataProviderRegistry(
            sp.GetRequiredService<IReportDefinitionSource>(),
            sp.GetRequiredService<SqlReportDataProviderFactory>(),
            sp.GetServices<IReportDataProvider>()));
        return services;
    }
}
