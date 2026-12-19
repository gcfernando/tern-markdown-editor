# Feature inventory and validation

## Help Center review for 1.0.8 development

### December 19 writing and setup update

The default registry now provides **426 installed articles** covering **139 commands** and **106 Controls and tools guides**, among other topics. The 13 additional workflow guides cover installation and repair, optional uninstall cleanup, the start screen, disabled formatting commands and nine Math Studio tasks. The Math Equation command has its own guide.

`HelpInteractionTests` checks all **457 control labels and search phrases** in both local Help paths. It also checks ten questions about setup, writing and equations, including “What does $$ do?” and “Why is Insert equation disabled?”. These checks compare the first reference result and the first step returned by offline Ask & learn. They do not measure the accuracy of online answers.

### December 18 baseline

The installed catalog was inspected with the default command registry. A topic can cover several controls, such as the Open, Done and All task filters. These counts describe the catalog and its connections to the application.

| Area | Scope checked | Evidence |
| --- | --- | --- |
| Article completeness | 412 articles with a description, prerequisite, steps, expected result and troubleshooting advice | `FeatureHelpTests` and `HelpCoverageTests` check the installed catalog. The review filled missing result and troubleshooting fields on 85 earlier articles. |
| Commands and preferences | 138 registered commands and 67 setting definitions | `FeatureHelpTests` checks current bindings, explicit command instructions and the correspondence with configurable settings. `GuideCatalogIntegrityTests` checks menu routes and shortcut references. |
| Smaller controls | 93 workflow articles, including tab menus, task filters, document status, reading controls, report review and connection setup | `HelpCoverageTests` reads all 308 declared Click bindings in MainWindow.axaml across 88 handlers. It resolves command tags, context help targets and the guide mapped to each remaining handler. It also checks the first search result for normalized control labels. |
| Dialogs and control names | 27 dialog guidance categories and 402 control labels and search phrases | `HelpInteractionTests` checks each guidance category for steps and tips and requires a search example for every Controls and tools article. For each phrase it checks the first reference result and verifies that the local Ask & learn answer contains the intended guide’s first step. |
| Learning | 18 beginner lessons and 17 additional tutorials | `BeginnerGuideTests` covers both themes and compact navigation. `HelpCenterTests` checks progress after reading settings back from disk, menu discovery without invocation, context guidance and an unchanged source document. |
| Answer quality | Installed retrieval and follow-ups | `GuideQuestionTests` checks expected first results and required answer text. `HelpCenterTests` compares the offline reference and question picker for small tasks. Provider tests use controlled responses. |

The review corrected the old Inspector History instructions. The current Inspector has Outline, Links and Details. Viewing Git revisions requires a tracked file, accessed through File → History and recovery. Checklist instructions now include the Markdown style requirement, direct editing of the task marker, the alternative menu action and saving.

The December 18 Release runs passed 208 of 208 selected application tests and 330 of 330 selected desktop tests. The builds reported 12 and 38 warnings respectively, with zero errors. All 402 of 402 label and phrase checks passed. The desktop run included 40 of 40 existing question and paraphrase cases with the expected first result and required answer text. An additional 25 of 25 small-control queries returned the intended topic first in both reference search and the question picker. These are regression sets, so their scores do not estimate accuracy for arbitrary user questions. The Help Center tests covered 100%, 125%, 150%, 175% and 200% interface scaling.

The discarded-drafts regression test caught a search result that omitted the effect of the filter. “Clear discarded drafts” now opens the command guide explaining that clearing also removes hidden entries.

### Secondary controls and conditional actions

The second review added 26 of the 93 workflow articles. It compared control labels, prompt choices and input handlers with the installed catalog. These examples identify the implementation behind the instructions.

| Area | Source checked | Example searches |
| --- | --- | --- |
| Tab strip and Library | `MainWindow.Tabs.cs`, `MainWindow.ContextMenus.cs`, `MainWindow.LibraryActions.cs` | Middle click tab, Double click tab bar, Library Delete key |
| Editing and navigation | `MainWindow.Commands.cs`, `InsertTableWindow.cs`, `InsertLinkWindow.cs`, `MainWindow.Knowledge.cs` | Shift+Insert, Ctrl+Alt+Enter, Table dimensions, Search headings, Forget saved search |
| Native Reading | `RichTextBlock.cs`, `ImageView.cs`, `DiagramWindow.cs`, `BlockFactory.cs`, `ViewControls.cs` | Tab through links, Fit image, Readable size, Copy all source, Toggle details |
| Files and recovery | `DesktopDialogs.cs`, `MergeWindow.cs`, `RecoveryReviewWindow.cs`, `Startup.cs`, `ResetWindow.cs` | Save my copy, Rebuild result, Replace open original, Delete damaged files, Session restore list |
| Export and shortcuts | `ExportWindow.cs`, `ShortcutsWindow.Editor.cs`, `ShortcutsWindow.cs` | Document language, PDF margins, Shortcut recorder, Inactive shortcuts |
| Connections and Explore | `AIConnectionsWindow.cs`, `MCPConnectWindow.cs`, `KnowledgeAssistantPanel.Task.cs`, `ExploreRetainedTasksWindow.cs` | Connection settings JSON, Run once, Decide later, Retry saving |

The label checks found that normalizing “Retry saving” to “Retry save” returned instructions for a document instead of a kept Explore task. The two labels now have separate results. “File changed on disk” opens the existing troubleshooting guide. Individual conflict actions such as “Save my copy” lead to the decision steps.

The binding inventory covers declarative main-window clicks. Secondary dialogs, dynamic menu items and keyboard interactions were reviewed separately. A mapped handler or a populated article alone cannot establish that every variation works on a native desktop. Live provider accounts, physical printers and an independent end-user study remain outside this check.

## Earlier review

This records a previous review of Tern 1.0.5, not a certificate of stable-release acceptance. The current unreleased development version is 1.0.8. See the repository `handover.md` for its status and remaining work. Historical changelog counts must not be reused as results for a new source/package snapshot.

## Source understanding

The documentation review structurally inventoried 482 authored source, test and script text files (103,011 lines at the review's starting snapshot), decoding the full text and indexing declarations, test names and documentation references. Binary/generated material was separately identified. Targeted semantic reads covered startup, commands, beginner lessons, file/save/recovery flows, workspace scanning, rendering/resource budgets, exports, settings, credentials, URL/image requests and optional AI/MCP/Copilot adapters.

That is broad source coverage plus targeted detailed review, **not** a claim that every line received an independent correctness or security audit. Later helper and application fixes can change the counts. Repository test-fixture Markdown remains input data and was not rewritten as product documentation.

| Feature area | Source/test evidence | Remaining boundary |
| --- | --- | --- |
| Beginner lessons and commands | Lesson catalog, practice text, command registry and headless flows | Physical keyboard, focus and assistive technology |
| Saving, external changes and recovery | Filesystem/domain/app tests and transaction/recovery code | Real filesystems, concurrent editors and backup practice |
| Preview, diagrams and resources | Rendering/preview/security tests and bounded native renderers | Untracked external corpus and representative large/hostile inputs |
| URL import and images | Guarded loaders, bundle logic and local fixtures | Real network/offline environments; complete cached assets |
| AI/MCP and credentials | Protocol fixtures and explicit request/credential code | Live services, entitlement, retention and installed CLI compatibility |
| PDF/HTML/text/print | Export tests, readiness and native text-print implementation | Actual glyph coverage, printers and output inspection |

## Automated gate and external cases

The current checkout contains acceptance tests that need inputs unavailable on clean hosted runners. The reproducible workflow reads five explicit clauses from `tools/automated-test-filter.txt`, excluding eight cases:

| Excluded group | Cases | Required environment/input |
| --- | --- | --- |
| `Tern.Desktop.Tests.NativeRecycleRestoreTests` | 2 | Interactive Windows Shell/recycle-bin restore |
| `Tern.Desktop.Tests.RenderingCorpusModeTests` | 1 | Original corpus and generated rendering inventory |
| `Tern.Desktop.Tests.Question35SampleTests` | 3 | Supplied workbook or original question 35 fixture |
| `Tern.PreviewView.Tests.CorpusValidationTests` | 1 | Original corpus or generated rendering inventory |
| `CorpusLocalAssetTests.Every_corpus_image_records_actual_native_load_or_explicit_policy_block` | 1 | Original corpus images and generated rendering inventory |

These tests remain available in an unfiltered run when their prerequisites are supplied. The bundled offline remote-image fixture, general rendering/image coverage and the synthetic scrollbar case run in CI. Exclusion is not a pass, and the filtered gate is not the full unfiltered suite. The package manifest records the same class and method exclusions as the filter.

The native Windows recycle/restore case passed on 2026-11-21 using only its GUID-named synthetic file, including in the complete unfiltered run before the eight original-input cases were removed. The missing original corpus/sample inputs remain unverified. A previous offline disposable Windows Sandbox also passed actual MSI installation, installed-payload hashes, native edit/save/forward/restart for installed/portable/standalone forms, and uninstall while preserving unrelated synthetic Markdown registrations. These results do not establish current-package acceptance or unexecuted DPI, physical input, screen-reader, clipboard or printer acceptance.

This page does not assert that a pending run succeeded. Use the [workflow run](https://github.com/gcfernando/tern-markdown-editor/actions/workflows/release.yml), its TRX/evidence artifacts and package manifest for the exact source commit, test totals, exclusions and smoke results. Record genuine failures and fixes rather than changing a valid assertion solely to obtain a green result.

## Native and release acceptance

Still verify actual clipboard/file-drop payloads, physical printing, multiple DPI/scaling layouts, keyboard/screen-reader behavior, clean extracted startup, installed offline local-only editing, attachment portability and representative performance. Signing status remains unsigned.

Screenshots supplied under `docs/images/` document the visible interface, not successful testing of every shown feature. The [practice note](practice/practice-note.md) mirrors the built-in practice text and contains no remote image. The [beginner guide](BEGINNER_GUIDE.md) explains how to use it safely.

The [current GUI task guide](gui-tasks.md) documents the implemented controls and synthetic screenshots. Native screen-reader, physical-DPI, printer, clipboard and clean-machine startup checks still require verification on Windows.

## December 14 desktop corrections

The 1.0.7 candidate has regression cases in `DecemberIssueTests`, `DecemberFormattingRegressionTests`, and `MCPProcessTransportTests`. The updated menu, help, authoring, library and overlay cases cover existing entry points for the changed workflows.

| Screenshot or workflow | Direct automated evidence | Remaining acceptance |
| --- | --- | --- |
| MCP configuration | Headless Azure DevOps template setup, credential serialization and a local subprocess exchanging initialization and discovery messages | Sign in with an actual Azure DevOps organization. Hosted OAuth and legacy standalone SSE are unavailable. |
| AI setup, Open URL, Activity, Insert link and Learn | Headless footer placement, URL actions and errors, Activity details and filter, keyboard link insertion and guide button state | Review contrast and focus with Windows assistive technology. |
| Inspector and Reading, Split and Focus views | Headless inspector row allocation and Reading pane bounds. The native browser host also listens for HWND position changes to update WebView2 bounds. | Exercise Win32/WebView2 preview with the reported README, window resizing and a mixed-DPI setup. |
| Online file opening | Stubbed URL load from the Library's file action, including a cache write failure | Reopen the reported live file and confirm asset warnings in Activity. |
| Format commands and menus | Keyboard task toggle with stable Source line heights, menu and typed code fences, JSON formatting, table formatting, menu paths and Undo | Review formatting for languages that require a connection-assisted suggestion. |
| Windows .NET error dialog at 17:14 | The recovery test host recorded an unhandled missed-checkpoint exception during the persistence run. It now exits with a failure code and reports the cause to the test runner. A regression case supplies a missing fixture input and checks the exit code and diagnostic. | Rerun the original checkpoint case where atomic file replacement is available. |

The Release solution build succeeded using Visual Studio MSBuild, with compiler and analyzer warnings. Direct `dotnet build` hit the workspace sandbox's compiler pipe restriction. The focused run passed 287 checks, including the Beginner Guide, source-configuration audit and the new test-host exit regression. A separate connection run passed 45 checks. An offline audit finding in the browser's namespace literals was corrected and all 10 offline audit checks passed on rerun. The repository metadata check passed.

The broader runs before the follow-up passed 3,297 of 3,391 non-desktop checks and 298 of 313 core unit checks. Failures included restricted file replacement, named pipes and symbolic links. The updated persistence run passed six of seven checks. The case that reached the dialog in the earlier run now returned a permission diagnostic and exit code 1 without an unhandled exception. The save still could not reach its replacement checkpoint in this environment.

Run logs are under `artifacts/december-issues`. This was a build and test candidate. Packaging, Windows publisher checks and live service sign-in remain outside the evidence recorded here.

## December 14 follow-up and Windows limits

`Screenshot 2026-12-14 173300.png` shows a Windows breakpoint (`0x80000003`) from `msedgewebview2.exe`. Both dumps from isolated HTML-note launches show that same exception in `msedgewebview2.exe` at module offset `0x1b9684` and record `CreateNamedPipe: Access is denied. (0x5)` in Edge Crashpad's exception handler. Tern now opens notes with native Reading layout. WebView2 starts only after the user enables **Use browser layout for HTML** in Reading Options for that session. If the browser or main renderer reports a failure, Tern releases it, keeps the native preview visible and offers **Retry browser layout**. A regression covers startup state and the failure/retry path. Browser rendering after explicit opt-in still requires an interactive desktop where Edge can create its pipe. Dump summaries are in `artifacts/full-acceptance/platform`. [Microsoft WebView2 process failure events](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/process-related-events)

| Check | Evidence in the managed Windows session |
| --- | --- |
| Existing-file atomic replacement with backup | A separate .NET probe returned access denied (`0x80070005`). The destination retained the original synthetic bytes, the staging file remained, and no backup was created. The persistence crash-host case could not reach its post-replacement checkpoint. |
| Same-user named-pipe connections | An independent server opened its pipe, but the same-user client received access denied (`0x80070005`). Single-instance forwarding remains pending on a Windows desktop with normal pipe access. |
| Symbolic links | A standalone creation probe returned privilege not held (`0x80070522`). No system policy or Developer Mode changes were made. |
| Native startup, focus and UI Automation | The native-first Release build opened a synthetic HTML note, completed startup, and wrote the matching SHA-256 to its isolated session. It created no WebView2 profile or crash dump. On this desktop, the process's default window handle sometimes pointed to a Windows input overlay. Selecting the owned Tern main window exposed 116 automation elements, including the Markdown editor. The foreground handle was `0`, so no physical keyboard input or WebView2 geometry was verified. |
| Native layout and language picker | The native layout probe moved and resized Reading + Focus across three displays with effective 120 and 144 DPI. Reading Options stayed inside the window and the automation tree exposed the synthetic preview text. The editor was exposed in Split and hidden in Reading and Focus. The probe opened the language dialog but could not select JSON in the expanded language control. Headless checks covered both language-picker entry points. Physical keyboard navigation and WebView2 geometry remain pending. |
| Disposable installer host | Windows Sandbox failed to write a guest marker. Its local management endpoint returned an authorization failure. Installation, upgrade, uninstallation and package-form checks remain open. |
| Live Markdown URL | The managed session's proxy did not connect to `raw.githubusercontent.com`. The single-activation and unwritable-cache cases passed against deterministic HTTP fixtures. Live URL import remains pending. |
| Permitted Windows rerun | The command approval service rejected the request for execution outside the sandbox before the test command ran. The OS probe output and test logs are under `artifacts/full-acceptance`. |

Two follow-up assertions now reflect the implemented contracts. The menu inventory still checks the exact set of commands kept outside the menus, including the three requested removals, and checks that Reference Pane remains available by command. The analysis test checks the process-wide worker limit of one fewer than the available logical processors (at least one), the actual peak against that limit, and the 128 MiB byte budget. The focused worker-limit and 2,000-note retrieval run passed both cases. Retrieval p95 was 1,810 ms against the original 2,000 ms threshold. The earlier concurrent run measured 2,137 ms and failed that threshold. Preserve both measurements in the release evidence.

The original external rendering inventory and workbook were unavailable. The checkout includes a bundled corpus and sample workbook. The unfiltered run exercises these fallbacks where the test supports them. Reproduction against the original external files remains pending.

The local 1.0.7 test executable is under `artifacts/full-acceptance/snapshot-candidate/Tern.Desktop/bin/Release/net10.0-windows10.0.19041.0`. `Start Tern 1.0.7 Test.cmd` in the evidence directory uses an isolated persistent test profile. The clean Release build recorded 33 analyzer warnings and zero errors in `snapshot-build.log`. The WebView2 test reference no longer imports unused WPF and WinForms wrappers. The changed MCP and provider helpers use the analyzer-recommended parameter order and result type, and the changed desktop test assertions use the appropriate xUnit assertions. Remaining warnings are visible in the build log. Binary hashes and the exact list of eight test assemblies are recorded alongside the build. The unsigned executable is a local testing build. Release packages have no acceptance evidence for this snapshot.

The focused run on that executable's source snapshot passed all 45 December workflow, workspace alignment, command surface and MCP subprocess tests (`snapshot-focused.trx`). In the native application, UI Automation opened a synthetic JSON note and invoked **Format → Format Code Block**. The editor displayed the formatted JSON with the original fences, and the fixture on disk retained its SHA-256 (`snapshot-native-format/result.json`). The independent edit probe changed live text and invoked Save. Save did not replace the backing file within 30 seconds in the same environment where direct replacement returned access denied. A separate restart against a copy of the isolated profile displayed Recovery Review. Invoking **Restore as unsaved copy** returned the exact unsaved editor text and preserved the original file's SHA-256 (`snapshot-native-recovery/result.json`). Successful replacement, forwarding and installer lifecycle remain open.

A separate native session confirmed that the Offline Mode toggle was on, loaded a local note and retained the exact UI Automation edit (`snapshot-native-offline-confirmed/result.json`). Two shortcut assertions in the unfiltered desktop run still expected a Reference Pane menu item and a unique **New document** button across the entire window. The tests now verify the numeric Reference shortcut without a menu item and inspect the tab strip's own add and close controls. All 10 shortcut checks passed on rerun (`shortcut-confirmation.trx`). These follow-up edits changed tests only.

The current snapshot's independent run of all six platform assemblies recorded 2,360 executed, 2,322 passed, 38 failed and zero unexecuted (`snapshot-platform-suites.trx`). The solution run's App assembly separately reported 1,280 passes and 67 failures. It passed the corrected worker-budget check and the original 2,000-note retrieval limit. A previous unfiltered run across seven non-desktop assemblies recorded 3,707 executed, 3,595 passed, 112 failed and zero unexecuted (`current-seven.trx`). The failures include the confirmed storage and pipe restrictions and timing failures. An initial desktop run measured 122.5 seconds to open 1,000 documents against a 120-second limit. Keep the timing assertion and verify it on a representative interactive machine. The same run failed the direct Windows spell-provider check with `0x80070005` and both native Recycle Bin checks. There were no filters in the eight-assembly `snapshot-unfiltered.log` run. The focused run is separate from that full-solution result.

## December 15 screenshot follow-up

| Area | Evidence |
| --- | --- |
| Code block picker and paging actions | Headless tests exercised language browsing, matching aliases to display labels, writing and reading preferences, keyboard shortcuts, and paging in the picker and Library. Markdown tests covered canonical fence identifiers. |
| Write with AI | Synthetic providers exercised local credential validation, unavailable commands, provider failures and a successful explicit recheck. Windows network state and provider retry deadlines refresh command availability. The first provider response or an explicit check establishes remote health for a locally valid connection. |
| Independent MCP | Tests loaded an MCP profile alongside an unreadable API store and checked live add and removal. Protocol fixtures exercised the no-writer path, explicit consent, read-only admission and literal reply rendering. |
| Workspace rules and settings | Tests covered settings persistence, invalid expression feedback, legacy globs, regex order and negation, folder matching, and scanner and watcher admission. The workspace scan run excluded one existing symlink test after Windows refused the required privilege. |
| Error help | Headless checks covered the shared status row in the API and Copilot wizards, including compact geometry, multiline wrapping and the help action. |

The Release projects were compiled from the checked-out source using Roslyn and Avalonia's XAML build target. The workspace-local runner supplied compiler arguments from MSBuild after the standard .NET SDK build hit a named-pipe denial. Logs and the modified-file list are under `artifacts/issue-verification`. The app and test copy of the desktop assembly matched by SHA-256. The final focused run passed 28 desktop, 51 application and 34 workspace checks. The version reported by the unsigned executable is 1.0.7.

A broader desktop run passed 197 checks before the final fixes to provider status classification and Settings reset. The separate 369-case writing regression run recorded 364 passes, four failures and one skipped case. The formatting review and Settings reset cases passed on the final focused rerun. Two cases still fail on the final candidate. Editing a reopened report can clear the new recommendation, and the memory soak stops when saving a file returns false. Live provider sign-in and interactive Windows accessibility remain open for this candidate.

## December 15 error-help follow-up

The dotnet.exe dialog shown at 08:47 matched a test-runner log timestamp of 08:47:06. That log records that the installed VSTest console needed System.Runtime 11 while a diagnostic command forced runtime 10. Run that console with its own runtime configuration. In the managed environment, the Visual Studio test runner or the desktop tests’ executable can run the relevant checks without that override.

On the updated 1.0.7 candidate, 130 desktop tests and 52 application tests passed. The desktop checks covered the API wizard footer at compact and wide sizes, Copilot reasoning help, exact diagnostic text in Ask & learn, offline recovery steps, readable Activity failures, and Settings help navigation. The application checks exercised every registered setting’s guide, preference persistence, and legacy settings. The managed build used the same workspace-local compiler route as the preceding screenshot candidate. Native Windows accessibility and live provider sign-in remain open.

## Run full acceptance on an interactive Windows desktop

Open PowerShell 7 at the repository root in an interactive Windows session with the .NET SDK from `global.json`, Python and Edge WebView2 Runtime. Run `pwsh -File .\tools\TestFullAcceptance.ps1`. Keep the desktop unlocked and leave the synthetic Tern window in the foreground during the native checks. The script runs locked restore, a Release build, the unfiltered solution tests and the native reading and editing probes. It uses separate profiles and new synthetic notes. It records build and test logs, TRX files, the application hashes, and the status of each stage under `artifacts/acceptance-…`. Return `summary.json`, `regression-totals.json`, the TRX files, and the `reading` and `editing` evidence. If a stage fails, keep its log with the evidence. A failed stage or a missing TRX case leaves the corresponding gate open.

Use the built candidate in an isolated profile for these manual checks. Record the Windows and WebView2 versions, monitor scales, the tested shortcut or control, and the actual result for each check.

1. With an HTML-containing note, use **Ctrl+2** for Split, **Ctrl+3** for Reading, **F8** to enter Focus and **Esc** to leave it. Confirm the note opens in native Reading first. Then enable **Use browser layout for HTML** in Reading Options. Resize from wide to narrow and move the window between displays set to different scale values. Check that the preview fills its pane, follows the window and stays aligned with Reading Options. Record mixed-DPI verification as pending if only one scale is available. If Windows shows an Edge WebView2 breakpoint, record the code and confirm the note is still readable in native Reading view. An explicit retry is available from Reading Options.
2. Use **F6** and **Shift+F6** to cycle regions, then **Tab**, **Shift+Tab**, **Enter**, **Space** and **Esc** to exercise menus, the language picker, AI Connections, Activity and link dialogs. Confirm focus remains visible and returns to a sensible control when a dialog closes. Check announced labels, state and error text with Narrator or the target screen reader.
3. Open a public raw Markdown URL using **Open URL**, then activate its file action from the Library once. Verify the note appears in a tab with one activation. Check download and attachment messages in Activity. Use only a public or synthetic test URL in evidence.
4. In a synthetic note, toggle a task from inside its text, format an irregular Markdown table, and insert a JSON fence both through the Format menu and by typing three backticks in Source. Format a fenced JSON object and undo the edit. Confirm the caret, highlighting and text remain correct.
5. In a disposable Windows VM or Sandbox, start with a trusted previous installer and synthetic Markdown files outside the installation directory. Record hashes for the fixtures. Install and launch the previous version, edit one note, and create unsaved changes in another. Upgrade to the approved candidate, check saved bytes and recover unsaved edits, then uninstall and verify the notes and an unrelated Markdown association are preserved. Record installer output, version, application startup and fixture hashes at each step. Run the portable and standalone candidates from fresh directories, including with networking disabled. Edit, save, reopen, forward a second launch and restart with unsaved edits in both forms. Keep generated evidence in a dedicated output folder and use the read-only mapping for candidate packages. Current 1.0.8 lifecycle verification requires approved candidate packages and a working disposable desktop.

Live Azure DevOps MCP sign-in remains pending because no dedicated test organization is available. Local transport fixtures cover process startup and protocol operations. Keep credentials and device codes out of all evidence.

## December 15 status and recovery-help follow-up

The status bar displays three Activity counts for errors, warnings, and informational outcomes including successes. Completed entries are counted until dismissed or removed by the existing history limits. Running work has its own indicator. Full messages and recovery actions are available from Activity. The Default code block language card was removed from Settings. The per-block picker starts at Plain text and still accepts search or Browse. Older saved preferences round-trip for compatibility.

The installed recovery topic covers locating the exact metadata file, access and file-lock errors, preserving the original, recovery with or without a backup, and verifying AI or MCP afterward. The same topic is available from the offline guide and contextual Ask & learn. When explicitly sent, the saved-connection question offers the relevant installed topic to the provider and falls back to local steps if the response does not confirm it.

The 1.0.7 Release application and both test projects built. The six desktop suites recorded 151 passing tests in `status-help-desktop-final.xml`. Two additional mocked provider cases passed in `status-help-focused.xml`. The focused run also tested severity and dismissal at 650 and 1100 pixels and opening the same installed reference from the error wizard. The guide-question cases check a provider-format error and an MCP permissions paraphrase against their installed topic. These cases are targeted regressions, with no live provider call.

The App run recorded 39 passes and one post-save indexing timeout in `status-help-app-final.trx`. Two existing desktop UI-refresh assertions that require a successful save also failed in a broader run, which was stopped after it stalled. A separate Windows File.Replace probe in this workspace returned Access denied while leaving the original test file intact. Native file replacement, live provider behavior, and installer acceptance remain open.

## December 15 window and recent-file follow-up

The 1.0.7 solution built in Release on Windows build 26200 using .NET SDK 10.0.404. Locked restore completed from the package cache. NuGet vulnerability-data requests were unavailable. The final build reported 72 warnings and zero errors. The focused run passed 99 desktop tests and 14 application tests. Repository metadata checks passed.

| Area | Verification |
| --- | --- |
| First-open focus | Headless tests opened Reset Tern and Learn Tern without an initial focus outline and verified that keyboard focus still shows an outline. Reset viewport checks used 100%, 150% and 200% interface text scales. |
| Tab context menu | Headless tests checked the requested action order and separators, path copying and reveal, close scopes and cancel behavior, and reopening through Go. Git review used a synthetic local repository. |
| Open Recent | Headless tests checked the three menu actions and the empty states. The separate window was exercised with 10,000 synthetic references, bounded row realization, error and warning labels, filtering to the last entry and opening it with a click. A separate case opened a real synthetic Markdown file through More. |
| Discarded drafts | Headless tests covered canceling and confirming the clear action, disabling the menu afterward and keeping open work, the saved file and the recent-file reference. Application tests covered protected seven-day copies and reopening as a separate draft. |
| Help | Installed search and Ask & learn guide selection returned the updated recent-file and draft workflows. The website source and beginner guide include the same commands. |

Broader runs during development also reported failures in save-dependent cases and existing settings-help expectations. Native Windows appearance, assistive technology, live cloud availability, live provider replies and installer verification remain open. No distribution package was built for this follow-up.

## December 15 Help catalog and SDK audit

The source inventory read 452 application and UI source files across all 11 application projects. The Help checks cover 309 installed features, settings and tutorials, including search by name, unique IDs, command coverage, menu routes and displayed shortcut assignments. All 107 application catalog and Settings navigation checks and 240 desktop regression tests passed. The online beginner guide now covers all 18 installed lesson topics. A local-link check found no missing targets across the current user, beginner, GUI, privacy, AI setup and development guides or the documentation index and README. The check also verified 19 local Markdown anchors.

The audit corrected Settings Apply and shortcut-editor instructions, actual Learn Tern tab names, the code block language picker, read-only Git comparison, and AI connection setup and Help privacy instructions. The online source includes table-column, template and workspace-search lessons. Existing release notes and illustrated historical guides were retained.

The installed system host offered SDK 11.0.100. The checkout already specified a workspace SDK path in `global.json`. A local junction at `.runtime/dotnet` exposed the existing SDK 10.0.404 to that path. The default CLI and Visual Studio 18 MSBuild resolved SDK 10.0.404, including design-time evaluation of all 21 projects. The Release solution build succeeded with 12 warnings and zero errors in the final incremental application build. The SDK pin and application version remained unchanged.

Website deployment and live provider requests remain outside this verification.
