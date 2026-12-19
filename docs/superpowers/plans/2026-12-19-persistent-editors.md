# Persistent split editors

**Status:** Planned

## Audit
Baseline 3e07128 includes guides and rulers. Passenger a14a9c681 EditorArea.NewGroup replays editor hooks, ForEachGutter derives from editor registration, MainWindow.Settings initializes future views, and activeGroup routes commands. Wayfarer EditorSplits already owns the tree and EditorTabs remembers views. OpenDocument and Hold already share buffers and decorations. Keep those seams. WorkIn currently retires a control and reopens the document while a singleton center moves. Of 69 window partials referencing Editor, dynamic reads can follow Active, but startup subscriptions, anchored popups, find, gutter state, designer hosts and async captures need explicit lifetime handling. Same-path focus cannot rely on path guards. Avoid re-showing a live buffer or restarting language work. Check collapse, Trash restoration, workspace reset and final close for stale references.

## Phase 1 — Ownership and integration
Give each group one permanent editor and stable host. Route Editor through Active. Centralize setup, current/future hooks, propagation and teardown. Unify tab presentation and remove resting paths. Preserve shared document lifetime and independent selections, scroll, tabs and folds where supported. Audit every capture, contextual callback and visible decoration, including settings, conventions, diagnostics, debug, blame, previews and designers. Preserve existing layout, vendor pin and trust. No detached windows. Adapt existing tests and add identity, buffer, undo and view regressions.

## Phase 2 — Regression and acceptance
Exercise nested split/join/move, real input, file lifecycle, feature routing, settings, language work, retention and cancellation. Add architecture guards, inspect rendered frames and document ownership. Update triage and todo. Run independent adversarial review, fix findings, archive and run full JVM-inclusive suite.

Both phases require zero-warning Debug build, targeted tests, non-JVM suite and review before commit. Respect all AGENTS.md invariants. Fast-forward main and push after verification.
