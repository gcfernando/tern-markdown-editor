# Tern v1.0.8 handover

Development for [1.0.8](docs/release-notes-1.0.8.md) has started. The acceptance results below apply to earlier builds.

## Acceptance status on 2026-12-14

Tern 1.0.7 remains an unsigned development candidate with open acceptance gates. The December screenshot changes and the follow-up WebView2 recovery work are in the current source. Use `docs/BEGINNER_REVIEW_VALIDATION.md` for current results, evidence, and the interactive Windows rerun instructions. The December 6 handover below is retained as historical requirements context.

- The failure in `Screenshot 2026-12-14 173300.png` is a Windows breakpoint from `msedgewebview2.exe`. Both isolated runs produced the same breakpoint and the second dump identifies `CreateNamedPipe: Access is denied (0x5)` in Edge Crashpad. Tern now uses native Reading at startup, with WebView2 available through a session-level option in Reading Options. If the browser or main renderer fails, Tern falls back to native Reading and waits for an explicit retry. Native browser opt-in and resizing remain pending on a desktop with working pipe permissions.
- Independent Windows API probes reproduced access denied for existing-file replacement and same-user named-pipe connections. Symbolic-link creation requires a privilege unavailable in this session. The failing persistence checkpoint depends on replacement completing. Retain the atomic save and same-user protections while rerunning on a suitable Windows desktop.
- The app opened an isolated synthetic note. Selecting the owned Tern main window exposed the Markdown editor through UI Automation. Native Reading and Focus remained visible across three displays at 120 and 144 DPI. Windows provided no foreground window for sending keys. The Windows Sandbox guest did not start far enough to write evidence. Physical keyboard focus, screen-reader testing, WebView2 geometry across DPI changes, live URL loading and the disposable installation lifecycle remain open.
- There is no dedicated test Azure DevOps organization. Live authentication stays pending. Use `pwsh -File .\tools\TestFullAcceptance.ps1` on the interactive test desktop and collect the generated evidence. The script runs an unfiltered solution test stage and uses a separate synthetic profile for each native probe.
- The local 1.0.7 executable is in `artifacts/full-acceptance/snapshot-candidate/Tern.Desktop/bin/Release/net10.0-windows10.0.19041.0`. Start it with `artifacts/full-acceptance/Start Tern 1.0.7 Test.cmd` to use a separate test profile. The clean build succeeded with 33 analyzer warnings and zero errors. All 45 focused tests passed. The follow-up corrected two shortcut tests to match the current menu and tab controls. All 10 shortcut tests passed on rerun. Native UI Automation edited a synthetic note with Offline Mode active. A separate Save could not replace the file in this session. Restart recovered the exact unsaved text as a copy and preserved the original SHA-256. No release packages have been generated for this snapshot.

## Status at handover

**The implementation is incomplete and is not release-ready.** Updated
2026-12-06 after discussing requirements and mock-ups. The specification
has 88 issues; the clarified requirements file has ten separately
numbered issues. These can overlap each other and the
specification; do not add the counts and present them as unique features.

The current work has been requirements discussion, not implementation of the
newly clarified issues. Respect the individual issue statuses: some details
still need user review or explicit confirmation before implementation. The
user has now requested this updated handover and specialist-agent instructions.

The user tested `C:\Gehan\Projects\Tern\artifacts\copilot-v107-validation\Tern.exe`
and reported many missing features. That was a premature validation build,
not a completed release. The user requested a complete implementation and a
local release build for testing; external publishing or distribution requires
separate authorization. That executable was not present when this handover
was updated.

An earlier Desktop run had **39 passed and 1 failed** for the admitted
sidebar-search result. A later focused Desktop run passed **102/102**,
including that exact sidebar case, after a fixture change to wait for the
current search; this does not establish full product or
performance acceptance. The historical results are detailed below.

## User's instruction: use different expert agents

The user explicitly asks the next AI tool to use **different expert agents for
different tasks**. When implementation resumes, delegate substantial,
distinct work to suitable specialists available in that environment, rather
than treating one general agent as the expert for everything. For example:

- **Avalonia UI/UX and accessibility:** the overall Cozy design, screen
  layouts, GUI consistency, keyboard support and visual review.
- **AI providers, prompts and privacy:** feature-specific request profiles,
  provider compatibility, model selection, request data and migration.
- **Explore, templates and export:** the wizard, draft/publish lifecycle,
  placeholders, previews, import/export and generated outputs.
- **Git and versioning:** comparison and history workflows, preserving
  recovery and handling the separate Version History removal request.
- **Indexing, concurrency and performance:** Library responsiveness,
  indexing, cancellation, search-result behavior and measured targets.
- **Editor and navigation:** current-tab/new-tab links, navigation history,
  scroll restoration and unsaved edits.
- **Testing, reliability and release:** regression coverage, migrations,
  native/accessibility checks, evidence and local release packaging.

Use the available agent mechanisms and give each agent a bounded, relevant
role; if a named specialty is unavailable, assign an available capable agent
that role rather than pretending a specialist was used. Coordinate shared
interfaces and file ownership, avoid conflicting edits, independently verify
important results, and report failures and blockers. Serialize builds and
tests that share build intermediates.

## Project and environment

- Root: `C:\Gehan\Projects\Tern`; GitHub repository
  `gcfernando/tern-markdown-editor`.
- Tern is a Windows local-first Markdown editor with Source/Split/Reading,
  workspace search, native preview, export, recovery and optional AI/MCP.
- C#, .NET 10, Avalonia 12.1.4, AvaloniaEdit, Markdig, SQLite and PDFsharp.
  `global.json` selects a stable .NET 10 SDK; SDK 10.0.404 was used here.
- Git branch was `main` and `HEAD` was
  `f7c9b0fee0f3ccbcc86b9c37579173357a607fdb` at this update; check again
  before acting. There are extensive uncommitted changes across `src`,
  `tests`, `docs`, `tools` and the requirements. Do not reset, clean,
  overwrite or discard this work. Run
  `git status --short --untracked-files=all` for the current state.
- `handover.md`, `Tern_Requirment\prompt.txt`
  and `Tern_Requirment\Tern_Issues_AI_Can_Understand.txt` were untracked
  at this update. They are essential user/work-session data, not disposable.
- This is a shared Windows environment. Do not terminate unrelated processes,
  use real customer documents or expose credentials. Use isolated synthetic
  profiles for native checks; `TERN_DATA_ROOT` does not redirect Windows
  Credential Manager.

## Authoritative request and decisions

Read these files **in full, including all appendices**, before further code
changes, and inspect any duplicate versions and the related screenshots:

1. `Tern_Requirment\prompt.txt`
2. `Tern_Requirment\Tern_Issues_AI_Can_Understand.txt`
3. `Tern_Requirment\Tern-v1.0.7-complete-implementation-specification.md`
4. All relevant images in `Tern_Requirment`.
5. Repository instructions, current changes, and relevant
   implementation/tests.

**No detailed implementation ledger.** The user removed the former
`v1-0-7-implementation-ledger.md` because it slowed development. Do not
recreate it. Where the specification or prompt asks for an "issue ledger" or
"evidence ledger", satisfy it with the concise **Issue status** section in
this handover: one short line per issue (status, key evidence, remaining
work). Put detailed results in the final report and TRX files, not here.

The user also removed obsolete docs: `docs\V1_RELEASE_LEDGER.md`,
`docs\review\` (IMPLEMENTATION_PLAN, ISSUE_MATRIX) and
`docs\PERFORMANCE_FIX_REPORT.md`. The
specification still mentions some of them; ignore those references and do
not recreate the files.

`CHANGELOG.md` is now only an index table. Each release's notes live in
`docs\release-notes-<version>.md`. Record v1.0.8 changes in
`docs\release-notes-1.0.8.md` and keep the index row's highlights current.

The next tool must use the files themselves as the authoritative source.
Implement **all 88 issues across 19 work packages** and every additional
requirement, including priorities, dependencies, migrations, safety contracts,
edge cases and acceptance tests, subject to the issue-specific confirmation
status and any conflicts that need clarification.

Preserve working behavior, user files, privacy, security, backwards
compatibility and unrelated changes. Do not weaken assertions, disable tests,
hide failures, reduce requirements, or mark implementation as verified solely
because code compiles. Keep the concise Issue status section below current. Continue independent work
when a requirement is blocked; document exact blockers and attempted remedies.
The user wants a comprehensive final report only after completion, or an
explicitly incomplete report if genuine external prerequisites remain.

### Latest clarified issues and decisions

The following is a guide, not a substitute for reading all ten full issues:

1. **Version History:** the later user intent is to remove this particular
   screen and its entry points, not Git history or recovery. Issue 1 still
   marks implementation/scope as needing confirmation; do not delete stored
   history data without the user's explicit decision. This later intent
   supersedes the older "keep and improve" instruction.
2. **Git comparison:** redesign "Changes since last commit" as a professional
   Git workflow, not just colors. The detailed interaction/layout still
   needs agreement; coordinate this with Issue 6.
3. **Explore your notes:** a three-step wizard with automatic AI, source
   selection and output generation. The user said not to ask permission on
   every AI request; notes/folders marked "never send to AI" must never be
   selected, scored or sent. Keep the requested source review and selection
   without silently reintroducing a per-request permission prompt. Quick-pick
   history can be cleared. The proposed 84 placeholders still need user
   review according to Issue 3.
4. **Manage Templates:** Edit > Manage Templates opens the confirmed
   type-aware wizard for Email, Note and PDF. Names are unique across types;
   include predefined templates and import/export. Invalid work can be saved
   as a draft, but publishing requires zero errors; only published templates
   are usable/default. Editing a published template retains its last
   published version until republished.
5. **Library performance:** use the measured targets in Issue 5, including
   reliable single-click opening, responsive expansion, background indexing
   and partial Search/Explore results while indexing. The minimum scale is
   100,000 Markdown files and 1,000 folders.
6. **Git history and changes:** file/folder context actions, modern history
   and comparison, plus confirmation and recoverable backup for restore.
7. **Hyperlinks:** current tab by default, configurable new-tab behavior,
   explicit new-tab actions, Back/Forward, restored scroll and preserved
   unsaved edits. Websites still open in the external browser.
8. **AI requests and connections:** feature-specific profiles and correct
   provider-supported settings; user-selected `store=true` where supported.
   Each connection has Fast and Smart model fields; require at least one,
   fall back to the other when blank, and migrate the old model into both.
   Discovery can fill either field. Validate each distinct effective model
   once, including fallback, and identify affected tier(s) and model on
   failure. Follow the issue's conversation, structured-output, unsupported
   setting, logging and token-usage requirements.
9. **GUI density:** Cozy is the default across the GUI, with Compact in
   Settings > Appearance. Keep interface text size and line height unchanged;
   editor/preview typography retains its own settings. The density should
   update live and work with the existing UI scale. See the full issue for
   sizing, accessibility, responsive behavior and acceptance criteria.
10. **Large inputs and fast AI responses:** support 500,000 characters or
   500,000 words per user operation; configure limits, automatic batching,
   timeout and bounded concurrency in the AI connection creation/edit
   screen. Send one request when the model's context and output reserve
   allow; otherwise batch automatically with progress and complete coverage.
   Minimize unnecessary trips without skipping accuracy or safety checks.
   Do not guarantee provider latency or blindly retry unknown-status
   timeouts. Stage targets and detailed settings remain proposals.

Visual references are under `Tern_Requirment\Mockups\Issue4`, `Issue6` and
`Issue9`. These PNGs/HTML files are design mock-ups, not screenshots or
evidence of the implemented application. Issue 4 and Issue 6 mock-ups were
confirmed. Issue 9 was initially approved, then revised after a UI expert
review by an AI agent at the user's request; a separate approval of the
revised images is not recorded.

An older baseline said to keep Version History and retain Explore
source review and consent; the previous handover said explicit consent before
sending content. Those statements precede the latest user direction above.
Check the broader specification and privacy contracts for any resulting
conflicts; ask the user to resolve a material conflict instead of silently
choosing a weaker protection.

Issue 9 also contains potentially conflicting details: it says typography is
unchanged and the existing title is 22, while a later polish rule proposes
20; it says Compact matches today's sizes, while its table differs from some
current control metrics. Reconcile these against the actual UI and obtain a
decision if both requirements cannot be met.

Other important clarifications:

- The original Question 35 material and original rendering corpus are
  unavailable; the user said **“We do not have that, skip it.”** The affectedWWEQWQQEQWEWQEQWEQWEQWEQWEQWEQWE
  EWE
  WQE
  QEW
  do not prove their acceptance criteria.
- Do not publish or distribute a release without separate authorization. A
  requested local test build is different from an external release.

## Work already in the tree

The following are highlights, not claims of completeness. Inspect the
actual code and tests (`git status`, `git diff`) for the full picture:

- Broad prior changes cover shortcuts/migration, responsive dialogs, menu and
  Help content, Git views, recovery, privacy, indexing, rendering, performance,
  Explore, reporting templates, tests and documentation.
- `src\Tern.App\Shell\WorkspaceSession.cs` checks fresh `.ternignore` policy
  before and after Search and Quick Open, blocks stale results and requests
  reconciliation. `src\Tern.App\Panels\WorkspaceTaskIndex.cs` performs its
  policy check outside the task-cache lock. Source identity in
  `WorkspaceSession.KnowledgeState.cs` includes the policy revision.
- `src\Tern.Search\QuickOpen.cs` adds cooperative cancellation while retaining
  the old public overloads. `src\Tern.Desktop\Views\MainWindow.Commands.cs`
  uses a per-window gate and global two-worker limit, and captures current
  recent files/open headings for each query rather than a stale opening list.
- Explore checkpoint validation in
  `src\Tern.Desktop\Services\ExploreTaskStore.cs` accepts a missing legacy
  policy revision, validates a present revision as a 64-digit hexadecimal
  digest and counts it against retained-memory bounds. A real restart/legacy
  migration remains unverified.
- Earlier work added asynchronous, bounded policy validation before activating
  retained results in Quick Open, the workspace-search picker and the search
  sidebar. It also checks the current row/selection and scope, cancels pending
  activation when the window closes, and keeps Library right-click behavior.
  Relevant files are `WorkspaceSession.cs`, `MainWindow.Commands.cs`,
  `MainWindow.Panels.cs`, `MainWindow.axaml.cs`, and `QuickPicker.cs`.
  The regressions and their internal test hook are in
  `tests\Tern.Desktop.Tests\WorkspaceSearchFeedbackTests.cs`; a later run
  passed the previously failing sidebar case, as described below.
- The worktree also contains many new tests, including
  `tests\Tern.Workspaces.Tests\FindReplaceAndQuickOpenTests.cs` for cancellation
  during candidate enumeration. Its newest cancellation regression has not
  yet been run in the current revision.
- Git and Find colors were subsequently adjusted to match the supplied
  references. Focused tests and native smoke checks passed, but broader
  color/accessibility acceptance remains open.

## Historical verification and limitations

Some evidence from this session was saved under
`C:\Users\Gehan\.copilot\session-state\369feeb2-d359-4c2a-90ec-4e98667fb632\files`.
This location is outside the repository and may not be retained or accessible
to another tool. The later color-related TRX files are under the repository's
`artifacts\color-reference-verification-8f947c3e\results`. The outcomes below
are historical, not proof of the current revision or full acceptance. The
TRX counters and sidebar result were read while updating this handover; no
tests were rerun as part of this update.

| Scope and revision | Actual result | Evidence or limitation |
| --- | --- | --- |
| Later Desktop color/Search/Git selection | **102 passed, 0 failed** | `artifacts\color-reference-verification-8f947c3e\results\desktop-regression-release.trx`; includes the previously failing sidebar case |
| Later Preview selection | **133 passed, 0 failed** | `artifacts\color-reference-verification-8f947c3e\results\preview-regression.trx` |
| Later Workspaces Git selection | **25 passed, 0 failed** | `artifacts\color-reference-verification-8f947c3e\results\workspaces-git-release.trx` |
| Earlier Desktop activation/lifecycle selection | **39 passed, 1 failed, 0 skipped** | `policy-row-lifecycle-v1\results\desktop.trx`; failure below |
| Earlier Desktop stale-result/Quick Open selection | **27 passed, 0 failed, 0 skipped** | `policy-row-unobserved-after-v1\results\desktop.trx`; predates the subsequent selection/close patch |
| App workspace/task/source-policy selection | **79 passed, 0 failed, 0 skipped** | `unobserved-policy-after-v1\results\app.trx`; predates latest Desktop changes |
| Full App suite | **1,234 passed, 0 failed, 0 skipped** | `policy-app-followup-v1\results\app.trx`; predates later Search/Tasks changes |
| Desktop Explore source review and previously failing screenshot cases | **22 passed, 0 failed, 0 skipped** | `policy-desktop-followup-v1\results\desktop.trx`; older revision |
| Historical Workspaces suite | **306 passed, 0 failed** | `current-solution-v107-v1\results`; predates subsequent changes |
| Historical full solution build | **0 errors, 424 warnings** | `solution-current-build-v1\build.log`; predates later UI changes |

The earlier failed case produced:

```text
System.TimeoutException: The picker did not converge to the expected workspace state.
WorkspaceSearchFeedbackTests.EventuallyAsync, line 572
WorkspaceSearchFeedbackTests.Current_admitted_result_still_opens_after_policy_validation, line 433
surface: "sidebar"
```

In that earlier run, the current-admitted-result cases for Quick Open and
the workspace-search picker passed; selection-change cases for both pickers
passed; and window-close cancellation passed for all three surfaces. The
subsequent 102-test run at 18:11 on 2026-12-06 passed all three
current-admitted-result surfaces, including sidebar, after the fixture was
updated to wait for the current search rather than an obsolete task. Do not claim the old failure is still current, or treat a passing
focused run as proof of native responsiveness or full acceptance.

A previous bounded Desktop run was stopped after seven batches because its
binaries were outside the repository and existing screenshot tests locate
`Tern.slnx` by walking upwards from the binaries. It had 522 passes and 21
root-discovery failures; those 21 cases passed in a focused repository-local
rerun. The interrupted run is **not** a full-suite pass. Another older full
Desktop batch run had one task-checkbox failure, subsequently investigated;
rerun the task-checkbox tests to confirm the current state.

Not verified: a complete current solution/test run; all issue acceptance
criteria; native input-to-paint and memory measurements; full native keyboard,
screen-reader, high-contrast, mixed-DPI/4K and printing matrices; provider and
privacy matrices; real upgrade/rollback and checkpoint migration; physical
disk-full/power-loss cases; and the eight-hour workload. Warnings require
triage. Do not call these checks passed, or treat a missing fixture as a pass.
No verified complete v1.0.7 release package or release-readiness evidence
exists. A historical unsigned, color-focused local candidate was built at
`artifacts\Tern-v1.0.7-color-candidate-8f947c3e`, but that candidate directory
was not present when this handover was updated. Do not assume it is available
or mistake that partial candidate for a completed release.

## Next steps, in priority order

1. Follow the user's current direction and read the complete specification,
   clarified issues and relevant visual references. Resolve the pending Issue 1
   scope/data decision, Issue 2 details, Issue 3 placeholder review and any
   material conflicts before implementing those parts.
2. When implementation resumes, use different expert agents for the relevant
   task areas as requested above. Coordinate dependencies and preserve
   uncommitted work; no one agent's report substitutes for verification.
3. Re-establish current baselines as appropriate, including the focused
   Desktop selection and Workspaces Quick Open tests. The old sidebar failure
   was followed by a pass; investigate it if it recurs, without weakening
   assertions or bypassing policy validation. Record actual commands/results.
4. Work through every remaining requirement in the specification and
   clarified issues, not just Search. Verify the GUI against the references,
   follow the latest Version History and Explore decisions, and extend focused
   tests for actual behavior. Reconcile discrepancies explicitly and update
   the concise Issue status section below.
5. Build the current solution and run appropriate App, Workspaces and
   remaining test suites. Run a complete bounded Desktop regression with
   binaries under the repository. The earlier helper, if still available, is
   `C:\Users\Gehan\.copilot\session-state\369feeb2-d359-4c2a-90ec-4e98667fb632\files\run-desktop-batches.ps1`;
   it needs a fresh test-discovery file, fresh output directory and build root.
   It runs separate bounded test-host batches and saves TRX/progress. Collect
   all results; do not report an interrupted or filtered run as full.
6. Complete applicable native, accessibility, privacy, migration, resilience,
   performance and long-session gates with actual evidence. Identify any real
   external prerequisites precisely. Keep unavailable original-fixture
   exclusions separate from passes.
7. Only after the implementation and required verification support it, make
   the **local** test build the user requested using fresh output directories,
   inspect and smoke it, and provide its path and truthful status. Do not
   publish, distribute externally, overwrite prior artifacts, or present a
   partial build as complete.

## Issue status

Keep this section short: one line per issue. Statuses: OPEN, IN_PROGRESS,
IMPLEMENTED_UNVERIFIED, VERIFIED, BLOCKED (with reason).

Clarified issues (`Tern_Issues_AI_Can_Understand.txt`):

| # | Issue | Status | Note |
| --- | --- | --- | --- |
| 1 | Remove Version History screen | OPEN | Scope/data handling needs user confirmation |
| 2 | Git comparison redesign | OPEN | Interaction/layout needs agreement |
| 3 | Explore your notes wizard | OPEN | 84 placeholders need user review |
| 4 | Manage Templates | OPEN | Mock-ups confirmed |
| 5 | Library performance | OPEN | Measured targets in issue |
| 6 | Git history and changes | OPEN | Mock-ups confirmed |
| 7 | Hyperlink navigation | OPEN | |
| 8 | AI prompts, settings, Fast/Smart models | OPEN | |
| 9 | Cozy GUI density | OPEN | Resolve title-size/Compact conflicts |
| 10 | Large inputs, fast AI responses | OPEN | Large inputs, batching/progress and connection setup confirmed; detailed targets proposed |

Specification (88 issues, 19 work packages): partial work exists in the tree,
but no issue is currently recorded as VERIFIED for the current revision.
Establish each issue's status from code and tests when work resumes, and add
one line per issue here as it changes.

## Commands and setup

Run from `C:\Gehan\Projects\Tern` in PowerShell. Use fresh evidence directories;
the example below must be renamed if it already exists. Serialize builds:
projects share `obj` intermediates, and simultaneous builds previously caused
CS2012 file-in-use errors. A repository-local build root is necessary for
Desktop tests that discover `Tern.slnx` from their binary path.

```powershell
$build = 'C:\Gehan\Projects\Tern\artifacts\copilot-v107-policy-regression-v1'
$run = 'C:\Gehan\Projects\Tern\artifacts\handover-test-run-001'
New-Item -ItemType Directory -Path "$run\temp", "$run\results" -ErrorAction Stop | Out-Null
$env:TEMP = "$run\temp"
$env:TMP = $env:TEMP
$env:TERN_TEST_OUTPUT = "$run\output"
$env:AVALONIA_TELEMETRY_OPTOUT = '1'

dotnet test tests\Tern.Desktop.Tests\Tern.Desktop.Tests.csproj -c Release --no-restore -m:1 `
  --filter 'FullyQualifiedName~WorkspaceSearchFeedbackTests|FullyQualifiedName~QuickPickerRemovalTests' `
  --logger 'trx;LogFileName=desktop.trx' --results-directory "$run\results" `
  --verbosity quiet -clp:ErrorsOnly "-p:TernBuildOutputRoot=$build"

dotnet test tests\Tern.Workspaces.Tests\Tern.Workspaces.Tests.csproj -c Release --no-restore -m:1 `
  --filter 'FullyQualifiedName~QuickOpenTests' `
  --logger 'trx;LogFileName=workspaces-quickopen.trx' --results-directory "$run\results" `
  --verbosity quiet -clp:ErrorsOnly "-p:TernBuildOutputRoot=$build"

dotnet build Tern.slnx -c Release --no-restore -m:1 "-p:TernBuildOutputRoot=$build"
dotnet test Tern.slnx -c Release --no-build --no-restore -m:1 "-p:TernBuildOutputRoot=$build"
python .github\scripts\check_repository.py
```

The full unfiltered command includes tests requiring unavailable original
inputs and interactive Windows facilities. Inspect actual failures; do not
silently substitute the repository's filtered gate for full acceptance.
Restore locked dependencies with `dotnet restore Tern.slnx --locked-mode`
if needed. See `README.md`, `docs\development.md`, `docs\releases.md`,
`docs\privacy.md`, `docs\PERFORMANCE.md`, and
`docs\BEGINNER_REVIEW_VALIDATION.md` for architecture, commands and limits.
`tools\BuildRelease.ps1` produces a local candidate and refuses existing
output directories; inspect its arguments and choose new paths before use.

The four original-fixture Desktop methods excluded in the prior authorized
batch were:

- `Tern.Desktop.Tests.Question35SampleTests.Supplied_workbook_search_keeps_all_results_and_current_match_across_modes`
- `Tern.Desktop.Tests.Question35SampleTests.Supplied_document_switches_Source_Split_Reading_without_parser_cancellation_or_source_changes`
- `Tern.Desktop.Tests.Question35SampleTests.Superseded_sample_renders_cannot_replace_the_latest_edited_document`
- `Tern.Desktop.Tests.RenderingCorpusModeTests.Every_original_corpus_path_preserves_source_and_preview_across_window_modes`

These are exclusions, not successful tests. `tools\automated-test-filter.txt`
contains a broader documented gate with other exclusions; its results must
also be described as filtered, not as full-suite or native acceptance.
