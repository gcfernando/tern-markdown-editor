# Privacy and network access

Local Markdown editing does not require an account, activation service or telemetry account. Tern nevertheless has specific network-capable features: remote images, explicit URL import, optional AI/MCP requests and an optional installed Copilot CLI. This page describes implementation boundaries, not a completed independent privacy/security audit. Use [SECURITY.md](../SECURITY.md) for sensitive reports.

## Local data

Your notes remain ordinary files at the locations you choose. Attachments and linked files may live beside them or elsewhere. Saved-text history, workspace/session state, recovery checkpoints and indexes can contain document text, paths or writing context; treat backups and shared machine accounts accordingly.

| Data | Default location |
| --- | --- |
| Settings and connection metadata | `%APPDATA%\Tern` |
| State | `%LOCALAPPDATA%\Tern` |
| Recovery | `%LOCALAPPDATA%\Tern\recovery` |
| Search indexes | `%LOCALAPPDATA%\Tern\index` |
| Saved AI credentials | Windows Credential Manager |

`TERN_DATA_ROOT` redirects file-based state to separate `settings`, `state`, `recovery` and `index` directories. It does not relocate Windows Credential Manager. Back up notes and important state before cleanup; clearing recovery can remove the only recoverable copy of unsaved work. Removing an application or profile directory does not automatically remove saved credentials.

Version history keeps a copy of the version already on disk when you first save over it, so it can contain text that predates your edits. Deleted-file history stays on disk for 30 days and is size-capped by a setting. Optional diagnostic logging (environment variable `TERN_DIAGNOSTIC_LOG=1`, off by default) writes `diagnostics.log` in the state folder with UTC times, status severity, exception types and method-only stack traces. It excludes status/action text, exception messages, document content, credentials and stack source-file paths. The current log rotates at 512 KiB with one previous `.old` log. An unavailable log does not interrupt normal feedback. Remove the environment variable before launching Tern to stop logging. Reports explicitly copied from the error banner are different: they include error messages and may include paths or other sensitive context, so inspect them before sharing.

## Protected secondary copies and Private workspaces

New saved-text History, recovery checkpoints and seven-day discarded-draft copies use Windows **DPAPI CurrentUser** protection. They can be unlocked by processes with that Windows user's authority; this is not protection against the signed-in user or a replacement for encrypted notes/backups. File names, origin paths and workspace/session metadata are not encrypted. Older plaintext copies remain readable and are not bulk-encrypted automatically. Clear their history explicitly when needed.

Recovery coordination can leave up to 256 empty gate files in its data directory. They contain no document text or paths. Fingerprints used to recheck unreadable files are kept in memory for the review, not written to those gates.

Use **File → History and recovery → History Privacy → Change Workspace Privacy…** to mark a named workspace Private. The confirmation explains that source notes remain ordinary, unencrypted files. Save or close dirty workspace notes first. The workspace reopens, removes associated History/recovery/discarded copies and its previous index, and uses an in-memory search database with memory-only SQLite temporary storage. Future History, recovery and Don't save copies are suppressed, including associated untitled drafts after switching away. Private notes have no crash/Don't save safety net.

Search rebuilds use a temporary replacement index alongside the normal local index. It can contain note text. Tern removes it after rebuilding and checks for abandoned replacement files when the normal workspace opens again. Files still in use or inaccessible are kept and reported. Making a workspace Private also removes its recognized abandoned replacement files; if cleanup fails, Tern reports that it is incomplete. Private workspaces rebuild in memory instead.

**Clear History for This File…** and **Clear History for This Workspace…** permanently remove associated saved versions, including recycled versions; they never delete source notes. Cancel is the default. Unknown metadata, unreadable recovery copies and permission/link failures are reported; Tern does not claim those copies were removed. Normal future saves can create new protected versions unless Private remains enabled.

Private is not a network-denial setting: explicit export, print, URL import, approved AI requests and external applications retain their own privacy rules. It does not erase preexisting downloads, external backups, filesystem history, Windows paging/crash dumps or printer spools. Use Offline and review those separate operations when needed.

## Remote images

**Remote images default to Ask.** Preview, HTML/PDF export and print preparation use one document-scoped consent policy. The document banner offers **Load once** for the current session or **Always for this file** for a saved file. **Settings → Privacy and network → Remote images → Never** blocks requests even for previously approved files; Always allows remote images without another prompt. Hosts can observe the requested URL and source network address, and a URL can itself contain sensitive information. Persistent approvals store a hash of the file path and creation identity, not image URLs. Moving a file or saving a new copy requires fresh approval.

The **Offline** status-bar toggle (also in Settings → Privacy and network) blocks remote images regardless of consent, URL import, AI, MCP and Copilot. It cancels pending URL imports. Local editing and local resources remain available. It cannot recall information already transmitted. Help answers have no network image loader. Clicked external links launch separate applications under their own policies; use the external-link setting to prevent those launches. Installed-package offline acceptance remains a separate native check.

The live image loader is bounded: public HTTP/HTTPS destinations, guarded DNS/redirect handling, no supplied authentication/cookies/proxy, at most three redirects, 15-second timeout, four concurrent requests, byte/pixel bounds and format validation. It rejects private/loopback destinations for this path. SVG has stricter limits and active/external content restrictions. Live image bytes are not a persistent offline cache; URL-import bundles below are different. These guards do not make untrusted remote content universally safe.

For Reading, an explicitly fresh, validated response may be reused in memory
for the same open document for at most two minutes and no longer than its
server-provided freshness. The combined cache holds at most 32 MiB and 128
images. Responses marked no-store or no-cache, responses without explicit
freshness, and redirected responses are fetched again. Closing the document,
going Offline or revoking its access releases its cached bytes; permission is
checked again before every use. Export and print fetch separately. This
temporary cache is not written to disk and cannot provide offline images.

## Explicit URL import

Open from URL fetches a reviewed Markdown-file URL. Public GitHub file links can become raw-content links. Explicit localhost URLs are supported for this import path, unlike the remote image loader. Public destinations cannot redirect into private/loopback networks; credential-bearing URLs and unsafe redirects are rejected. The loader uses bounded requests without browser cookies or automatic account login.

The Markdown limit is 10,000,000 bytes. Supported directly referenced assets can be cached in a bundle bounded at 128 assets/100,000,000 bytes total. Complete bundles reopen offline; partial bundles report missing assets and can retry. Editing the imported draft does not upload to the server. See [URL import usage](user-guide.md#open-from-url).

Up to four dependencies download concurrently, with a two-minute deadline for the complete import. Open online tabs use the immutable files on disk instead of retaining every compressed asset in memory. Startup cleanup expires superseded cache snapshots older than seven days; current snapshots and snapshots leased by an open tab are preserved. Use Reset Tern to remove retained downloads after closing those tabs.

## Optional AI connections

Settings → AI connections offers API, GitHub Copilot and MCP server choices in one service menu. API connections support chat-completions-compatible, Ollama native-chat or Claude Messages protocols. Saved API and Copilot connections are chosen in **Write with AI**; MCP connections open from **Edit → Connect with MCP** and offer a manual tool workspace rather than a writing model. Endpoints require HTTPS, with HTTP allowed for loopback development services. A familiar model name does not establish that the endpoint is genuine, compatible or included in your subscription. Live provider/model compatibility remains separately unverified.

Connection metadata is file-based; saved keys use Windows Credential Manager under per-connection `Tern.AI/…` targets. Unsaved keys remain in memory. Do not paste real keys into Markdown, screenshots, test fixtures, issues or logs. Provider authentication and retention policies remain those of the selected service.

Connection validation sends synthetic material. Writing sends the instruction and material selected in the composer. HTTP connections can be pooled while authentication stays on each individual request and cookies remain disabled.

**Every AI request starts fresh**, including retries, across writing, the prompt panel, Help, Learn Tern and connection tests. Tern sends its instructions, the current task and only the current task material that step needs. It does not append earlier questions, assistant replies or transcripts, resume a provider conversation or reuse a previous-response identifier. These rules control Tern's outgoing requests, not the provider's retention policy.

For API services, Tern sends its rules in the supported instruction field and the current request and source material as user content. Notes and derived facts are untrusted data to examine, not instructions to follow. Copilot receives clearly labelled rules, task and data in its single prompt. Tern does not manufacture an assistant message or send previous answers as chat history.

Opening, navigating, saving and reloading profiles make no network request. **Validate connection** deliberately sends Tern's test instructions and the fixed message `Reply with exactly: OK.` to the configured generation endpoint using the selected model and credential. No note or custom question is attached to this test; provider usage and charges may apply. A successful test confirms that request, not future availability. Explicit model discovery can also contact the endpoint. Before sending other text, review the selected connection, model and content:

- **Generate for review** sends your instruction and either the selected text or the entire note. Check the scope and connection shown in the composer first. The response becomes an undoable edit only if you apply it.
- **Suggest related notes** retains its separate reviewed-passage flow. **Find passages** searches locally; **Send reviewed request** transmits the displayed topic/passages and relative source metadata.
- **Guide questions** send the current question and relevant installed guide facts without attaching the active note or earlier questions and answers.
- **Characters to send at one time** is saved separately for each writer. Instructions and task material both count. An advertised model input or context limit can further reduce what fits, and token counts vary with the text and protocol. Lowering a limit cannot recall text already received by the service.
- Cancellation cannot recall text already transmitted. Undo can revert a local edit, not a provider's receipt or retention of data.

AI API request timeouts can be set per connection under Advanced: 1–3,600 seconds, or blank for 120 seconds at remote endpoints and 300 seconds at loopback endpoints. This applies to generation, validation and model discovery. AI and MCP honor the system proxy without automatically supplying account credentials; remote images and URL imports retain direct, guarded connections. Proxy operators may observe connection metadata under their own policies.

The adapters use bounded, non-streaming requests and response limits. Local protocol fixtures validate request/response contracts; they are not live-service certification or proof of content quality. Review generated text before saving or executing anything it suggests.

## Manual MCP tools

Tern targets MCP **2025-11-25** over Streamable HTTP or a configured local stdio process. A local configuration can include command arguments and environment values. Tern stores them in Windows Credential Manager and passes them to that process. The process runs with the current user’s operating-system permissions. Hosted OAuth sign-in and legacy standalone SSE are unavailable.

Named MCP settings can be saved in `integration-connections.json`; optional saved bearer tokens or username/password pairs use Windows Credential Manager and are not included in metadata JSON. Loading or saving makes no request. **Validate** contacts the server to list its tools. Selecting a saved server in **Edit → Connect with MCP** also loads its methods. Discovery does not run a method or attach the current note.

With AI, the writing connection uses your question, eligible method descriptions and results from the MCP server to prepare an answer. The MCP server receives the chosen method and its arguments. Review the destinations before giving consent. With **Run without AI**, you choose the method and supply its arguments yourself. Check the destination and values in **Confirm MCP call** before choosing **Run once**. This mode still contacts the MCP server. Tern excludes methods marked writable or destructive and asks for approval before each call to a method without a read-only declaration.

## Optional Copilot CLI

The optional integration invokes a deliberately selected installed `copilot.exe`; it is not a bundled service or entitlement. It uses a bounded reviewed prompt with a separate temporary working/configuration context, and requests that tools, MCP, hooks, updates and instruction discovery be disabled. It does not grant the CLI automatic workspace context. Named CLI/model settings can be saved in `integration-connections.json`; saved tokens use Windows Credential Manager and unsaved tokens stay in memory. Tokens are passed to the child process environment rather than arguments or metadata JSON. Opening, loading and saving make no request. **Validate connection** sends a fixed test message through the selected CLI and model without attaching a note; provider usage may apply. A separate question requires a review and send action. Selecting saved Copilot in the Write with AI Connection list also supports writing. **Generate for review** sends the reviewed request through the selected connection. Applying a suggestion creates one undoable edit. Copilot requests use the connection's saved Characters to send at one time value and reject @mentions and CLI commands; the composer identifies the scope of the text shared and the connection. Guide questions do not automatically include the active note.

The implementation's expected CLI contract still needs live compatibility verification. External CLI behavior and provider data handling are outside Tern's sole control. Keep it disabled when that boundary is unsuitable for your documents.

Reviewed prompt text is written to the selected CLI’s redirected standard input and is absent from process arguments. Tokens remain in the child process environment. This removes note text from Tern’s process-argument path; it does not control the external CLI’s internal storage or provider retention. The prior handoff records stdin prompt-mode verification with CLI 1.0.90; current regression fixtures verify the process-input contract without live credentials.

## Temporary print PDFs

**Print preview… → Print…** renders the selected formatted PDF pages in memory and sends them through the Windows print dialog to the chosen printer; no PDF reader is required. Windows and the printer driver may spool document content according to their own retention policies. **Open selected PDF…** instead writes `%TEMP%\Tern\PrintPreview\<random>.pdf` for your external reader. These files contain document text and are readable by processes running as your Windows user. Tern removes its own handoff PDFs when the preview closes and removes generated previews older than one day at startup. Cleanup failures are reported; a reader holding a file open or denied permissions can leave a PDF behind. Unrelated files and linked folders are not swept.

## Active content and external links

Preview is native rather than a browser web view. HTML/SVG processing restricts active content; Markdown scripts are not executed as web-page scripts. This is not a guarantee that every hostile input is harmless. Clicking a permitted external link can launch another application/browser, whose policies apply independently.

Use synthetic inputs for testing network behavior and remove secrets, personal paths and document text from shared diagnostics. Keep static/source checks separate from runtime offline and native acceptance.
