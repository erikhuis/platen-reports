# Platen Reports

JSON-defined, SQL-driven PDF reporting for .NET, with a graphical designer.

Named for the platen — the plate in a press that pushes paper against the type.

> **Status: 0.x, pre-release.** Nothing here is stable yet. Minor versions may
> break. See [docs/versioning.md](docs/versioning.md).

## What it is

A report is a **JSON definition**: a tree of containers, rows, columns, tables
and fields, bound to data. The engine loads a definition, pulls its data through
a provider, and renders a PDF. The designer is a React component that edits
those definitions visually.

Data reaches the engine through one port — `IReportDataProvider.LoadAsync`,
returning a nested `Dictionary<string, object?>`. The engine itself touches no
database, no ORM, and no SQL. Whatever can fill that dictionary can drive a
report.

| Package | Registry | What | Status |
|---|---|---|---|
| `PlatenReports.Abstractions` | NuGet | The definition model and the ports a host implements. **No dependencies.** | shipped |
| `PlatenReports.Core` | NuGet | The engine: parser, overlay merger, path binder, template renderer, definition sources, reporting service | shipped |
| `PlatenReports.NCalc` | NuGet | `visibleIf` condition evaluation | shipped |
| `PlatenReports.AspNetCore` | NuGet | Endpoint mapping, DI, and the authorization port | shipped |
| `PlatenReports.Sql` | NuGet | SQL data provider: a definition's own `SELECT`s over ADO.NET. PostgreSQL and SQLite | shipped |
| `PlatenReports.Pdf` | NuGet | PDF layout + output (PDFsharp 6.2.4, MIT, pinned) | renderer complete; golden-file parity with the QuestPDF incumbent in progress |
| `@platen-reports/model` | npm | Document model, overlay algebra and wire contracts. **No framework, no dependencies.** | shipped |
| `@platen-reports/designer` | npm | React report designer | shipped |

Packages marked *placeholder* reserve the name and publish a stub; they do not do
anything yet. The engine is being extracted in phases and this table tracks it.

**Why `Abstractions` is separate:** a host implements `IReportDataProvider`. If that
interface lived in `Core`, declaring a provider would drag in Scriban and everything
else the engine happens to use. It is also what makes "the contract layer is
licence-clean" a checkable property rather than a claim — there is nothing in it to
audit.

All packages in this repository share one version and are released in lockstep.
**Equal versions are conformant** — pin both sides to the same number.

## Wiring it into a host

`PlatenReports.AspNetCore` maps the whole reporting surface as minimal APIs — catalogue,
definitions, field trees, overlay CRUD, render and preview — under a prefix you choose.

The `Add*` methods are declared in `Microsoft.Extensions.DependencyInjection`, so they surface in
`Program.cs` without importing a Platen namespace.

```csharp
builder.Services
    .AddPlatenReports()                 // the engine
    .AddNCalcReportConditions()         // optional: visibleIf support
    .AddPlatenReportsPdf();             // optional: the PDF renderer (PlatenReports.Pdf)

// The ports the engine cannot invent. Yours:
builder.Services.AddSingleton<IReportDefinitionSource>(/* … */);
builder.Services.AddSingleton<IReportDataProviderRegistry>(/* … */);
builder.Services.AddSingleton<IReportRenderer>(/* … */);    // unless AddPlatenReportsPdf() above
builder.Services.AddSingleton<IReportOverlayStore>(/* … */);
builder.Services.AddSingleton<IReportAssetProvider>(/* … */);
builder.Services.AddSingleton<IReportAuthorizer, MyReportAuthorizer>();

app.MapReportEndpoints();               // defaults to /api/v1/reports
```

`MapReportEndpoints` returns the route group, so your own conventions layer on top:

```csharp
app.MapReportEndpoints("/reports")
   .RequireAuthorization()
   .RequireRateLimiting("reports");
```

### Mounting the designer

`@platen-reports/designer` is React and ships `'use client'`, so it drops into a Next.js app
directly. Everything host-specific arrives through one provider:

```tsx
<ReportDesignerProvider
  t={translate}                 // any scoped translator; DESIGNER_MESSAGES ships the wording
  locale={locale}
  canEdit={mayManageDefinitions}
  api={reportsApiClient}        // your binding of ReportsApiClient
  definitionDirectory="reports/definitions"   // optional: shown in the export dialog
  onBack={() => router.back()}
>
  <DesignerShell reportKey={key} data={loaded} onSaved={reload} />
</ReportDesignerProvider>
```

React, MUI and emotion are peer dependencies — the designer never brings its own copy. It renders
against an unmodified `createTheme()` and ships no stylesheet.

With no i18n library of your own, `createDesignerTranslate(locale)` returns a translator over the
bundle for that locale.

Definitions you ship with your build are authored in the designer and saved by **Export**: you
commit the JSON. If your host also stores definitions itself, for reports its users create at
runtime, pass `onSaveDefinition` and the designer shows a Save button that hands you the JSON to
persist. `authoringModes={['definition']}` opens such a report straight in definition mode and
hides the overlay (customize) mode, which has no point on a report the user owns outright:

```tsx
<DesignerShell
  reportKey={key}
  data={loaded}
  onSaved={reload}
  onSaveDefinition={(json) => api.saveMyDefinition(key, json)}
  authoringModes={['definition']}
/>
```

Your `IReportDefinitionSource` then serves those stored definitions alongside the shipped ones
(see `CompositeDefinitionSource`).

### Authorization is yours

There is **no default `IReportAuthorizer`**, and that is deliberate: a permissive default would
open every reporting endpoint in any host that forgot to register one. With none registered the
endpoints fail closed — resolution throws and nothing is served.

Every endpoint asks before doing any work and answers a plain `403` when refused. It never
issues a redirect, so a browser-facing host does not get a login page where it expected an API
answer.

`CanRenderAsync` is asked per report and receives the permission the definition declares, because
a definition may name a permission covering the *data* it prints rather than the act of printing.
Note that an unknown report key also arrives with a `null` permission — allowing lets the endpoint
answer `404`, denying hides whether the report exists. Both are reasonable; pick on purpose.

For samples and local development, `AddAllowAllReportAuthorizer()` opens everything and logs a
warning at startup saying so.

### Reports straight from SQL

`PlatenReports.Sql` lets a definition carry its own queries in a `dataSets` block, so a report
needs no hand-written provider and no ORM. PostgreSQL and SQLite today; the package references no
driver, so the host brings its own Npgsql or Microsoft.Data.Sqlite.

```csharp
builder.Services.AddSqlReportDataProviders(
[
    new SqlReportConnection("reporting", SqlDialect.Postgres,
        () => new NpgsqlConnection(builder.Configuration.GetConnectionString("ReportingReadOnly"))),
]);

// After Build(): refuse to start if the reporting connection can write.
await SqlReadOnlyCanary.EnsureReadOnlyAsync(app.Services.GetRequiredService<SqlReportConnections>());
```

> **`{{name}}` inside `sql` is a bound parameter, not Scriban.** Only a bare parameter name is
> allowed between the braces; filters, expressions and dotted paths are validation errors.

[`samples/PlatenReports.Samples.Sqlite`](samples/PlatenReports.Samples.Sqlite) is a runnable host that
does exactly this over a SQLite file: `dotnet run --project samples/PlatenReports.Samples.Sqlite`.

Read [docs/sql-provider.md](docs/sql-provider.md) before deploying it: the security model depends on a
read-only database principal that only the host can provide.

## Non-goals

These are out of scope by decision, not by omission. Scope creep into a general
reporting product is this project's top risk, and the list exists so that
"couldn't we also…" has a standing answer.

- **No charts.** No bar, line, or pie rendering. Reports are documents.
- **No banded reports.** No report/group/detail band model — the layout is a
  container tree, not a banded canvas, and the two do not merge cleanly.
- **No scheduler.** Nothing here runs reports on a timer, queues them, or mails
  them. That is the host's job, and every host already has one.
- **No free-positioning canvas.** The designer edits a flow layout. Absolute
  x/y placement is not coming; it makes definitions unmaintainable across page
  sizes and locales.
- **No joins in definitions.** A definition names a query; it does not compose
  one. Relational work belongs in SQL, authored in files, reviewed like code.

A feature request that needs one of these is not a small change to Platen
Reports — it is a different product.

## PDF output

`PlatenReports.Pdf` lays reports out with its own engine and writes them through
**PDFsharp 6.2.4**, pinned exactly: it is the last MIT-licensed release (PDFsharp moved to
AGPL-3.0 from 6.5.0). Reports are set in **Lato** (SIL OFL 1.1), embedded in the package, so
a host needs no fonts installed — the usual state of a Linux container.

The renderer never fails a print for content reasons: a bad template prints a placeholder, a
failing `visibleIf` hides its element, an unreadable image draws nothing, and content taller
than a page is clipped with a logged warning.

Because an unreadable image is dropped rather than reported, a host that takes image uploads
should check them when they arrive: `PdfImageSupport.CanDecode(bytes)` answers with the
renderer's own decoder (CMYK JPEGs and 16-bit PNGs, for instance, are refused).

**Not AOT-compatible.** `PlatenReports.Core`'s `ReportDataTreeBuilder` and
`ReportFieldDescriber` are reflection-based, so the packages do not claim
`IsAotCompatible`. Trimmed or Native AOT hosts are not supported.

## Licence

Apache-2.0. See [LICENSE](LICENSE), [NOTICE](NOTICE), and
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Extracted from the Uptimiq CMMS codebase and relicensed by the copyright
holder.

## Documentation

- [Versioning policy](docs/versioning.md) — lockstep releases, the 0.x window
- [`schemaVersion` policy](docs/schema-version.md) — format compatibility, the
  three version axes, conformance rules
- [SQL data provider](docs/sql-provider.md) — the `dataSets` format, dialects, the
  security model and deployment checklist
