# Tern

**A Markdown editor for Windows that keeps your notes in ordinary files.** Write offline, see the formatted page beside your text, and search a whole folder of notes. Local editing needs no account or activation key.

[Download for Windows x64](https://github.com/gcfernando/tern-markdown-editor/releases) · [Beginner guide](docs/BEGINNER_GUIDE.md) · [User guide](docs/user-guide.md) · [What’s new in 1.0.8](docs/release-notes-1.0.8.md)

[![Repository standards](https://github.com/gcfernando/tern-markdown-editor/actions/workflows/repository-standards.yml/badge.svg)](https://github.com/gcfernando/tern-markdown-editor/actions/workflows/repository-standards.yml) [![Build and release](https://github.com/gcfernando/tern-markdown-editor/actions/workflows/release.yml/badge.svg)](https://github.com/gcfernando/tern-markdown-editor/actions/workflows/release.yml)

![Tern welcome screen with New Document, Open Files, Open Folder, sample notes and templates](docs/images/welcome.png)

The screenshots on this page show the **1.0.8 development build**. If you have [1.0.7](docs/release-notes-1.0.7.md), some menus and controls will look different.

## Download and run

Choose a Windows x64 application file from [GitHub Releases](https://github.com/gcfernando/tern-markdown-editor/releases) or [SourceForge](https://sourceforge.net/projects/tern/files/latest/download). The source archives are for developers.

| Choose | How to start |
| --- | --- |
| **Installer** | Run the `Tern-<version>.msi` installer from your downloaded release. It installs for your Windows account and preserves your default Markdown app. |
| **Standalone** | Run `Tern.exe` directly. |
| **Portable** | Extract all of `Tern-win-x64.zip` into one folder, then run `Tern.exe` from that folder. |

All three include the .NET runtime. Compare the download’s SHA-256 with its entry in `SHA256SUMS.txt`. A matching checksum confirms the file matches the published hash. Windows may still warn about an unsigned build. See [installation and Explorer integration](docs/workflows-1.0.5.md#installation-and-explorer) and [release verification](docs/releases.md).

## Use Tern

### Write a meeting note

1. Choose **New from Template…** on the welcome screen. Select **Meeting Notes** and check the preview.
2. Choose **Use template**. Replace the sample topic, date and attendees in your new draft.
3. Press `Ctrl+2` for Split view. Edit your Markdown on the left and check the formatted note on the right.
4. Press `Ctrl+S` and choose a filename such as `planning.md`. The original template stays available for your next meeting.

![Meeting Notes selected in the template catalog with the Markdown preview and Use template button](docs/images/starter-templates.png)

Prefer a blank page? Press `Ctrl+N`, type `# Project plan` and press Enter. Switch between [dark Split view](docs/images/split-view-dark.png) and [light Split view](docs/images/split-view-light.png) using **View → Theme**. Use `Ctrl+1` for Source or `Ctrl+3` for Reading.

<a id="highlights"></a>

## Features

| What you want to do | Where to start |
| --- | --- |
| Find a note, heading or command | Press `Ctrl+K` for [unified search](docs/images/unified-search.png). Try `#` for headings, `>` for commands or `@` for open tabs. |
| Turn decisions into tasks | Choose GitHub or Extended in the [Markdown style comparison](docs/images/markdown-style-comparison.png). Choose **Format → Checklist**, then click a task marker in Source to tick or reopen it. |
| Track owners and deadlines | Choose **Format → Table → Insert Table…**. The [table preview](docs/images/insert-table.png) counts the header as one row. |
| Work with folders | Open a folder with `Ctrl+Shift+O`. Use a workspace for [indexed search, tags and backlinks](docs/user-guide.md#folders-workspaces-and-search). |
| Open an online note | Press `Ctrl+Shift+U` to [open a Markdown URL](docs/images/open-markdown-url.png). Save a portable copy to keep the note and its assets together. |
| Check a warning | Select **Activity** in the status bar. [Session activity](docs/images/session-activity.png) shows what happened and offers actions for the affected document. |
| Share your work | Use `Ctrl+Shift+E` for HTML, PDF or text, or `Ctrl+P` for [print preview](docs/user-guide.md#export-and-print). Review warnings before sharing. |

<a id="closing-documents-and-workspaces"></a>

Closing a tab or workspace leaves its files on disk. If another program changes a file while you edit it, [compare the two versions](docs/user-guide.md#saving-external-changes-and-recovery) before deciding which to keep. When in doubt, save your edits under a different name first.

### Find a shortcut or learn a feature

Open **Help → Keyboard Shortcuts**. Search by command name or choose **Find by keys** and press a combination to see its assignment without running it.

![Keyboard Shortcuts showing the Popular commands, Find by keys and Change buttons](docs/images/keyboard-shortcuts.png)

Press `F1` to open the Help Center. Search for a task such as “How do I tick a box?” or follow a [guided lesson](docs/images/help-center-lessons.png). In [Ask & learn](docs/images/ask-and-learn.png), select **Use offline guides only** for a local answer.

## Configuration and local data

Press `Ctrl+,` to change [theme and accessibility settings](docs/images/theme-and-accessibility.png), fonts, wrapping and session restoration. Tern stores preferences in `%APPDATA%\Tern` and local state, recovery data and search indexes in `%LOCALAPPDATA%\Tern`. Set `TERN_DATA_ROOT` to isolate these directories. Back up important notes and state before resetting them.

**AI and network features are optional.** [Add a connection](docs/images/add-ai-connection.png) or [manage saved connections](docs/images/manage-ai-connections.png) in Settings. Saved AI keys use Windows Credential Manager. Before using [Write with AI](docs/images/write-with-ai.png), check whether the request includes the whole note. For [Connect with MCP](docs/images/connect-with-mcp.png), review the server, method and arguments before running it.

The **Offline** switch blocks URL imports, remote images, AI, MCP and Copilot requests. See [connection setup](docs/ai-configuration.md) and [privacy and network access](docs/privacy.md).

<a id="known-limitations-summary"></a>

## Troubleshooting

- **An image is missing.** Check its path and access permissions. When moving a note, review [how Save As handles attachments](docs/user-guide.md#save-as-and-portable-attachments).
- **A feature is disabled.** Check the Markdown style and whether the document is editable. Basic displays table syntax and task markers as text.
- **A large document is slow or incomplete.** The editor loads files up to 64 MiB. Preview and export have smaller limits. Check [known limits](docs/user-guide.md#known-limits) and [troubleshooting](docs/troubleshooting.md).

<a id="build-test-run"></a>
<a id="layout"></a>
<a id="benchmarks"></a>

## Development and testing

Tern uses C#, .NET 10 and Avalonia 12. On Windows, install a stable .NET 10 SDK and run these commands from the repository root.

```powershell
dotnet restore Tern.slnx --locked-mode
dotnet build Tern.slnx -c Release --no-restore -m:1
dotnet test Tern.slnx -c Release --no-build --no-restore -m:1
dotnet run --project src/Tern.Desktop -c Release --no-build
```

The full suite includes checks that require external files or an interactive Windows session. See the [development guide](docs/development.md) for prerequisites and benchmarks, and the [Help validation record](docs/BEGINNER_REVIEW_VALIDATION.md) for test coverage.

<a id="publish-self-contained-win-x64"></a>

## Automated releases

The development version is **1.0.8**. Its planned installer is **Tern-1.0.8.msi**. The [release workflow](https://github.com/gcfernando/tern-markdown-editor/actions/workflows/release.yml) builds, tests and packages Windows x64 previews. For a local candidate, use `./tools/BuildRelease.ps1`. See the [release guide](docs/releases.md) and [changelog](CHANGELOG.md).

<a id="documentation"></a>

## Contributing and support

Browse the [documentation index](documentation.md), [illustrated workflows](docs/gui-tasks.md) or [published guides](https://gcfernando.github.io/tern-markdown-editor/documentation/). Report reproducible problems through [GitHub issues](https://github.com/gcfernando/tern-markdown-editor/issues). Follow [SECURITY.md](SECURITY.md) for sensitive reports.

Before contributing, read [CONTRIBUTING.md](CONTRIBUTING.md) and the [repository standards](REPOSITORY_STANDARDS.md).

## License

Developed by Gehan Fernando and released under the [MIT License](LICENSE). Dependencies retain their own terms. See [third-party notices](THIRD-PARTY-NOTICES.md).
