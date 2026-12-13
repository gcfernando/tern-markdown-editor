# Performance scope

Opening a document reads its content up to a 64 MiB per-file safety ceiling. This is not a responsiveness guarantee, and **1 GB editing is unsupported**. Restoring a session or named workspace keeps tab descriptors and loads a bounded eager subset, prioritizing the active document; other tabs load on selection or explicit retry. Online-only files are not automatically downloaded. Restored clean, unedited buffers can be deferred again under a 16-tab/128 MiB estimated admission policy; unsaved buffers are not evicted. The estimate is not a measured total process-memory ceiling. Preview has smaller source/node/depth/time budgets; workspace scanning has a separate default per-file ceiling. See [known limits](user-guide.md#known-limits).

## Run benchmarks

From the repository root with the pinned SDK:

```powershell
dotnet run --project tests\Tern.Benchmarks -c Release -- --quick
dotnet run --project tests\Tern.Benchmarks -c Release
```

The benchmark console writes results under `%TEMP%\tern-benchmarks\`, replacing the previous report there. `results.json` includes each raw timing sample and, where measured, process-wide managed-allocation deltas; these include concurrent work and measurement overhead, not just allocations attributable to the named operation. The Markdown report includes allocation percentiles. Single observations without allocation samples are marked `-`. Record commit, SDK/runtime, CPU, RAM, storage, Windows version, input composition and size, repetitions and cold/warm conditions. Do not run benchmarks concurrently with builds or test suites, or compare unlike input sizes or a source build with a different packaged configuration without qualification.

## Interpret results

This page supplies reproducible commands, **not current measured timings**. Historical changelog references to startup proxies or earlier test counts do not establish performance for this snapshot. A parser/renderer microbenchmark does not establish editor typing latency, scrolling, total process memory, live resource latency or installed startup behavior.

Native acceptance should include representative local notes, tables, diagrams, images and large documents below the supported ceiling, together with warnings/truncation behavior. Use local synthetic assets to separate document work from network latency. Preserve raw output when reporting a regression.

## November 2026 changes

Workspace opening shares a fresh scan with indexing. Existing-file saves and ordinary watcher changes preserve tree topology, while membership changes and watcher overflow still rescan. Pending watcher events coalesce; unsaved link-graph work runs in a debounced background queue. File reads recheck their size before allocation, and physical-path validation still checks reparse points.

Source highlighting reuses line states until a changed fence/front-matter state propagates. Document analysis serializes work per tab; document analysis, task scanning, workspace indexing and link-graph parsing share an estimated 128 MiB weighted transient admission budget and 2–4 worker slots. A single oversized item is admitted alone, and completed index batches release their reservations before the next batch waits. This is not a measured process-memory ceiling: retained results, some reads, other parsing paths and runtime overhead are not fully accounted for. Fitting smaller reservations may bypass a larger waiter, so fairness and foreground priority are not guaranteed.

Automatic document analysis pauses above 4,000,000 characters; Source stays editable and saveable, and **Run full analysis** explicitly analyzes the complete current revision. Editing again pauses it. Dirty-state equality verification still runs when required. Outline, Links, tags and counts identify unavailable analysis rather than presenting partial results as complete. Preview builds cancel obsolete model construction and are deferred in Source view. Parsing observes cancellation between supported block boundaries, but a long individual block is not interruptible and cancellation is not a hard deadline. Large merges use an 8 MiB trace budget and fall back to broader changed regions conservatively.

For an open buffer, workspace links and Tasks can reuse the complete analysis of the same session, text revision and Markdown profile. Search overlays reuse it only when already available; an earlier search parses independently rather than waiting on the editor. Preview retains its separate source and rendering budgets and never substitutes a truncated model for complete analysis. The `Tern.Markdown` meter's `tern.markdown.parse` counter records parser invocations without document content or paths; it is a count, not a latency or memory measurement.

Git comparison resolves the repository and reads the requested committed file without scanning the worktree status first. Repeated status polls keep at most 128 ordinary repository identities for up to 30 seconds; marker and local configuration metadata are checked on a worker, and a changed marker discards the result and retries. Linked worktrees and reparse-point markers or configuration files resolve their identity on every poll. Status itself is never cached. The `Tern.Workspaces.Git` meter's `tern.git.process` counter records started Git processes by operation (`rev-parse`, `status`, `ls-tree`, `show` or `other`), without paths or document content. It measures process counts, not latency or CPU.

History deduplication reads the newest saved version; browsing verifies all opened versions. Workspace-content searches in both the picker and Library run on bounded workers regardless of workspace size; superseded queries are canceled and previous same-workspace results remain inert while updating. SQLite reads receive interruption and progress cancellation, although a blocked operating-system I/O call is not a hard deadline. Recent file/workspace availability and workspace-name probes also use two bounded workers and timestamped hints; operations revalidate their targets. Linked-image availability and opening probes use a shared two-worker limit and reject superseded permission or document state. Linked-image grant persistence and the compatibility broken-link path still perform synchronous storage work. Clipboard PNG encoding and recovery discovery run off the UI thread.

PDF and print SVG export prepare XML and encode PNG on the export worker. Control creation and bitmap rendering remain on the UI dispatcher in separate background-priority operations; one complex operation can still block a frame. A process-wide admission slot bounds concurrent worker-export raster targets to one, with a 16,000,000-pixel limit per target. The in-process `Tern.Desktop.SvgExport` meter records dispatcher callback durations and raster pixel counts without paths or document content; it sends no data itself. Pixel count is not total native memory, and these metrics do not establish native input-to-paint acceptance.

URL import uses at most four dependency transfers, aggregate bundle admission, and a two-minute operation deadline. Online tabs use disk-backed immutable assets instead of retaining all compressed asset buffers. Startup cleanup expires superseded snapshots older than seven days while file leases protect open snapshots across processes. Current snapshots are retained; this is not a global cache disk quota.

Writing requests can reuse successful checks for up to 30 seconds with the exact configuration and a credential fingerprint. Connection changes and failures require another check. HTTP transport pooling reuses connections without shared authorization headers or cookies. Supported writing, Help and initial Explore requests can show bounded, explicitly incomplete streaming output; only completed responses can reach normal review or report checks. Provider compatibility and live latency have not been established by the synthetic streaming tests.
