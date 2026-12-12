using Microsoft.Data.Sqlite;
using PlatenReports.AspNetCore;
using PlatenReports.Definitions;
using PlatenReports.Sql;

namespace PlatenReports.Samples.Sqlite;

/// <summary>The whole host, in one place, so the smoke test composes exactly what Program runs.</summary>
public static class SampleApp
{
    /// <summary>Wires Platen Reports to a SQLite file.</summary>
    /// <param name="builder">The web application builder.</param>
    public static void Configure(WebApplicationBuilder builder)
    {
        var databasePath = builder.Configuration["Sample:DatabasePath"]
            ?? Path.Combine(builder.Environment.ContentRootPath, "sample.db");
        var reportsPath = Path.Combine(AppContext.BaseDirectory, "Reports");
        var services = builder.Services;

        services.AddSingleton(new SampleDatabase(databasePath));

        services
            .AddPlatenReports()           // the engine
            .AddNCalcReportConditions()   // visibleIf
            .AddAllowAllReportAuthorizer(); // a sample: no authorization. Never in production.

        // Definitions are JSON files. The ones with a dataSets block are served from SQL.
        services.AddSingleton<IReportDefinitionSource>(new DirectoryDefinitionSource(reportsPath));

        // The reporting connection opens the file READ-ONLY. That is this sample's read-only
        // principal — SQLite has no users — and the canary below proves it at startup.
        services.AddSqlReportDataProviders(
        [
            new SqlReportConnection("reporting", SqlDialect.Sqlite,
                () => new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly"),
                SqlDateTimeHandling.Utc),
        ]);
        services.AddSingleton<ISqlAmbientParameterSource, DemoTenant>();

        // The ports the engine cannot invent. A real host has a PDF renderer and a database-backed
        // overlay store; the sample keeps both in memory and renders HTML.
        services.AddSingleton<IReportRenderer, SampleHtmlRenderer>();
        services.AddSingleton<IReportOverlayStore, InMemoryOverlayStore>();
        services.AddSingleton<IReportAssetProvider, NoAssets>();
    }

    /// <summary>Seeds the database, proves the reporting connection is read-only, maps the endpoints.</summary>
    /// <param name="app">The built application.</param>
    /// <returns>A task that completes when the app is ready to run.</returns>
    public static async Task InitializeAsync(WebApplication app)
    {
        app.Services.GetRequiredService<SampleDatabase>().EnsureCreated();

        // Refuse to start if the reporting connection can write.
        await SqlReadOnlyCanary.EnsureReadOnlyAsync(app.Services.GetRequiredService<SqlReportConnections>());

        app.MapGet("/", () => Results.Content(
            """
            <h1>Platen Reports — SQLite sample</h1>
            <ul>
              <li><a href="/api/v1/reports">Catalogue</a></li>
              <li><a href="/api/v1/reports/work-orders/render">All work orders</a>
                  (<a href="/api/v1/reports/work-orders/render?status=Open">open only</a>)</li>
              <li><a href="/api/v1/reports/work-order-print/render?workOrderId=11111111-0000-0000-0000-000000000001">Work order WO-1001</a></li>
              <li><a href="/api/v1/reports/work-order-print/fields">Field tree of the work order print</a></li>
            </ul>
            """, "text/html"));
        app.MapReportEndpoints();
    }
}

/// <summary>
/// Stands in for "the signed-in user's tenant". A real host reads it from the request, through
/// IHttpContextAccessor; never from a query-string parameter the caller controls.
/// </summary>
internal sealed class DemoTenant : ISqlAmbientParameterSource
{
    public static readonly Guid TenantId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    public IReadOnlyDictionary<string, object?> GetAmbientParameters() =>
        new Dictionary<string, object?> { ["__tenantId"] = TenantId };
}
