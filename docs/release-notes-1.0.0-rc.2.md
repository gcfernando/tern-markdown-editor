# Tern 1.0.0-rc.2

Release preparation; not stable acceptance.

- Improve Markdown presentation against the supplied guide repositories: centered introductions, HTML anchors, code token colors, front-matter tables, wrapped/routed diagrams and entity relationships.
- Add the user-requested image-only live download service and bounded native SVG image rendering for actual linked screenshots and badges; each request fetches fresh bytes without disk caching.

- Correct reviewed merge preconditions, recover into independent unsaved copies, and preserve competing save versions with explicit failure reporting.
- Track saved encoding/BOM policy through undo and save completion; validate recovery bounds and serialize checkpoint writes.
- Bind replacement results to document/revision/options; repair newline matching, repeated link rows, external-change integration and large unsaved search overlays.
- Protect export and Save As/copy destinations, provide bounded staged local image insertion and preserve source through failed transactions.
- Bound reconstructed HTML trees, coordinate preview cancellation and own/dispose bounded raster images.
- Improve safe prompt dismissal, recovery comparison/provenance, per-document profiles, navigation/focus, theme contrast and compact headers.
- Pin SDK/dependency lockfiles and generate source manifests, dependency/SBOM/license inventory and release evidence.
- Stable-release acceptance, including signing and clean offline/native accessibility validation, remains open. No previous test total is represented as acceptance for this candidate.
