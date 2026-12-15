---
layout: default
title: Tern documentation
permalink: /documentation/
---

# Tern documentation

Tern edits ordinary Markdown files on Windows. Start with the practical guides, then consult the references for saving, rendering, network access or development.

## Start here

| Guide | Purpose |
| --- | --- |
| [Overview and download](README.md) | Features, package requirements and first steps |
| [Beginner guide](docs/BEGINNER_GUIDE.md) | Beginner lessons and practice workflows |
| [Troubleshooting](docs/troubleshooting.md) | Find a remedy by symptom, from lost edits to missing search results |
| [Practice note](docs/practice/practice-note.md) | A small Markdown file to copy, edit and save |
| [Current GUI task guide](docs/gui-tasks.md) | Current controls, task screenshots and verification limits |
| [User guide](docs/user-guide.md) | Editor modes, files, attachments, workspaces, export and shortcuts |
| [AI and MCP connections](docs/ai-configuration.md) | Set up a writer or tool server, choose a method and review what you send |

Inside Tern, open **Learn Tern → Guides · offline** to search the installed lessons and feature reference without a connection.

## Data, safety and support

| Guide | Purpose |
| --- | --- |
| [Privacy and network access](docs/privacy.md) | Local data, URL import, remote images and optional connections |
| [Downloads and releases](docs/releases.md) | Checksums, unsigned packages, updates and acceptance limits |
| [Security policy](SECURITY.md) | Private vulnerability reporting |
| [Validation record](docs/BEGINNER_REVIEW_VALIDATION.md) | Source-review scope and execution evidence boundaries |

## Maintain the project

| Guide | Purpose |
| --- | --- |
| [Development](docs/development.md) | SDK, locked restore, tests, architecture and benchmarks |
| [Performance scope](docs/PERFORMANCE.md) | Benchmark commands and limits on performance claims |
| [Contributing](CONTRIBUTING.md) | Focused changes and required validation |
| [Repository standards](REPOSITORY_STANDARDS.md) | Documentation and maintenance checks |
| [Changelog](CHANGELOG.md) | Historical changes; old results are not current verification |

The [published site](https://gcfernando.github.io/tern-markdown-editor/) documents the desktop application; it does not run the editor in a browser. Source, fixtures and build scripts remain in the [GitHub repository](https://github.com/gcfernando/tern-markdown-editor). See the [MIT license](LICENSE) and [third-party notices](THIRD-PARTY-NOTICES.md).


### Current workflows

- **Find:** use Edit → Find to highlight matches in Source, Split or Reading. Move with Next/Previous or select a result to reveal it. Review replacements before applying them.
- **Export:** choose File → Export as… (Ctrl+Shift+E), select HTML, PDF or plain text, choose a destination and export. Open file and Show in folder remain beside the completion status. HTML embeds permitted images; PDF preserves document structure on printable pages. Plain text keeps readable text, lists, code indentation and table layout; it cannot contain fonts, colours or images.
- **Print:** choose File → Print Preview… (Ctrl+P). Select All, Current page or Pages, then choose Print… to select a Windows printer and copies. Open selected PDF… sends the selected pages to your PDF reader.
- **Ask & learn:** ask naturally, for example “I need to add a new AI connection, how can I do that?”. Tern ranks relevant installed guide topics instead of requiring every question word to match. Without a connection, or when a provider fails, an explicitly labelled offline answer appears automatically. No notes or selections are attached. Account access, expired tokens and provider permissions still require the account owner; Tern never changes them automatically.
- **Consistent controls:** dialogs share Paper/Midnight colours, inherited text scaling, wrapping fields, keyboard focus and visible primary actions. Compact screens scroll the form while preserving its action area.

See the [illustrated Tern 1.0.5 workflows](docs/workflows-1.0.5.md) for onboarding, templates, tags, links, images, line endings, printing and Windows installation.
