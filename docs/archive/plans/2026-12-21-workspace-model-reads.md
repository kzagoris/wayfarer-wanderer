# Compatibility reads: their final state after phase 16

Part of [the workspace model plan](2026-12-21-workspace-model.md): what phases 8 to 16 took out, and what stays. The list was made after phase 7; its last column was settled on 2026-12-26.

Every use in `src` of `JvmModule.SourceRoots`, `JvmModule.Classpath`, `SourceSet("main")` / `JvmTarget.SetOf(module, "main")`, `Module(id)`, `ModuleRef`, `Modules.First…`, by file.
"Stays" = it shows or chooses by id, or the flattened view is what it means; "removed" = the read is gone, with the phase that took it out. A file's owner is asked nowhere here: that is `JvmFileOwners` alone
(`JvmTarget.OfFile`/`ForFile` stand on it). Uses of a test, a document or `Passenger` types of the same names are left out.

## App

| Place | Read | Why it is left | Final state |
| --- | --- | --- | --- |
| `EditorWindow.AgentBuild` `ResolveAgentLaunchAsync` | `Module(id)` | the label of a configuration that `MainCalled` resolved in this snapshot | stays: shows by id |
| `EditorWindow.Toolbar` `FormatLaunchLabel` | `Module(id)` | the toolbar's label | stays: shows by id; `SelectionOwners.LaunchLabel` adds the build |
| `EditorWindow.Debug` `SelectLaunch` | first module with a configured main | what Run starts with no file of a runnable module open (phase 6's rule); a file's own modules come first by `JvmFileOwners`, never the folder's depth | stays: a default, within one build's model; a selection has its owner since 13 |
| `EditorWindow.Debug` `LaunchOfFile` | every module's `MainClasses` by path | a file in no set that is known (a model made by hand): the one module that lists it; of two, none | removed in 16: the file's owner says its module |
| `EditorWindow.Tests` `ActiveTests` | `Modules.FirstOrDefault` | **no file open** only: Run Tests with nothing chosen. A file whose module has no tests, or that is of no module, says so | stays |
| `EditorWindow.Tests` `OutcomeOfRunMark` | `Only(id)` | results name a module by its id: of two modules of one id neither is marked | stays: by id within the owning build's model since 13 |
| `EditorWindow.Tests` `HasTests` | `SourceRoots` | modules made by hand without sets | removed in 16: goes by the sets |
| `EditorWindow.Breakpoints` `ExceptionNamesAsync` | `Modules.First` runtime JDK | the exceptions of the JDK are offered for the whole project, once a folder; no file is asked of | stays: a default; with links, the debugged build's first module since 13 |
| `EditorWindow.FindInFiles` `KeptScope` | first module | the Module scope's box needs a choice where the shown file is in none | stays: a chooser's default |
| `EditorWindow.AgentCode` `KotlinFoundAsync` | all `SourceRoots` of Kotlin | looks for a class by name in every module, main's before tests'; the caller knows a class, not a file | stays: the asking build first, then those it uses, since 13 |
| `EditorWindow.ConsoleLinks` `ConsoleSourceRoots` | all `SourceRoots` | a stack frame names a class, not a module; paths only, resolved off the window's thread | stays: the folders of the build that wrote the output since 13 |
| `EditorWindow.FormBoundClass` `FormsBinding` | the owner's `SourceRoots` | forms of any set may bind the class: a search in the owner's module | stays |
| `EditorWindow.Explorer` `FxmlViewFolders` | `SourceRoots` | modules without sets | removed in 16: the owning set's roots |
| `EditorWindow.JavaAdvice` | any `SourceRoots` of Java | whether the project has Java at all | stays |
| `EditorWindow.Compose` | `JvmTarget.Classpath` | the target's own, not the module's; whether a saved file is of the previewed module is `JvmFileOwners.IsOf` | stays |
| `ProjectSession` `OlderModel`, `ProjectSession.HotReload` | `Module(key)` | by key | stays |
| `ProjectSession.Tests` `RecordTestCases`, `Mcp/WayfarerTools.Build` `tests_list` | `Only(id)` | a report names a module by the id it was invoked with; of two modules of one id it is known to be neither's | stays: by id within one build's model since 13 |
| `ProjectStructureDialog.Modules` | `Module(key)`, `Module(id)`, `Modules[0]`, `Only(id)` | the row chosen, by key (what it keeps of a module too); by id where a caller has no key; the first as it opens; a library's modules by id, with the folder where two have one | stays: chooses by id |
| `ProjectStructureDialog.Modules` `Marks` | `SourceRoots` | modules without sets | removed in 16: the sets' roots |
| `Shell/Explorer/ExplorerMarks` | `SourceRoots`, `Classpath.Runtime.First` | modules without sets | removed in 16: the sets' roots |
| `Mcp/WayfarerTools` `workspace` | `SourceRoots` | the public field lists every set's folders | stays: public field |
| `Mcp/WayfarerTools.Project` `project_structure` | `SourceRoots` | the same; `addition.Modules[0]` is the one module planned | stays: public field |

## Jvm

| Place | Read | Why it is left | Final state |
| --- | --- | --- | --- |
| `JvmFileOwners`, `SourceScan` | `SourceRoots` | modules without sets, which the answers do not have | removed in 16 |
| `JvmFileOwners.Lookup`, `FxmlPreview`, `FormPreview`, `JvmProjectStructure` | `SetOf(module, "main")` | main is meant, by its key | stays |
| `SourceScan.SourceOf` | `Only(id)` | the module a result names; of two of one id, none | stays: by id within the model it is given |
| `FxmlPreview` (`JvmPreviewers.Classpath`, 85) | `module.Classpath` | what the previewer runs on where no set but main is asked of: main's own runtime, by the whole-module view | removed in 16: the main set's own entries |
| `TestInvocation.ModuleForReportPath` (`JunitTestModel`) | every module's id and folder | whose a report is, by where the build tool wrote it: a path of a report, not a source file; two that match alike are unknown | stays: the modules of the build whose tests ran |
| `JvmTarget` | `Classpath`, `SourceRoots` | the main set's own view; the debugger's other sources, last | the main set's view removed in 16; stays: the debugger's other sources, last |
| `JvmProjectStructure.TargetModules` | `Modules[0]`, root module | the only module, or the root's, where an addition names none (a write: several are refused) | stays: within one build's model |
| `JvmProjectStructure.Dependencies`, `HostProtocol`, `JvmClasspathEntry` | `ModuleRef` | what an entry is called, never what it is (`Target`, `Unresolved`) | stays: shown |
| `WorkspaceSnapshot.Module(id)`, `Called` | by id | what a person or a saved configuration says | stays: the owner beside it says the build since 13 |
| `JvmModule.Classpath` | `SourceSets` called `main` by name | derived for whole-module callers below | its own store removed in 16; stays: a view of the main set, found by `JvmTarget.SetOf` |
| `JvmBuild` (IntelliJ's javac, compile order, resources, 286–546) | `Classpath`, `SourceRoots`, `SourceSet("main")` | IntelliJ modules have one main set, and Wayfarer compiles that alone; phase 6 | stays: through the view; an IntelliJ module has one main set |
| `FormCompiler` | `Classpath.Compile`, `SourceRoots` | the IntelliJ form compiler's own, of the same main set; its kinds leave tests out, a set beside main would be flattened (IntelliJ has none) | stays: through the view |
| `ComposeHotReload` | `Classpath`, `SourceRoots` | whether a module uses Compose or is multiplatform at all | stays: through the views, of the whole module on purpose |
| `LanguageClassBridge.Parts` | `SourceRoots` | modules without sets | removed in 16: only sets are parts |
| `JvmDebugSession` | all `SourceRoots` | an attach with no target | stays: an attach with no target has every module's sources |
| `JvmLanguageClient.Model` 102, 276 | `SourceRoots` | which folders to watch; the look before the answers are made, which reads no disk | stays: folders to watch, of every module |
| `JvmLanguageClient.Model` `NameOf` | `Modules.First` by root | the name in a problem of a Java project, which knows its module's folder alone; of two modules of one folder it may name the other | stays: names equal those of the projection as long as the server has the newest model (see to do) |
| `JavaServerHeap`, `MavenProfiles`, `JdkEnvironment` | every module | of the whole project | stays |
| `JdtlsLombok` | `Classpath.Compile`, every set's | one agent for the whole server, taken as it starts: the newest of the project on purpose | stays |
| `Profiling/JvmMethodSourceResolver` | all `SourceRoots` | a recording names a class, not a module; the target's folders come first | stays: after the target's own folders |
| `Profiling/JvmProfilingLaunch`, `Profiling/JcmdClient`, `GeneratedSources` | by key | by key; tools of any module's JDK | stays |
| `JvmCompilation.Kotlin` (`JvmKotlinSettings`, phase 8) | the Kotlin compilations' settings | `KotlinWorkspaceModel` for the Kotlin server, the tests and the `EffectiveContexts` dump | stays |

## Looked at and changed

`ModuleOfFile`, `ModuleContaining`, `CurrentModule`, the `Modules.First(root…)` of the Explorer, the scans of `PackageOf`, `GuiFormPackage`, `FxmlViewFolders`, `ClassRoots`, `FormClassSource`, `KeptScope`, `JavaImportProblem.For`,
`DiscoverTestsForAgent`, `CollectClosedKotlinFiles`, `SourceLanguages` and both "is it mixed" walks are gone or stand on `JvmFileOwners`/`SourceScan`.
