# SQLite sample host

Platen Reports on its own: two report definitions whose data comes from their own SQL, run against a
SQLite file. No AssetWorld, no ORM, no hand-written data provider.

```bash
dotnet run --project samples/PlatenReports.Samples.Sqlite
# open http://localhost:5000 (or the URL it prints)
```

The first run creates `sample.db` beside the project with a few work orders for two tenants.
Delete it to start over.

## What to look at

| File | Shows |
|---|---|
| `Reports/work-order-print.json` | A `single` parent with nested `lines`, `tenantColumn` checks, declared `columns[]`, a `visibleIf` on `linesTruncated` |
| `Reports/work-orders.json` | A list with an optional filter: `({{status}} IS NULL OR wo.Status = {{status}})` |
| `SampleApp.cs` | The whole wiring: `AddPlatenReports`, `AddSqlReportDataProviders`, the read-only connection and the startup canary |
| `DemoTenant` (in `SampleApp.cs`) | An `ISqlAmbientParameterSource` supplying `{{__tenantId}}`. The other tenant's work order answers 404 |
| `SampleHtmlRenderer.cs` | A minimal HTML renderer, so the sample runs before `PlatenReports.Pdf` ships |

The reporting connection opens the database with `Mode=ReadOnly`. That is this sample's read-only
principal, since SQLite has no users. `SqlReadOnlyCanary.EnsureReadOnlyAsync` proves it at startup. Point it
at a writable connection and the app refuses to start.

Authorization is wide open (`AddAllowAllReportAuthorizer`). That is fine for a sample and never for production.
