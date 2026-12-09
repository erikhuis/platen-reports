using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using PlatenReports.Definitions;
using Xunit;

namespace PlatenReports.Sql.Tests;

public sealed class ServiceCollectionTests : IDisposable
{
    private readonly Microsoft.Data.Sqlite.SqliteConnection _keeper = TestData.CreateSqlite();

    public void Dispose() => _keeper.Dispose();

    [Fact]
    public async Task Registers_a_registry_that_serves_sql_definitions_and_hand_written_providers()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IReportDefinitionSource>(
            new InMemoryDefinitionSource(TestData.WithDataSets(Corpus.WorkOrderPrint("sqlite")).Document.ToJsonString()));
        services.AddSingleton<ISqlAmbientParameterSource>(FixedAmbient.Tenant(TestData.TenantA));
        services.AddSingleton<IReportDataProvider>(new HandWritten());
        services.AddSqlReportDataProviders([TestData.SqliteConnectionFor(_keeper)]);
        using var sp = services.BuildServiceProvider();

        var registry = sp.GetRequiredService<IReportDataProviderRegistry>();

        registry.Get("hand-written").Should().BeOfType<HandWritten>();
        var data = await registry.Get("wo-print-sql")!.LoadAsync(
            TestData.Params(("workOrderId", TestData.Order1.ToString())), default);
        data.Root.Should().ContainKey("workOrder");
        registry.All().Select(p => p.Key).Should().BeEquivalentTo("hand-written", "wo-print-sql");
    }

    [Fact]
    public void Two_sql_definitions_cannot_share_a_data_source()
    {
        var a = TestData.WithDataSets(Corpus.WorkOrderPrint("sqlite")).Document;
        var b = a.DeepClone().AsObject();
        b["key"] = "other-report";
        var source = new InMemoryDefinitionSource(a.ToJsonString(), b.ToJsonString());
        var factory = new SqlReportDataProviderFactory(new SqlReportConnections([TestData.SqliteConnectionFor(_keeper)]));

        var act = () => new SqlReportDataProviderRegistry(source, factory).Get("wo-print-sql");

        act.Should().Throw<InvalidOperationException>().WithMessage("*dataSource of its own*");
    }

    [Fact]
    public void An_unknown_connection_name_fails_when_the_provider_is_built()
    {
        var factory = new SqlReportDataProviderFactory(new SqlReportConnections([TestData.SqliteConnectionFor(_keeper, "other")]));

        var act = () => factory.Create(TestData.WithDataSets(Corpus.WorkOrderPrint("sqlite")));

        act.Should().Throw<PlatenReports.Model.ReportValidationException>().WithMessage("*'reporting'*does not configure*");
    }

    private sealed class HandWritten : IReportDataProvider
    {
        public string Key => "hand-written";
        public IReadOnlyList<PlatenReports.Model.ReportParameterDefinition> Parameters => [];
        public ReportFieldNode DescribeFields() => ReportFieldNode.Object("root");
        public Task<ReportDataContext> LoadAsync(ReportParameters parameters, CancellationToken ct) =>
            Task.FromResult(ReportDataContext.Empty);
    }
}
