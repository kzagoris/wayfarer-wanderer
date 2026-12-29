# What the Kotlin server exports

`gradle.json` and `maven.json` are what kotlin-lsp 271.3588.0 wrote (`exportWorkspace`) after its own import of the two projects that `KotlinExportProjects` makes,
with nothing of a machine left in them: folders are placeholders, a jar is `<JAR>/group:name:version/file` as Gradle's cache or Maven's repository has it (or the folder in it that Gradle unpacked an archive to), and sources, documentation and the JDK's name are left out.
`KotlinWorkspaceModelTests.WhatIsMadeOfAnImportIsWhatTheServersOwnImportHas` compares Wayfarer's with them, field by field and in order; each difference is in `KotlinExportDifferences`. With `WAYFARER_LANGUAGE_ACCEPTANCE=1`,
`TheServersOwnExportIsTheOneKept` has the installed server export again, fails where that differs, and leaves what it saw in `artifacts/test-results/kotlin-export-<name>.json`.

271.6135.0 writes the same of all five (Linux, 2026-12-29). 271.4960.0 could not import a Maven project by itself on Windows (`docs/todo.md`); its `gradle.json` was the same.

`multiplatform.json` and `android.json` are what kotlin-lsp 271.4960.0 wrote of `../kotlin-multiplatform` and `../kotlin-android` as they are kept, with nothing built, and `ANDROID_HOME` set for the
second: Gradle 9.7.1 on JDK 24, Kotlin 2.4.20 (Android's own is 2.2.10), Android's plugin 9.5.3, platform 36 and build-tools 36.0.0. They are cleaned as the others are, and three things more:
a path in the project is `<WORKSPACE>/…` whole, in a library's name too, as `R.jar` and `classes.jar` say nothing by their names alone; `android.jar` is `<SDK>/platforms/…`, and the JDK image that
Android's plugin makes is `<JDK-IMAGE>`; a `.klib` is named as a jar is. Each source set of the first is a module. Of the second there are the modules of one variant, `freeDebug`:
the server takes the one that `lsp.android.variant` (a property of Gradle or of the JVM) or `LSP_ANDROID_VARIANT` names, or else the shortest name, of equally short ones one with "debug" in it, then the build's
first. A name that a project has no variant of is passed over without a word, so a library has its own default beside an application's `paidRelease`.
A library has its own `R.jar` in it, which 271.3588.0 left out; the server puts it and the application's in one library, `android:r`, that both use.
Given back to the server as its `workspace.json`, each has it answer as its own import did.

`android-paid.json` is the second again with `lsp.android.variant=paidRelease` in `gradle.properties`. In it `app.paidRelease` uses `library.debug`, though the build compiles it with `library`'s `release`: that is
the server's fault, and Wayfarer's model has `release` (`KotlinExportDifferences.AndroidPaid`). Wayfarer reads the same property, so its test asks for the variant there alone. `KotlinVariantTests` compares these three and has the server export them again.
