using PlatenReports.Samples.Sqlite;

var builder = WebApplication.CreateBuilder(args);
SampleApp.Configure(builder);
var app = builder.Build();
await SampleApp.InitializeAsync(app);
app.Run();
