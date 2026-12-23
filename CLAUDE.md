# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

A [Seq](https://datalust.co/seq) alerting app (NuGet package `Seq.App.Teams.AdaptiveCard`) that posts events/alerts to Microsoft Teams as AdaptiveCards. Loaded into a Seq server, configured via app settings. Because Teams does not template AdaptiveCards server-side, templating is done in-process via `AdaptiveCards.Templating`.

## Commands

Requires the .NET 11 SDK (pinned in `global.json`) and the .NET 10 runtime (tests run on both). Solution is `Seq.App.Teams.AdaptiveCard.slnx`.

```powershell
dotnet build Seq.App.Teams.AdaptiveCard.slnx -c Release
dotnet test --solution Seq.App.Teams.AdaptiveCard.slnx -c Release   # all tests on net10.0 and net11.0 (NUnit on Microsoft.Testing.Platform)
# single test/fixture:
dotnet test --solution Seq.App.Teams.AdaptiveCard.slnx --filter "FullyQualifiedName~RenderingTests"
dotnet pack  Seq.App.Teams.AdaptiveCard.slnx -c Release    # produces the NuGet package (see Packaging)
```

Tests run on **Microsoft.Testing.Platform** (not VSTest/`Microsoft.NET.Test.Sdk`) — selected via `global.json`'s `test.runner` and `EnableNUnitRunner` in the test csproj. Trx output: `dotnet test … --report-trx`.

Build is strict: `TreatWarningsAsErrors=true`, `WarningLevel 9999`, `AnalysisLevel=preview-All`, nullable enabled, plus **AsyncFixer** and **Meziantou.Analyzer** (all rules on). Violations fail the build — fix them, or disable a specific rule in `.editorconfig` with a reason (see the existing MA0016 entry) when it's a deliberate false positive.

## Layout & versioning

- `src/Seq.App.Teams.AdaptiveCard/` — the app, targets **net10.0**: the runtime the Seq app host (`seqcli`) runs on since Seq 2026.1, which is the minimum supported Seq version. Don't raise the TFM before the host moves: it can't load an app built for a newer runtime. One `TeamsApp` class split across partial files: `.cs` (settings parsing + `ParsePropertyPath`), `.Settings.cs` (`SeqAppSetting` UI fields), `.OnAttached.cs` (init), `.OnEvent.cs` (payload + send), `.CustomFunctions.cs` (template functions).
- `tests/` — targets **net10.0** (what Seq runs on) and **net11.0** (early warning for the next runtime), NUnit on Microsoft.Testing.Platform. `TestsInitialization.cs` is the assembly `[SetUpFixture]`. `OnEventTests.cs` drives the app like the Seq host does, with a local HTTP server as Teams.
- Central package versions in `Directory.Packages.props`; shared build config in `Directory.Build.props`.
- **Version lives in `Directory.Build.props`** (`<Version>`); bump it after each release. Packages get a prerelease suffix via `VersionSuffix`/`ApplyVersionSuffix` (CI passes `-p:VersionSuffix=-rc.<run>`, or `-p:ApplyVersionSuffix=false` on the `release` branch).
- **CI is GitHub Actions** (`.github/workflows/ci.yml`): build, test and pack on every push/PR; the package is a workflow artifact. **Release** = write `release-notes/<Version>.md` (user-friendly text for end users: what they must check before upgrading, what they will notice; no internal changes), then merge `master` into `release`: CI fails if the notes are missing, publishes to nuget.org, then creates the `v<Version>` tag and GitHub release. Publishing uses nuget.org **trusted publishing** (no API key), bound to the repository, the `ci.yml` file name and the `nuget` environment — renaming any of them requires updating the policy on nuget.org.
- **`master` requires the CI check named `build`** (classic branch protection, not a ruleset). Renaming that job blocks merges into `master` until the required check is updated in the branch protection settings.

## Packaging

`dotnet pack` produces the package; all metadata is in the csproj `Package` group (no `.nuspec`). The Seq host does **not** resolve NuGet dependencies, so the plugin's dependency DLLs are **bundled** into `lib/net10.0/` by the `IncludeDependencyDlls` target (with `SuppressDependenciesWhenPacking`, so no `<dependencies>` are declared). The target bundles every copy-local DLL **except** the contract assemblies shared with the Seq host (denylist `_HostProvidedDlls`: Seq.Apps, Serilog). If AdaptiveCards.Templating pulls a new transitive dep, it's bundled automatically; if you reference a package the host already provides, add it to the denylist. Symbols are embedded in the assembly (`DebugType=embedded` + SourceLink + DotNet.ReproducibleBuilds) — no `.snupkg`.

## Architecture notes

- **Entry point**: `TeamsApp` implements `ISubscribeToAsync<LogEventData>`; `OnAsync` (in `.OnEvent.cs`) is invoked per event. It filters by `LogEventLevels`, builds a flat payload dict (`BuildPayload`), expands the template (user-supplied `CardTemplate` or the embedded `Resources/default-template.json`), wraps it in the Teams `attachments` envelope, and POSTs to the webhook.
- The **default template is an embedded resource** loaded in `OnAttached`. Changing default rendering = editing `Resources/default-template.json`.
- **Custom AdaptiveExpressions functions** (`_nomd`, `_jsonPrettify`, `_colorUri`) are registered globally via `Expression.Functions.Add` in `RegisterCustomFunctions()` (each backed by a private method `NoMarkdown`/`JsonPrettify`/`ColorUri`). This is process-global static state — tests call it once in `TestsInitialization.cs` `[OneTimeSetUp]`. See README "Custom Functions" for semantics.
- **`PropertiesToExclude`** uses a hand-written parser (`ParsePropertyPath` in `TeamsApp.cs`) for the `[name][nested]` path syntax with `\` escaping; `BuildPayload` walks these paths to delete properties from the model before expansion.
- Target **AdaptiveCard schema version 1.3** for templates — Power Automate workflow integration caps at 1.3 even though Teams supports 1.5.

## Reference

The README is the authoritative spec for end users: webhook vs. Workflow setup, payload shapes (Event vs. Alert), and custom function behavior. Consult it before changing payload fields or template semantics.
