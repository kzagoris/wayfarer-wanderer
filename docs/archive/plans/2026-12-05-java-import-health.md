# Java Import Health Implementation Plan

**Goal** Surface the cause of failed Java project imports in language status and completion, and verify recovery on retry.

**Architecture** JDT LS notifications feed an import tracker owned by the language client. The editor reads its scoped failures for the language widget, completion feedback and Build details. The Java server's readiness signal remains independent of import health.

- [x] Cover a Buildship failure followed by `Ready`, module scoping, unrelated log messages, and retry with stale or missing evidence in focused tests.
- [x] Interpret JDT LS import notifications and known import diagnostics. Retain the raw cause and prefer the more specific compatibility report when available.
- [x] Preserve failures across retries until a fresh server confirms the affected roots and compiler classpath. Wire the status widget, details and trusted retry through the existing editor actions.
- [x] Run the focused regression and an isolated Spring Boot editor check. The copied `untitled2` project surfaced the Java 27 failure. After switching the copy to Java 26, retry started a fresh language server, cleared the failure and offered `SpringApplication.run` completions.
