# Development

Develop Tern on Windows using PowerShell and a stable .NET 10 SDK. [global.json](https://github.com/gcfernando/tern-markdown-editor/blob/main/global.json) looks for a compatible stable SDK in `.runtime/dotnet` first, then in the system installation. The unreleased application version in `Directory.Build.props` is **1.0.7**. Current distribution targets Windows x64.

## Restore, build and run

From the repository root:

```powershell
$env:AVALONIA_TELEMETRY_OPTOUT = '1'
dotnet --version
dotnet restore Tern.slnx --locked-mode -m:1
dotnet build Tern.slnx -c Release --no-restore -m:1
dotnet run --project src/Tern.Desktop -c Release --no-build
```

Run the restore step again if you delete `obj`. `dotnet --version` should report `10.0.x` from the repository root. You can install the SDK system-wide or extract the Windows x64 SDK ZIP into `.runtime/dotnet` and use `./.runtime/dotnet/dotnet.exe` in place of `dotnet`.

If Visual Studio reports `NETSDK1141`, check `dotnet --version` from this folder. When the machine-wide host only has .NET 11, expose an existing .NET 10 SDK installation through the workspace's `.runtime/dotnet` path or install the .NET 10 SDK system-wide. A local junction can point to the existing SDK directory containing `dotnet.exe`. Reopen the solution if Visual Studio still displays an SDK error from its earlier project load.

`Directory.Packages.props` and project lockfiles pin dependencies. Nullable analysis and deterministic builds are enabled. Compiler and recommended analyzer warnings are visible; nullable compiler warnings are errors while other diagnostics remain warnings during triage. The test-only naming exception and the Avalonia runtime-loader exception below remain. Current core packages include Avalonia 12.1.4, AvaloniaEdit 12.0.0, Markdig 1.5.0, SQLite bindings 10.0.14 and PDFsharp 6.2.4; use the manifests as the source of truth when changing them.

## Warning inventory

On Windows with .NET SDK 10.0.404, a Release rebuild with `WarningLevel=999`,
an empty `NoWarn`, and every available analyzer diagnostic elevated to warning
reported **36,802 warnings, 0 errors**. For this inventory only, the `[*.cs]`
section of `.editorconfig` contained `dotnet_analyzer_diagnostic.severity =
warning`, `dotnet_analyzer_diagnostic.category-roslynator.severity = warning`
and `csharp_style_namespace_declarations = file_scoped:warning`; the
test-specific `CA1707` exception was absent. The command was:

```powershell
dotnet build Tern.slnx -c Release --no-restore -m:1 -t:Rebuild -p:WarningLevel=999 -p:NoWarn= --verbosity:minimal
```

That inventory comprised 33,654 IDE style, 2,861 CA, 133 xUnit, 71 SYSLIB,
33 MVVMTK, 29 C# compiler, 20 missing-documentation-file notices and one
Avalonia diagnostic. It did not override the three existing, locally justified
`CA1031` source pragmas. For a repeat, preserve and restore `.editorconfig`
around the temporary inventory configuration; do not commit it.

The staged configuration uses normal recommended analyzer severities instead
of forcing every style suggestion to warning. A subsequent full Release
rebuild reported **339 warnings, 0 errors**: 259 CA, 62 xUnit and 18 C#
obsolete-API warnings. The largest groups were CA1861 (86), CA1859 (55),
xUnit1051 (43), CA1822 (25) and CA1068 (21). Investigate remaining warnings
by their actual safety and compatibility impact; a successful build is not
warning-free. In particular, disposal/lifetime, culture, cancellation and
deprecated API diagnostics need individual review.

Two scoped configuration exceptions remain: `CA1707` is disabled only for
tests because descriptive test method names use underscores, and `AVLN3001`
is disabled for the Desktop project because the main window is constructed
with its shell rather than by Avalonia's runtime loader. Three source-local
`CA1031` pragmas document specific exception boundaries. No whole analyzer
category is suppressed. A deliberately nullable dereference was rejected
with `CS8602` during verification of the nullable gate; the probe was removed.

Use isolated synthetic data during development:

```powershell
$env:TERN_DATA_ROOT = Join-Path $env:TEMP 'tern-local-profile'
dotnet run --project src/Tern.Desktop -c Release --no-build
Remove-Item Env:TERN_DATA_ROOT
```

The override affects file-based state, not Windows Credential Manager. Do not use real API keys or private documents in fixtures. Native GUI checks should not share a profile or interfere with an actively used application.

## Tests and evidence

The complete unfiltered test command is:

```powershell
dotnet test Tern.slnx -c Release --no-build --no-restore -m:1
```

Eight test projects cover unit, application, rendering, export, workspace, preview-view, desktop and security behavior. `tests/Tern.Benchmarks` is a separate console, not a ninth test suite. UI checks use Avalonia's headless platform; protocol checks use local fixtures, not live provider credentials.

The reproducible gate reads five explicit clauses from `tools/automated-test-filter.txt`, excluding eight cases that need untracked original corpus/sample files, rendering inventories or an interactive Windows Shell recycle bin. These tests remain available for explicit acceptance when their prerequisites are supplied. The offline remote-image acceptance fixture runs in CI alongside the general rendering, image and synthetic scrollbar tests. Exclusions do not certify unavailable inputs, and the filtered result is not a full-suite pass or native accessibility/printing certification. The [validation guide](BEGINNER_REVIEW_VALIDATION.md#automated-gate-and-external-cases) records the exact boundaries.

For a change, run the relevant regression tests and inspect results. Save, overwrite, recovery, resource, path and export changes need evidence protecting unrelated files and unsaved text. AI/MCP changes should use loopback fixtures with synthetic payloads. Record actual commit, environment, counts, skipped/excluded cases and report location; do not reuse historical changelog totals as a new result.

## Architecture

| Path | Responsibility |
| --- | --- |
| `src/Tern.Domain` | Document model, text formats, diff and three-way merge |
| `src/Tern.Filesystem` | Load/save, encoding preservation and change monitoring |
| `src/Tern.Markdown` | Markdig parsing, analysis, formatting and structured edits |
| `src/Tern.Rendering` | Bounded preview tree, sanitizer, resources, math and Mermaid |
| `src/Tern.PreviewView` | Avalonia native preview control |
| `src/Tern.Export` | HTML, PDF and text output |
| `src/Tern.Workspaces` | Scanning, watchers, link graph, file operations and stores |
| `src/Tern.Search` | SQLite full-text index, queries, find/replace and Quick Open |
| `src/Tern.Recovery` | Recovery checkpoints |
| `src/Tern.App` | UI-independent view models, commands and settings |
| `src/Tern.Desktop` | Avalonia desktop application; executable assembly `Tern` |
| `tests` | Automated test projects, fixtures and benchmark console |

Network-capable paths are narrowly scoped to remote images, URL import and explicit connections; review [privacy](privacy.md) before changing them. A static offline assembly audit is not a runtime proof that no request can occur.

## Packaging

```powershell
./tools/BuildRelease.ps1
```

The wrapper publishes to `../tern-build-output/release-build/publish`, invokes `tools/package_release.py` with explicit publish/output arguments, and runs the extracted-package smoke helper. Final downloads and `SHA256SUMS.txt` go to `../tern-build-output/release/`. It refuses existing build/output directories to preserve prior evidence; choose fresh `-BuildRoot` and `-OutputDirectory` values for another candidate. The existing `./scripts/publish.ps1` instead produces `../tern-build-output/publish/win-x64`. Read the [release guide](releases.md) for automation, signing and acceptance gates.

## Benchmarks

```powershell
dotnet run --project tests/Tern.Benchmarks -c Release -- --quick
dotnet run --project tests/Tern.Benchmarks -c Release
```

Results are written to `%TEMP%/tern-benchmarks/`. Record the input, hardware, build and warm/cold conditions. No timing or responsiveness result is established by these instructions; see [performance scope](PERFORMANCE.md).

## Offline package-cache checks

Vulnerability-feed failures can produce `NU1900` during dependency restore. For an explicitly offline local check using already cached packages, `-p:NuGetAudit=false` can be passed to that command only. This skips dependency vulnerability auditing for that run and is not a release audit. Do not alter project defaults or weaken release checks to hide a restore failure.

## Documentation checks

Use Python 3.12 or later for the repository checker:

```powershell
python .github/scripts/check_repository.py
```

Review rendered Markdown/Pages, exact-case relative links and screenshots as well as syntax. Test-fixture Markdown is application input, not product documentation to rewrite for style. Follow [CONTRIBUTING.md](../CONTRIBUTING.md) for focused changes and evidence.
