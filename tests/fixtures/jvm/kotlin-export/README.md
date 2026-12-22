# What the Kotlin server exports

`gradle.json` and `maven.json` are what kotlin-lsp 271.3588.0 wrote (`exportWorkspace`) after its own import of the two projects that `KotlinExportProjects` makes,
with nothing of a machine left in them: folders are placeholders, jars are named by their files, and sources, documentation and the JDK's name are left out.
`KotlinWorkspaceModelTests.WhatIsMadeOfAnImportIsWhatTheServersOwnImportHas` compares Wayfarer's with them, field by field and in order; each difference is in `KotlinExportDifferences`. With `WAYFARER_LANGUAGE_ACCEPTANCE=1`,
`TheServersOwnExportIsTheOneKept` has the installed server export again, fails where that differs, and leaves what it saw in `artifacts/test-results/kotlin-export-<name>.json`.
