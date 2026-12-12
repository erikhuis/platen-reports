# Third-party notices

Platen Reports depends on the following third-party components. Each is
distributed under its own licence, reproduced or linked below. Versions are
those current at the time of extraction (2026-08); the authoritative list for
any given release is that release's package manifest.

Every dependency here is under a permissive licence compatible with
Apache-2.0 redistribution. **Adding a dependency under a copyleft or
source-available licence is a project-level decision, not a routine one** — see
the non-goals in the README.

---

## Scriban

- **Purpose:** expression and template evaluation in report definitions.
- **Version at extraction:** 7.2.0. **Now referenced at 7.2.6** — 7.2.0 carries three
  published advisories, one of them high severity (GHSA-7jvp-hj45-2f2m,
  GHSA-6q7j-xr26-3h2c, GHSA-q6rr-fm2g-g5x8), all fixed in the 7.2.x line.
- **Licence:** BSD 2-Clause "Simplified" License
- **Upstream:** https://github.com/scriban/scriban
- **Licence text:** https://github.com/scriban/scriban/blob/master/license.txt

## Microsoft.Extensions.DependencyInjection.Abstractions

- **Purpose:** the `IServiceCollection` that `PlatenReports.NCalc`'s one-line
  `AddNCalcReportConditions()` opt-in extends. Abstractions only — the packages
  reference the contract assembly, never a container implementation, so a host is
  free to use any DI container or none.
- **Version at extraction:** 10.0.7
- **Licence:** MIT License
- **Upstream:** https://github.com/dotnet/runtime
- **Licence text:** https://github.com/dotnet/runtime/blob/main/LICENSE.TXT

## Microsoft.Extensions.Logging.Abstractions

- **Purpose:** the `ILogger<T>` the engine writes merge warnings and render failures to.
  Abstractions only — the engine takes no logging *implementation*, so a host keeps its own.
- **Version at extraction:** 10.0.7 — raised from 10.0.0 by NCalcSync, whose
  transitive floor is 10.0.7; central transitive pinning makes a lower version a
  restore error rather than a silent downgrade.
- **Licence:** MIT License
- **Upstream:** https://github.com/dotnet/runtime
- **Licence text:** https://github.com/dotnet/runtime/blob/main/LICENSE.TXT

## Markdig

- **Purpose:** parsing markdown-lite content in bound report fields.
- **Version at extraction:** 1.3.2
- **Licence:** BSD 2-Clause "Simplified" License
- **Upstream:** https://github.com/xoofx/markdig
- **Licence text:** https://github.com/xoofx/markdig/blob/master/license.txt

## NCalcSync

- **Purpose:** synchronous numeric/boolean expression evaluation for report
  conditions.
- **Version at extraction:** 6.3.0
- **Licence:** MIT License
- **Upstream:** https://github.com/ncalc/ncalc
- **Licence text:** https://github.com/ncalc/ncalc/blob/master/LICENSE.txt

## PDFsharp

- **Purpose:** PDF output primitives (text, fills, images, links, font embedding) under
  `PlatenReports.Pdf`'s own layout engine. Only `PlatenReports.Pdf/Backend` touches it.
- **Version:** **6.2.4, pinned exactly** (`[6.2.4]` in `Directory.Packages.props`).
- **Licence:** MIT License — **for 6.2.4 and earlier only.** empira relicensed PDFsharp to
  **AGPL-3.0-only** from 6.5.0 and 7.0.0-preview-2 (October 2026). Those versions must not be
  taken: accepting an upgrade past 6.2.4 would put an AGPL component in every adopter's
  dependency tree. A replacement for the pinned version goes behind the same internal
  drawing seam (`IPdfCanvas`/`ITextMeasurer`), not through a version bump.
- **Upstream:** https://github.com/empira/PDFsharp
- **Licence text (6.2.4):** https://github.com/empira/PDFsharp/blob/v6.2.4/LICENSE.md

## System.Security.Cryptography.Pkcs

- **Purpose:** none of ours — a transitive dependency of PDFsharp (digital signatures, which
  Platen Reports never uses). Pinned to 10.0.16 through central transitive pinning because
  the 8.0.1 floor PDFsharp declares carries published advisories (GHSA-2fmv-rv2c-59x7,
  GHSA-846f-f764-76mx).
- **Licence:** MIT License
- **Upstream:** https://github.com/dotnet/runtime
- **Licence text:** https://github.com/dotnet/runtime/blob/main/LICENSE.TXT

## Lato (font)

- **Purpose:** the typeface `PlatenReports.Pdf` sets every report in — Regular, Italic,
  Semibold and Semibold Italic, embedded in the assembly so output does not depend on the
  fonts a host has installed. Subsets are embedded in each generated PDF.
- **Version:** 2.015 (2015-08-06). Obtained from the `lato-font` 3.0.0 npm package's WOFF files
  and unwrapped losslessly to TrueType (WOFF 1.0 is a compressed container around the same
  sfnt tables; no glyph, metric or name-table change).
- **Licence:** SIL Open Font License 1.1, with Reserved Font Name "Lato". The OFL permits
  bundling with software under any licence; the font itself stays under the OFL. Text ships
  in the package as `licenses/Lato-OFL.txt` and in the repository at
  `src/PlatenReports.Pdf/Fonts/OFL.txt`.
- **Upstream:** https://www.latofonts.com/ · https://github.com/latofonts/lato-source

---

## lucide-react

- **Purpose:** the icon set the report designer renders. A real dependency rather
  than a peer: it draws SVG and holds no shared state, so two copies in a host's
  tree are wasteful but harmless — unlike React, MUI or emotion.
- **Version at extraction:** 1.33.0
- **Licence:** ISC License
- **Upstream:** https://github.com/lucide-icons/lucide
- **Licence text:** https://github.com/lucide-icons/lucide/blob/main/LICENSE

## Peer dependencies of `@platen-reports/designer`

React, `react-dom`, `@mui/material`, `@emotion/react` and `@emotion/styled` are
**peer** dependencies: the designer is compiled against them but ships none of
them, and a host supplies its own. They are listed here for completeness rather
than because this project distributes them — all are MIT.

## Deliberately absent: QuestPDF

The renderer in the origin codebase was built on **QuestPDF**, which is *not*
distributed here and must not be reintroduced. QuestPDF's Community licence is
not a permissive open-source licence — it carries a revenue-based commercial
requirement that would propagate to every downstream consumer of an Apache-2.0
library. Replacing it is the reason PDFsharp appears above.

If you are porting code from the origin repository, check that nothing you bring
across references `QuestPDF.*`.

---

## Maintaining this file

This file covers **runtime** dependencies on both sides — NuGet and npm — meaning
what a consumer of the published packages actually acquires. Test-only packages
(xunit, FluentAssertions, `Microsoft.Extensions.DependencyInjection`,
`Microsoft.AspNetCore.TestHost`, vitest, Testing Library) ship in nothing and are
deliberately not listed.

Re-verify licence identifiers at each release rather than trusting this file:
upstream projects do relicense. `dotnet list package --include-transitive` plus
the NuGet package metadata (`PackageLicenseExpression`) is the fastest check for
the .NET side; `npm ls --all` and `license-checker` for the npm packages.
