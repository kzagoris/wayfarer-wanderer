# Compatibility reads left after phase 7

Part of [the workspace model plan](2026-12-21-workspace-model.md): what phases 8–16 take out, and what stays. Update it as they do.

Every use in `src` of `JvmModule.SourceRoots`, `JvmModule.Classpath`, `SourceSet("main")` / `JvmTarget.SetOf(module, "main")`, `Module(id)`, `ModuleRef`, `Modules.First…`, by file.
"Stays" = it shows or chooses by id, or the flattened view is what it means; the number is the plan phase that removes it. A file's owner is asked nowhere here: that is `JvmFileOwners` alone
(`JvmTarget.OfFile`/`ForFile` stand on it). Uses of a test, a document or `Passenger` types of the same names are left out.

## App

| Place | Read | Why it is left | Until |
| --- | --- | --- | --- |
| `EditorWindow.AgentBuild` `ResolveAgentLaunchAsync` | `Module(id)` | the label of a configuration that `MainCalled` resolved in this snapshot | stays: shows by id |
| `EditorWindow.Toolbar` `FormatLaunchLabel` | `Module(id)` | the toolbar's label | stays: shows by id; 13 adds the build |
| `EditorWindow.Debug` `SelectLaunch` | first module with a configured main | what Run starts with no file of a runnable module open (phase 6's rule); a file's own modules come first by `JvmFileOwners`, never the folder's depth | 13 (a selection of its own per build) |
| `EditorWindow.Debug` `LaunchOfFile` | every module's `MainClasses` by path | a file in no set that is known (a model made by hand): the one module that lists it; of two, none | 16 |
| `EditorWindow.Tests` `ActiveTests` | `Modules.FirstOrDefault` | **no file open** only: Run Tests with nothing chosen. A file whose module has no tests, or that is of no module, says so | stays |
| `EditorWindow.Tests` `OutcomeOfRunMark` | `Only(id)` | results name a module by its id: of two modules of one id neither is marked | 13 (owner in the report's path) |
| `EditorWindow.Tests` `HasTests` | `SourceRoots` | modules made by hand without sets | 16 |
| `EditorWindow.Breakpoints` `ExceptionNamesAsync` | `Modules.First` runtime JDK | the exceptions of the JDK are offered for the whole project, once a folder; no file is asked of | 13 |
| `EditorWindow.FindInFiles` `KeptScope` | first module | the Module scope's box needs a choice where the shown file is in none | stays: a chooser's default |
| `EditorWindow.AgentCode` `KotlinFoundAsync` | all `SourceRoots` of Kotlin | looks for a class by name in every module, main's before tests'; the caller knows a class, not a file | 11 |
| `EditorWindow.ConsoleLinks` `ConsoleSourceRoots` | all `SourceRoots` | a stack frame names a class, not a module; paths only, resolved off the window's thread | 13 (by the run's own target) |
| `EditorWindow.FormBoundClass` `FormsBinding` | the owner's `SourceRoots` | forms of any set may bind the class: a search in the owner's module | stays |
| `EditorWindow.Explorer` `FxmlViewFolders` | `SourceRoots` | modules without sets | 16 |
| `EditorWindow.JavaAdvice` | any `SourceRoots` of Java | whether the project has Java at all | stays |
| `EditorWindow.Compose` | `JvmTarget.Classpath` | the target's own, not the module's; whether a saved file is of the previewed module is `JvmFileOwners.IsOf` | stays |
| `ProjectSession` `OlderModel`, `ProjectSession.HotReload` | `Module(key)` | by key | stays |
| `ProjectSession.Tests` `RecordTestCases`, `Mcp/WayfarerTools.Build` `tests_list` | `Only(id)` | a report names a module by the id it was invoked with; of two modules of one id it is known to be neither's | 13 (owner in the report's path) |
| `ProjectStructureDialog.Modules` | `Module(key)`, `Module(id)`, `Modules[0]`, `Only(id)` | the row chosen, by key (what it keeps of a module too); by id where a caller has no key; the first as it opens; a library's modules by id, with the folder where two have one | stays: chooses by id |
| `ProjectStructureDialog.Modules` `Marks` | `SourceRoots` | modules without sets | 16 |
| `Shell/Explorer/ExplorerMarks` | `SourceRoots`, `Classpath.Runtime.First` | modules without sets | 16 |
| `Mcp/WayfarerTools` `workspace` | `SourceRoots` | the public field lists every set's folders | stays: public field |
| `Mcp/WayfarerTools.Project` `project_structure` | `SourceRoots` | the same; `addition.Modules[0]` is the one module planned | stays: public field |

## Jvm

| Place | Read | Why it is left | Until |
| --- | --- | --- | --- |
| `JvmFileOwners`, `SourceScan` | `SourceRoots` | modules without sets, which the answers do not have | 16 |
| `JvmFileOwners.Lookup`, `FxmlPreview`, `FormPreview`, `JvmProjectStructure` | `SetOf(module, "main")` | main is meant, by its key | stays |
| `SourceScan.SourceOf` | `Only(id)` | the module a result names; of two of one id, none | 13 (owner in the report's path) |
| `FxmlPreview` (`JvmPreviewers.Classpath`, 85) | `module.Classpath` | what the previewer runs on where no set but main is asked of: main's own runtime, by the whole-module view | 16 |
| `TestInvocation.ModuleForReportPath` (`JunitTestModel`) | every module's id and folder | whose a report is, by where the build tool wrote it: a path of a report, not a source file; two that match alike are unknown | 13 (owner in the report's path) |
| `JvmTarget` | `Classpath`, `SourceRoots` | the main set's own view; the debugger's other sources, last | 16 |
| `JvmProjectStructure.TargetModules` | `Modules[0]`, root module | the only module, or the root's, where an addition names none (a write: several are refused) | 13 |
| `JvmProjectStructure.Dependencies`, `HostProtocol`, `JvmClasspathEntry` | `ModuleRef` | what an entry is called, never what it is (`Target`, `Unresolved`) | stays: shown |
| `WorkspaceSnapshot.Module(id)`, `Called` | by id | what a person or a saved configuration says | stays; 13 adds the build |
| `JvmModule.Classpath` | `SourceSets` called `main` by name | derived for whole-module callers below | 16 |
| `JvmBuild` (IntelliJ's javac, compile order, resources, 286–546) | `Classpath`, `SourceRoots`, `SourceSet("main")` | IntelliJ modules have one main set, and Wayfarer compiles that alone; phase 6 | 16 |
| `FormCompiler` | `Classpath.Compile`, `SourceRoots` | the IntelliJ form compiler's own, of the same main set; its kinds leave tests out, a set beside main would be flattened (IntelliJ has none) | 16 |
| `ComposeHotReload` | `Classpath`, `SourceRoots` | whether a module uses Compose or is multiplatform at all | 10 |
| `LanguageClassBridge.Parts` | `SourceRoots` | modules without sets | 11 |
| `JvmDebugSession` | all `SourceRoots` | an attach with no target | 13 |
| `JvmLanguageClient.Model` 102, 276 | `SourceRoots` | which folders to watch; the look before the answers are made, which reads no disk | 11, 15 |
| `JvmLanguageClient.Model` `NameOf` | `Modules.First` by root | the name in a problem of a Java project, which knows its module's folder alone; of two modules of one folder it may name the other | 13 (`JdtProject.Module`) |
| `JavaServerHeap`, `MavenProfiles`, `JdkEnvironment` | every module | of the whole project | stays |
| `JdtlsLombok` | `Classpath.Compile`, every set's | one agent for the whole server, taken as it starts: the newest of the project on purpose | stays |
| `Profiling/JvmMethodSourceResolver` | all `SourceRoots` | a recording names a class, not a module; the target's folders come first | 13 |
| `Profiling/JvmProfilingLaunch`, `Profiling/JcmdClient`, `GeneratedSources` | by key | by key; tools of any module's JDK | stays |
| `JvmCompilation.Kotlin` (`JvmKotlinSettings`, phase 8) | the Kotlin compilations' settings | nothing in the app: the tests and the `EffectiveContexts` dump alone | 9 projects it for the Kotlin server, 11 gives it |

## Looked at and changed

`ModuleOfFile`, `ModuleContaining`, `CurrentModule`, the `Modules.First(root…)` of the Explorer, the scans of `PackageOf`, `GuiFormPackage`, `FxmlViewFolders`, `ClassRoots`, `FormClassSource`, `KeptScope`, `JavaImportProblem.For`,
`DiscoverTestsForAgent`, `CollectClosedKotlinFiles`, `SourceLanguages` and both "is it mixed" walks are gone or stand on `JvmFileOwners`/`SourceScan`.
