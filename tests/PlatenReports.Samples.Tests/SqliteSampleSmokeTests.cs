using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using PlatenReports.Samples.Sqlite;
using Xunit;

namespace PlatenReports.Samples.Tests;

/// <summary>
/// Runs the SQLite sample exactly as Program.cs composes it, over a TestServer: Platen Reports
/// working end to end with no AssetWorld behind it.
/// </summary>
public sealed class SqliteSampleSmokeTests : IAsyncLifetime
{
    private const string Prefix = "/api/v1/reports";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"platen-sample-{Guid.NewGuid():N}");
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = _directory });
        builder.WebHost.UseTestServer();
        SampleApp.Configure(builder);
        _app = builder.Build();
        await SampleApp.InitializeAsync(_app);
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task Lists_both_sql_backed_reports()
    {
        var catalogue = await _client.GetStringAsync(Prefix);

        catalogue.Should().Contain("\"work-order-print\"").And.Contain("\"work-orders\"");
    }

    [Fact]
    public async Task Renders_a_work_order_with_its_lines_from_sql()
    {
        var html = await _client.GetStringAsync($"{Prefix}/work-order-print/render?workOrderId=11111111-0000-0000-0000-000000000001");

        html.Should().Contain("WO-1001").And.Contain("Rotterdam plant")
            .And.Contain("Mechanical seal kit").And.Contain("170.00")
            .And.NotContain("Only the first");
    }

    [Fact]
    public async Task Renders_repeatedly_over_the_read_only_connection()
    {
        for (var i = 0; i < 3; i++)
        {
            (await _client.GetAsync($"{Prefix}/work-orders/render")).StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Optional_filter_narrows_the_list_and_the_other_tenant_never_appears()
    {
        var all = await _client.GetStringAsync($"{Prefix}/work-orders/render");
        var open = await _client.GetStringAsync($"{Prefix}/work-orders/render?status=Open");

        all.Should().Contain("Work orders (3)").And.Contain("WO-1002").And.NotContain("WO-9001");
        open.Should().Contain("Work orders (2)").And.NotContain("WO-1002");
    }

    [Fact]
    public async Task Another_tenants_work_order_is_not_found()
    {
        var response = await _client.GetAsync($"{Prefix}/work-order-print/render?workOrderId=22222222-0000-0000-0000-000000000001");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Describes_fields_from_the_declared_columns()
    {
        var fields = await _client.GetStringAsync($"{Prefix}/work-order-print/fields");

        fields.Should().Contain("\"linesTruncated\"").And.Contain("\"unitPrice\"");
    }
}
