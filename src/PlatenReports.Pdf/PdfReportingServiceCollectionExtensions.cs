using Microsoft.Extensions.DependencyInjection.Extensions;
using PlatenReports;
using PlatenReports.Pdf;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers the Platen PDF renderer with a host's service collection.</summary>
/// <remarks>
/// Declared in <c>Microsoft.Extensions.DependencyInjection</c> so it surfaces in <c>Program.cs</c>
/// without a further <c>using</c>, like the other Platen <c>Add*</c> extensions.
/// </remarks>
public static class PdfReportingServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PdfReportRenderer"/> as the singleton <see cref="IReportRenderer"/>.
    /// </summary>
    /// <remarks>
    /// Uses <c>TryAdd</c>: a host that registered its own renderer keeps it. The renderer needs an
    /// <see cref="IReportConditionEvaluator"/> — add <c>AddNCalcReportConditions()</c> or your own.
    /// </remarks>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddPlatenReportsPdf(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IReportRenderer, PdfReportRenderer>();
        return services;
    }
}
