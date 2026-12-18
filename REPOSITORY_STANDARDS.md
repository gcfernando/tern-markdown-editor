# Repository standards

This repository follows the shared administration and documentation baseline across Gehan Fernando's repositories. Tern-specific build, document-safety, packaging and licensing requirements remain in its guides.

## Application engineering

Apply these requirements to the UI, editing, search, integrations, persistence, background work and distribution throughout development and release review.

- Derive operational decisions from validated settings, advertised capabilities, available resources, user choices, runtime conditions or protocol requirements. Document the basis for remaining algorithm parameters. Preserve protocol constants, security invariants, mathematical definitions and compiled feature prompts.
- Keep shared algorithms generic across accounts, machines, languages, datasets and providers. Isolate protocol-specific behavior in adapters. Preserve the selected connection and explicit settings through cancellation, retries, recovery and background work. Explain unavailable capabilities and inconclusive recommendations.
- Measure representative workloads before changing performance-sensitive paths. Check latency, memory, I/O, network calls and token use as appropriate. Verify cancellation, cache invalidation, disposal, concurrency limits and UI responsiveness under large workloads.
- Validate correctness on unseen inputs, incomplete information, failures and boundaries. Measure retrieval, generated answers and citations separately. Maintain at least 98% retrieval accuracy on representative independent evaluations and record the numerator, denominator and dataset scope.
- Preserve privacy, encryption, credential protection, document integrity, accessibility, consistency of user interactions, reliability and maintainability. Verify normal entry points and persistence across restart. Keep operational settings separate from source-owned feature prompts.
- Record the implementation, direct evidence, remaining work and external limitations for each acceptance criterion. Distinguish live runs, simulations and unverified behavior. Report actual build, test and package results for the same candidate.

## Structure

| Location | Purpose |
| --- | --- |
| `README.md` | Project overview, prerequisites, downloads, usage and support |
| `documentation.md` | Entry point to the maintained guides |
| `CONTRIBUTING.md` | Contribution process and validation commands |
| `SECURITY.md` | Private vulnerability reporting and scope |
| `LICENSE` | MIT terms for Tern's own code |
| `THIRD-PARTY-NOTICES.md` and `licenses/` | Dependency attribution and license texts |
| `.github/ISSUE_TEMPLATE/` | Public issue forms and private security-reporting link |
| `.github/pull_request_template.md` | Change description, validation and impact |
| `.github/workflows/` | Repository checks and verified application publication |
| `.github/scripts/check_repository.py` | Dependency-free metadata check |
| `src/`, `tests/`, `scripts/`, `tools/` | Application, tests and build helpers |
| `docs/` and `docs/images/` | Written guides and supplied interface screenshots |

Preserve source paths, the root solution, package boundaries, test fixtures and existing image filenames. Keep new guides with the existing documentation, use lowercase hyphenated ordinary filenames and conventional root names such as `README.md`. Generated output belongs in ignored artifact directories.

## Formatting and configuration

Use UTF-8 without a byte order mark, LF line endings and a final newline for root documentation and repository administration. Use one level-one title in each primary guide, hierarchical headings and blank lines around headings and lists. Keep intentional two-space Markdown line breaks, code fences, attribution and stable anchors. Match link paths and filename case exactly.

Shared `.editorconfig` and `.gitattributes` sections cover documentation and administration. Existing source-specific settings take precedence within their scope. Do not run repository-wide source formatters or Git renormalization as part of documentation maintenance. Do not rewrite imported specification fixtures or third-party license texts to match prose style rules.

## Automation

Active workflows pin external actions to full commit SHAs, declare read-only default contents permissions and set job timeouts. Grant release-write permissions only to publication jobs. Dependabot proposes GitHub Actions updates for review. Keep the SDK on the stable .NET 10 channel and preserve dependency locks. The repository check runs on pushes, pull requests and manual dispatch.

Run `python .github/scripts/check_repository.py` with Python 3.12 or later. Its scope is repository documentation and administration. Follow [CONTRIBUTING.md](CONTRIBUTING.md) for application checks. Release evidence must describe the actual source, platform, tests, package and limitations rather than implying complete acceptance from a badge.

## GitHub settings and Pages

The shared baseline uses `main`, an enabled issue tracker, the documentation homepage, all three merge methods, read-only default workflow tokens, private vulnerability reporting, secret scanning and push protection. Main-branch protection prevents force pushes and deletion. Review and required-check rules should reflect the project's contribution process.

GitHub Pages publishes from `main` at the root, using `_config.yml`, `_layouts/` and `assets/`. The documentation excludes application source, tests and generated output. Keep the homepage consistent with `https://gcfernando.github.io/tern-markdown-editor/`. Test published links and anchors after deployment, including the profile catalog entry.

## Licensing and review boundaries

Tern's own code uses the [MIT License](LICENSE). Dependencies, fonts and native/runtime components retain their own terms and notices. Preserve those notices in source and downloadable packages. A metadata check does not validate application security, dependency-license completeness, Windows publisher reputation or every desktop environment.
