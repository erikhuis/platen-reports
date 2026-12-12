# SQL data provider (`PlatenReports.Sql`)

A report definition can carry its own queries. `PlatenReports.Sql` runs them over plain ADO.NET —
no EF model, no ORM — and hands the engine the same nested dictionary any other provider would.
The provider interface gained no members to make this work: a `SqlReportDataProvider` is built
*per definition* and answers `Key`, `Parameters` and `DescribeFields()` from it.

Dialects in this release: **`postgres`** (Npgsql) and **`sqlite`** (Microsoft.Data.Sqlite). SQL
Server, MySQL and Oracle are planned; the statement gate already knows their lexical forms
(`[…]`, backticks) and denied functions.

## The `dataSets` block

```json
{
  "schemaVersion": 1, "key": "work-order-print", "version": "1.0.0",
  "title": "Work order", "dataSource": "work-order-print",
  "parameters": [ { "name": "workOrderId", "type": "guid", "required": true } ],
  "dataSets": {
    "connection": "reporting", "dialect": "postgres",
    "sets": [
      { "name": "workOrder", "cardinality": "single", "required": true, "tenantColumn": "tenantId",
        "sql": [
          "SELECT wo.\"Id\" AS \"id\", wo.\"TenantId\" AS \"tenantId\", wo.\"Number\" AS \"number\"",
          "FROM \"WorkOrders\" wo",
          "WHERE wo.\"Id\" = {{workOrderId}} AND wo.\"TenantId\" = {{__tenantId}}"
        ],
        "columns": [ { "name": "id", "type": "guid" }, { "name": "tenantId", "type": "guid" },
                     { "name": "number", "type": "string" } ] },
      { "name": "lines", "parent": "workOrder", "parentKey": "id", "childKey": "workOrderId",
        "maxRows": 2000, "tenantColumn": "tenantId",
        "sql": "SELECT l.\"WorkOrderId\" AS \"workOrderId\", l.\"TenantId\" AS \"tenantId\", l.\"Description\" AS \"description\" FROM \"WorkOrderLines\" l WHERE l.\"WorkOrderId\" = {{workOrderId}} AND l.\"TenantId\" = {{__tenantId}}" }
    ]
  },
  "body": [ … ]
}
```

| Property | Meaning |
|---|---|
| `connection` | A **logical** connection name the host configured. Never a connection string. |
| `dialect` | `postgres` or `sqlite`. Checked against the configured connection *and* the live `DbConnection`. |
| `sets[].name` | Key the rows appear under. An identifier, not starting with `__`. |
| `sets[].cardinality` | `many` (default): a list. `single`: one object or `null`; more than one row fails the render. |
| `sets[].required` | `single` top-level sets only: no row means *not found* (`KeyNotFoundException`, a 404 at the endpoint). |
| `sets[].sql` | One `SELECT`/`WITH`/`VALUES` statement. A string, or an array of lines. |
| `sets[].parent`, `parentKey`, `childKey` | Nest this set's rows under each row of an earlier set whose `parentKey` column equals this row's `childKey` column. |
| `sets[].maxRows` | Row cap for the **whole** set, across all parents. Defaults to `SqlReportOptions.DefaultMaxRows` (1000); at most `MaxRowsCeiling` (10 000). |
| `sets[].tenantColumn` | Every returned row must carry the caller's tenant in this column, or the render fails. |
| `sets[].columns[]` | Optional but recommended: `{ name, type }` with `type` one of `string`, `number`, `date`, `bool`, `guid`. |

`dataSets` is an additive property, so it does not bump `schemaVersion` (see
[schema-version.md](schema-version.md)). An engine without `PlatenReports.Sql` still loads the
definition and then fails as it would for any unregistered `dataSource`.

### `{{name}}` in SQL is a bound parameter — **not Scriban**

Everywhere else in a definition `{{ … }}` is a Scriban template expression. **Inside `sql` it is
not.** It is a portable placeholder for exactly one parameter, which the statement gate rewrites to
the dialect's native token (`@p_workOrderId`) and binds as a real `DbParameter`. The value is never
spliced into the text.

- Only a bare identifier is allowed: `{{workOrderId}}` or `{{ workOrderId }}`.
  `{{ workOrderId | upcase }}`, `{{ a.b }}` and `{{ 1 + 1 }}` are validation errors.
- A placeholder inside a string literal, quoted identifier or comment is a validation error — it
  would reach the database unbound. Write `col LIKE '%' || {{term}} || '%'`, not `'%{{term}}%'`.
- Every placeholder must be a declared `parameters[]` entry, or an ambient `__` name.
- Optional filters use `({{p}} IS NULL OR col = {{p}})`. A missing optional parameter binds a typed
  `NULL`, so PostgreSQL can resolve the parameter's type.

### Output shape

A `single` set is a `Dictionary<string, object?>` (or `null`). A `many` set is a `List<object?>` of
them — the exact shape the table binder requires — with two siblings mirroring the
`filters.totalCount` / `filters.truncated` precedent:

- `<name>Count` — rows in the list (after the cap; for a child set, rows under *that* parent).
- `<name>Truncated` — `true` when the set hit `maxRows`. A footer can say so with
  `visibleIf: "linesTruncated"` — no engine change needed.

Column names are the SQL aliases, verbatim. Quote them in PostgreSQL (`AS "createdAt"`), which
otherwise folds them to lower case.

**One command per set, never per parent row.** Children are matched to parents in memory. A child
row with no matching parent (an *orphan*) is dropped.

Values are normalised so two databases describing the same data produce the same tree: all integer
widths become `long`; a declared `number` becomes `decimal`; a declared `guid`/`bool`/`date` stored as
text or an integer (all SQLite has) is parsed to the real type; a PostgreSQL `date`, or a declared
`date` stored as `yyyy-MM-dd`, becomes a `DateOnly` and is never shifted into a time zone. Strings
over `MaxCellChars` and binaries over `MaxCellBytes` are cut. The PostgreSQL suite asserts that the
same report written for PostgreSQL and SQLite yields an **identical** tree.

### Timestamps: set `dateTimeHandling` deliberately

Drivers mostly return `DateTimeKind.Unspecified` (SQLite, PostgreSQL `timestamp`, SQL Server
`datetime2`). The engine only converts **UTC** values into the report's time zone, so an
unnormalised value would print as UTC while labelled local time — a plausible, silent wrong timestamp
on a printed document. Each `SqlReportConnection` therefore says how to read its values:

| `SqlDateTimeHandling` | The database stores… | Printed as |
|---|---|---|
| `Utc` (default) | UTC | converted to the report's zone |
| `Local` | the *application server's* local time | converted to UTC, then to the report's zone |
| `Unspecified` | wall-clock time, no zone | exactly as stored |

### Field discovery

`DescribeFields()` uses declared `columns[]` and needs no database — which keeps the designer's
autocomplete fast and the path-honesty checks working offline. A set without `columns[]` is probed
once with `CommandBehavior.SchemaOnly` (all parameters `NULL`) and `GetColumnSchema()`, mapped through
the same type vocabulary as `ReportFieldDescriber`. Providers are cached per
`(key, version, dataSets hash)`, so the probe runs once per definition version.

## Hosting

```csharp
builder.Services.AddSingleton<ISqlAmbientParameterSource, MyAmbientParameters>(); // if any __ names
builder.Services.AddSqlReportDataProviders(
    [
        new SqlReportConnection("reporting", SqlDialect.Postgres,
            () => new NpgsqlConnection(cs), SqlDateTimeHandling.Utc),
    ],
    new SqlReportOptions { RequireTenantParameterReference = true });

var app = builder.Build();
await SqlReadOnlyCanary.EnsureReadOnlyAsync(app.Services.GetRequiredService<SqlReportConnections>());
```

`AddSqlReportDataProviders` registers an `IReportDataProviderRegistry` (with `TryAdd`) that serves every
definition carrying `dataSets`, plus every `IReportDataProvider` you registered by hand. A hand-written
provider wins a key clash. Two SQL definitions may not share a `dataSource`.

### Ambient (`__`) parameters

Facts only the host knows — the caller's tenant, or a cross-domain permission such as
`{{__canViewWorkOrders}}` — reach SQL through an `ISqlAmbientParameterSource`. A definition may
reference them but never declare them, and a request parameter of the same name is ignored: a caller
cannot pick its own tenant. A referenced ambient name the host does not supply fails the render.

### Errors

A failing command raises `SqlReportExecutionException`. Its message names the data set and a
correlation id — never the SQL or the driver's text — so it is safe to return. The driver exception is
the `InnerException`: log it against `CorrelationId`, and show it only to callers allowed to author SQL.
`IsTimeout` distinguishes a timeout.

## Security model

Layered, and named honestly. From strongest to weakest:

1. **A dedicated read-only database principal — mandatory.** This is the real boundary; everything
   below is defence in depth. Grant it `SELECT` on what reports may read and nothing else.
2. **The startup canary.** `SqlReadOnlyCanary.EnsureReadOnlyAsync` tries a `CREATE TABLE` on each
   connection in a rolled-back transaction, without the read-only prelude, and throws if it works. It
   catches the most likely deployment error: pointing the reporting connection at the application's
   own connection string. (A plain table, not a temporary one: PostgreSQL grants `TEMP` to `PUBLIC` by
   default, so a correctly read-only role can still create temp tables.)
3. **A read-only, bounded, never-committed session.** PostgreSQL: `SET TRANSACTION READ ONLY` and
   `SET LOCAL statement_timeout`. SQLite: `PRAGMA query_only = ON`. The transaction is always rolled
   back. The command timeout is also enforced client-side.
4. **The statement gate**, which reads SQL with a lexer that understands literals, `--` and `/* */`
   comments (nested in PostgreSQL), `$tag$` quotes, `E'…'` escapes, `[…]` and backticks:
   - exactly one statement (a trailing `;` is fine; `'a;b'` is not two statements);
   - it starts with `SELECT`, `WITH` or `VALUES`;
   - no write, lock or session keyword **anywhere** — so `WITH x AS (DELETE … RETURNING *) SELECT …`
     and `SELECT … INTO` / `FOR UPDATE` are rejected;
   - no denied function (`pg_sleep`, `pg_read_file`, `dblink`, `query_to_xml`, `set_config`,
     `load_extension`, …).
5. **Strict parameterisation.** Values are always bound; a test asserts the command text never
   contains a supplied value.
6. **Connection allowlist.** A definition names a logical connection. `connectionString`, `host`,
   `password`, `server`, `user` and similar keys are rejected with a specific error, so nobody discovers
   by accident that one works.

### Tenancy

Only **row-level security or per-tenant credentials** are a tenant boundary; that is the recommended
production deployment. Below it this package offers two tripwires:

- `RequireTenantParameterReference` — every set's SQL must mention `{{__tenantId}}`. It is trivially
  defeated (`OR {{__tenantId}} = {{__tenantId}}`), which is why it is not called *isolation*; what it
  does is turn the likely failure — a forgotten predicate — into a hard error at load time.
- `tenantColumn` — every returned row is checked against the caller's tenant, and a mismatch refuses
  the render with `SqlReportTenantMismatchException`.

### Who can change the SQL

Only whoever publishes definitions. Providers are built from the **published** definition resolved
by `dataSource`; customisation overlays and preview drafts never reach this package. Treat
definitions carrying `dataSets` like code: review them, and keep the publishing path to people
trusted with SQL.

## Deployment checklist

- [ ] A dedicated read-only principal per reporting connection (and RLS, if multi-tenant).
- [ ] `SqlReadOnlyCanary.EnsureReadOnlyAsync` runs at startup.
- [ ] `dateTimeHandling` set per connection to what the database actually stores.
- [ ] An `ISqlAmbientParameterSource` registered if any definition uses `__` names or `tenantColumn`.
- [ ] `SqlReportExecutionException` logged with its `CorrelationId`; inner detail not returned to callers.
