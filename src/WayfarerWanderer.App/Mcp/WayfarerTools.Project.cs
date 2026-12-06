using System.ComponentModel;
using System.Globalization;
using System.Xml;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Mcp;

/// <summary>Java/JVM project tools: Maven Central search and library addition (<c>library_search</c>,
/// <c>library_add</c>), installed/missing JDK inventory (<c>jdks</c>), and read/write Project Structure
/// (<c>project_structure</c>).</summary>
public sealed partial class WayfarerTools
{
    [McpServerTool(Name = McpTools.LibrarySearch, Title = "Search Maven Central", ReadOnly = true), Description(
        "Searches Maven Central for JVM libraries by keywords (e.g. 'jackson databind') or group:artifact, returning " +
        "matching artifacts with their latest versions. With versions true and a group:artifact query, lists available " +
        "versions newest first. Asks Maven Central only, so it stays allowed on untrusted folders.")]
    public Task<CallToolResult> LibrarySearch(
        string query,
        int limit = 20,
        [Description("When true with group:artifact, list versions of that artifact newest first")] bool versions = false,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new ArgumentException("query names what to search for on Maven Central", nameof(query));
        }
        int rows = Math.Clamp(limit, 1, 100);
        MavenCentral central = window.MavenCentralClient ?? new MavenCentral(JdkDownloads.Http);
        try
        {
            if (versions)
            {
                string[] parts = query.Trim().Split(':');
                if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
                {
                    throw new ArgumentException("versions true requires query as group:artifact", nameof(query));
                }
                IReadOnlyList<string> foundVersions = await central.VersionsAsync(parts[0].Trim(), parts[1].Trim(), rows, cancel);
                if (foundVersions.Count == 0)
                {
                    return new CallToolResult { Content = [new TextContentBlock { Text = $"No versions found on Maven Central for {parts[0].Trim()}:{parts[1].Trim()}" }] };
                }
                return Held(foundVersions, "version", "limit narrows them");
            }

            IReadOnlyList<MavenArtifact> found = await central.SearchAsync(query, rows, cancel);
            if (found.Count == 0)
            {
                return new CallToolResult { Content = [new TextContentBlock { Text = $"Maven Central found nothing for '{query.Trim()}'" }] };
            }
            List<MavenArtifactInfo> items = [.. found.Select(a => new MavenArtifactInfo(a.Group, a.Artifact, a.Latest, a.Coordinates(a.Latest)))];
            return Held(items, "artifact", "a narrower query or smaller limit lists fewer");
        }
        catch (MavenSearchFailed failed)
        {
            throw new InvalidOperationException(failed.Message);
        }
    });

    [McpServerTool(Name = McpTools.LibraryAdd, Title = "Add a Maven library", Destructive = true), Description(
        "Adds a Maven library (coordinates: group:artifact:version) to the project and re-imports it. On an IntelliJ IDEA " +
        "project, writes .idea/libraries/<name>.xml (optionally fetching sources/javadoc into the local repository) and adds " +
        "the dependency to module (or every module when omitted). On Maven (pom.xml) or Gradle (build.gradle / build.gradle.kts), " +
        "inserts the dependency into the target module's build file as one Undo step, saves it, and re-imports. Refused while " +
        "the folder is untrusted.")]
    public Task<LibraryAddedInfo> LibraryAdd(
        string coordinates,
        string? module = null,
        string? scope = null,
        bool transitive = true,
        bool sources = true,
        bool javadoc = false,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        BuildDependencyEdits.Coordinates coords = BuildDependencyEdits.ParseCoordinates(coordinates);
        ProjectSession session = await WithServerAsync((say, withinLimit) => window.AgentSessionAsync(say, withinLimit), cancel);
        WorkspaceSnapshot snapshot = session.Snapshot ?? throw new InvalidOperationException($"{session.Name}'s project has not been imported yet");
        string root = session.Root;

        if (snapshot.BuildSystem == JvmBuildSystem.Idea)
        {
            string scopeName = (scope?.Trim().ToUpperInvariant()) is { Length: > 0 } s ? s : "COMPILE";
            if (!IdeaProjectWriter.Scopes.Contains(scopeName))
            {
                throw new ArgumentException($"scope '{scope}' is none of {string.Join(", ", IdeaProjectWriter.Scopes)}", nameof(scope));
            }
            List<JvmModule> targetModules = ResolveTargetModules(snapshot, module, allWhenNull: true);
            List<string> imls = [];
            foreach (JvmModule target in targetModules)
            {
                string iml = PathNames.Canonical(ProjectStructureDialog.ImlOf(target));
                if (!File.Exists(iml))
                {
                    throw new InvalidOperationException($"Module '{target.Name}' has no .iml file at {Relative(iml)}");
                }
                ResolveChange(iml);
                imls.Add(iml);
            }
            ValidateIdeaPath(Path.Combine(root, ".idea"), forWrite: true);
            ValidateIdeaPath(Path.Combine(root, ".idea", "libraries"), forWrite: true);
            List<string> notes = [];
            if (sources || javadoc)
            {
                MavenCentral central = window.MavenCentralClient ?? new MavenCentral(JdkDownloads.Http);
                string local = window.MavenLocalRepository ?? MavenCentral.LocalRepository();
                if (sources)
                {
                    try { await central.FetchAsync(coords.Full, "sources", local, cancel); }
                    catch (MavenSearchFailed missing) { sources = false; notes.Add(missing.Message); }
                }
                if (javadoc)
                {
                    try { await central.FetchAsync(coords.Full, "javadoc", local, cancel); }
                    catch (MavenSearchFailed missing) { javadoc = false; notes.Add(missing.Message); }
                }
            }
            EnsureCurrent(session, cancel);
            ValidateIdeaPath(Path.Combine(root, ".idea"), forWrite: true);
            ValidateIdeaPath(Path.Combine(root, ".idea", "libraries"), forWrite: true);
            foreach (IdeaProjectLibrary existing in SafeIdeaLibraries(root))
            {
                ValidateIdeaPath(existing.File, forWrite: true);
            }
            IdeaProjectLibrary library = IdeaProjectWriter.AddMavenLibrary(root, coords.Full, transitive, sources, javadoc);
            foreach (string iml in imls)
            {
                IdeaProjectWriter.AddDependency(iml, library.Name, scopeName);
            }
            await window.ReimportForAgentAsync(session, cancel);
            List<string> touched = [Relative(library.File), .. imls.Select(Relative)];
            return new LibraryAddedInfo(coords.Full, "Idea", [.. targetModules.Select(m => m.Name)], scopeName, touched,
                notes.Count == 0 ? $"Added {coords.Full} to {Plural.Of(targetModules.Count, "module")}" : $"Added {coords.Full}; {string.Join(" ", notes)}");
        }

        if (snapshot.BuildSystem == JvmBuildSystem.Maven)
        {
            JvmModule target = ResolveTargetModules(snapshot, module, allWhenNull: false)[0];
            string pom = PathNames.Canonical(Path.Combine(target.Root, "pom.xml"));
            if (!File.Exists(pom))
            {
                throw new InvalidOperationException($"No pom.xml found for module '{target.Name}' at {Relative(pom)}");
            }
            ResolveChange(pom);
            OpenDocument open = window.OpenDocumentBehind(pom);
            if (open.Text.IsReadOnly)
            {
                throw new InvalidOperationException($"{Relative(pom)} is read-only");
            }
            string before = open.Text.Snapshot.ToString();
            string after = BuildDependencyEdits.AddToPom(before, coords, scope, transitive);
            window.ApplyEditsAsOneUndo(open, [new TextEdit(0, before.Length, after)]);
            (string? refused, _) = window.SaveDocumentForAgent(open);
            if (refused is not null)
            {
                throw new InvalidOperationException($"Updated {Relative(pom)}, but could not save it: {refused}");
            }
            await window.ReimportForAgentAsync(session, cancel);
            return new LibraryAddedInfo(coords.Full, "Maven", [target.Name], BuildDependencyEdits.MavenScope(scope) ?? "compile", [Relative(pom)],
                $"Added {coords.Full} to {Relative(pom)}");
        }

        if (snapshot.BuildSystem == JvmBuildSystem.Gradle)
        {
            JvmModule target = ResolveTargetModules(snapshot, module, allWhenNull: false)[0];
            string kts = Path.Combine(target.Root, "build.gradle.kts");
            string groovy = Path.Combine(target.Root, "build.gradle");
            bool kotlinDsl = File.Exists(kts);
            string buildFile = PathNames.Canonical(kotlinDsl ? kts : groovy);
            if (!File.Exists(buildFile))
            {
                throw new InvalidOperationException($"No build.gradle or build.gradle.kts found for module '{target.Name}'");
            }
            ResolveChange(buildFile);
            OpenDocument open = window.OpenDocumentBehind(buildFile);
            if (open.Text.IsReadOnly)
            {
                throw new InvalidOperationException($"{Relative(buildFile)} is read-only");
            }
            string before = open.Text.Snapshot.ToString();
            string after = BuildDependencyEdits.AddToGradle(before, kotlinDsl, coords, scope, transitive);
            window.ApplyEditsAsOneUndo(open, [new TextEdit(0, before.Length, after)]);
            (string? refused, _) = window.SaveDocumentForAgent(open);
            if (refused is not null)
            {
                throw new InvalidOperationException($"Updated {Relative(buildFile)}, but could not save it: {refused}");
            }
            await window.ReimportForAgentAsync(session, cancel);
            return new LibraryAddedInfo(coords.Full, "Gradle", [target.Name], BuildDependencyEdits.GradleConfiguration(scope), [Relative(buildFile)],
                $"Added {coords.Full} to {Relative(buildFile)}");
        }

        throw new InvalidOperationException($"Unsupported build system '{snapshot.BuildSystem}'");
    });

    [McpServerTool(Name = McpTools.Jdks, Title = "Installed and missing JDKs", ReadOnly = true), Description(
        "Lists every JDK known to Wayfarer (kept and detected), any missing kept JDKs, which JDK runs Wayfarer's tools " +
        "(tooling), which JDK the open project uses, and any missing JDK requirements of the open workspace.")]
    public Task<JdksAnswer> Jdks(CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        await OpenedAsync(cancel);
        string? root = window.Session?.Root;
        string? projectJdk = root is null ? null : CurrentProjectJdkName(root, window.Session?.Snapshot);
        string? toolingName = JdkEnvironment.Current.Registry.ToolingName;
        string? automaticTooling = null;
        if (toolingName is null)
        {
            try
            {
                ToolingJvm jvm = JdkEnvironment.Current.FindTooling();
                automaticTooling = $"Java {jvm.Feature} ({jvm.Home})";
            }
            catch (ToolingJvmMissingException)
            {
                automaticTooling = null;
            }
        }
        List<JdkInfo> installed = [.. JdkEnvironment.Current.Registry.All()
            .OrderByDescending(j => j.Feature)
            .ThenBy(j => j.Name, StringComparer.OrdinalIgnoreCase)
            .Select(j => new JdkInfo(
                j.Name,
                j.Version,
                j.Feature,
                j.Vendor,
                JdkRegistry.Distribution(j.Vendor),
                j.Home,
                j.Origin.ToString().ToLowerInvariant(),
                j.Sources is not null,
                string.Equals(j.Name, toolingName, StringComparison.OrdinalIgnoreCase),
                projectJdk is not null && string.Equals(j.Name, projectJdk, StringComparison.OrdinalIgnoreCase)))];
        List<MissingJdkEntry> missingKept = [.. JdkEnvironment.Current.Registry.MissingKept()
            .Select(m => new MissingJdkEntry(m.Name, m.Home, m.Origin.ToString().ToLowerInvariant()))];
        List<string> workspaceMissing = window.Session is { IsTrusted: true, Snapshot: { } snapshot }
            ? [.. JdkEnvironment.Current.Missing(snapshot).Select(m => m.Module is null ? m.Requirement.Describe() : $"{m.Module}: {m.Requirement.Describe()}")]
            : [];
        return new JdksAnswer(toolingName, automaticTooling, projectJdk, installed, missingKept, workspaceMissing);
    });

    [McpServerTool(Name = McpTools.JavaImportStatus, Title = "Why the Java editor cannot see libraries", ReadOnly = true), Description(
        "Tells why Wayfarer's Java editor may not resolve the open project's libraries though Wayfarer's own Gradle/Maven import works. " +
        "Returns the Eclipse JDT LS in use (version, where it came from: WAYFARER_JDTLS_HOME, Wayfarer's own copy, VS Code's redhat.java or a " +
        "folder; its bundled Gradle Tooling API), the copies installed, the Settings choice, the Java version each module asks for, the import " +
        "problems the server's log and classpath gave (each with its details), Wayfarer's advice and whether its own JDT LS would import the " +
        "build, the server's log path and its error entries for this run. A null advice means nothing is wrong or known to go wrong.")]
    public Task<JavaImportStatusAnswer> JavaImportStatus(
        [Description("Most error entries of the server's log to return, newest last (default 5, 0 for none)")] int logEntries = 5,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        await OpenedAsync(cancel);
        ProjectSession session = window.Session ?? throw new InvalidOperationException($"{Refusals.NoFolder}: open opens one");
        if (session.IsTrusted && session.IsImporting) await session.WaitForImportAsync(cancel);
        EnsureCurrent(session, cancel);
        JvmLanguageClient? client = window.JavaLanguageClient;
        JavaImportAdvice? advice = window.JavaAdvice;
        var (own, code) = JdtlsInstalls.Candidates();
        string? log = client?.ServerLogPath;
        JavaServerAnswer? Server(JdtlsInstall? install) => install is null ? null
            : new(install.Description, install.Home, install.Source.ToString(), install.Version?.ToString(), install.ToolingApi?.ToString(), install.KnownNewestJava);
        IReadOnlyList<JavaImportProblem> problems = client?.JavaImportProblems ?? [];
        return new JavaImportStatusAnswer(
            Server(client?.JdtlsInstall ?? JdtlsInstalls.Find()), client is not null, Server(own), Server(code),
            window.SettingsKept.Value.JavaLanguageServer.ToString(), Environment.GetEnvironmentVariable(JdtlsInstalls.Variable),
            session.Snapshot is { } model ? [.. model.Modules.Select(m => new JavaModuleLevel(m.Name, m.CompileToolchain.LanguageVersion))] : [],
            [.. problems.Select(p => new JavaImportProblemAnswer(p.ModuleRoot is null ? null : Relative(p.ModuleRoot), p.Summary, p.Details, p.Cause?.ToString()))],
            advice is null ? null : new JavaAdviceAnswer(advice.Title, advice.Explanation, advice.OfferWayfarerServer, JavaImportAdvice.WayfarerServer.ToString(), advice.Java),
            log, log is null ? [] : JavaServerLog.Errors(log, Math.Clamp(logEntries, 0, 50)));
    });

    [McpServerTool(Name = McpTools.ProjectStructure, Title = "Read or edit Project Structure", Destructive = true), Description(
        "Reads or edits the open project's Project Structure (as File › Project Structure shows it). " +
        "With action omitted or 'read', returns the project's build system, JDK, language level, compiler output, modules " +
        "(JDK, source folders, dependencies, problems), project libraries, and problems. " +
        "Write actions (re-importing when the folder is trusted): " +
        "'set_project_jdk' (jdk, optional languageLevel on IntelliJ projects), " +
        "'set_language_level' (languageLevel, IntelliJ projects), " +
        "'set_compiler_output' (path, IntelliJ projects), " +
        "'set_module_jdk' (module, jdk or null/'inherit', IntelliJ projects), " +
        "'mark_folder' (module, path, kind: Sources|Tests|Resources|Test Resources|Excluded|null, IntelliJ projects), " +
        "'add_dependency' (module, library, optional scope: COMPILE|TEST|RUNTIME|PROVIDED, IntelliJ projects), " +
        "'set_dependency_scope' (module, library, scope, optional dependencyType: library|module, IntelliJ projects), " +
        "'remove_dependency' (module, library, IntelliJ projects), " +
        "'remove_library' (library, IntelliJ projects).")]
    public Task<ProjectStructureInfo> ProjectStructure(
        string? action = null,
        string? jdk = null,
        int? languageLevel = null,
        string? path = null,
        string? module = null,
        string? kind = null,
        string? library = null,
        string? scope = null,
        string? dependencyType = null,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        await OpenedAsync(cancel);
        ProjectSession session = window.Session ?? throw new InvalidOperationException($"{Refusals.NoFolder}: open opens one");
        if (session.IsTrusted && session.IsImporting)
        {
            await session.WaitForImportAsync(cancel);
        }
        EnsureCurrent(session, cancel);
        string root = session.Root;
        WorkspaceSnapshot? snapshot = session.Snapshot;
        bool isIdea = snapshot?.BuildSystem == JvmBuildSystem.Idea || (snapshot is null && Directory.Exists(Path.Combine(root, ".idea")));
        string normalized = string.IsNullOrWhiteSpace(action)
            ? "read"
            : action.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');

        if (normalized == "read")
        {
            return BuildProjectStructureInfo(root, snapshot, isIdea);
        }

        if (!session.IsTrusted)
        {
            throw new InvalidOperationException(Refusals.Untrusted);
        }

        switch (normalized)
        {
            case "set_project_jdk":
            {
                string chosenJdk = ResolveKnownJdkName(jdk ?? throw new ArgumentException("set_project_jdk requires jdk", nameof(jdk)));
                if (isIdea)
                {
                    if (languageLevel is int lvl && lvl < 8)
                    {
                        throw new ArgumentException($"languageLevel {lvl} is invalid; give 8 or higher", nameof(languageLevel));
                    }
                    ValidateIdeaPath(Path.Combine(root, ".idea", "misc.xml"), forWrite: true);
                    IdeaProjectWriter.SetProjectJdk(root, chosenJdk, languageLevel);
                }
                else
                {
                    if (languageLevel is not null)
                    {
                        throw new ArgumentException("languageLevel can only be edited on IntelliJ projects; edit pom.xml or build.gradle for Maven/Gradle", nameof(languageLevel));
                    }
                    JdkEnvironment.Current.Choices.Choose(root, chosenJdk);
                }
                break;
            }
            case "set_language_level":
            {
                RequireIdeaProject(isIdea, normalized);
                int level = languageLevel ?? throw new ArgumentException("set_language_level requires languageLevel", nameof(languageLevel));
                if (level < 8)
                {
                    throw new ArgumentException($"languageLevel {level} is invalid; give 8 or higher", nameof(languageLevel));
                }
                ValidateIdeaPath(Path.Combine(root, ".idea", "misc.xml"), forWrite: true);
                string currentJdk = CurrentProjectJdkName(root, snapshot)
                    ?? throw new InvalidOperationException("No project JDK is set; set_project_jdk first");
                IdeaProjectWriter.SetProjectJdk(root, currentJdk, level);
                break;
            }
            case "set_compiler_output":
            {
                RequireIdeaProject(isIdea, normalized);
                if (string.IsNullOrWhiteSpace(path))
                {
                    throw new ArgumentException("set_compiler_output requires path", nameof(path));
                }
                ValidateIdeaPath(Path.Combine(root, ".idea", "misc.xml"), forWrite: true);
                string full = PathNames.Canonical(Named(path));
                ResolveChange(full);
                IdeaProjectWriter.SetOutput(root, full);
                break;
            }
            case "set_module_jdk":
            {
                RequireIdeaProject(isIdea, normalized);
                string iml = RequireModuleIml(snapshot, module);
                string? targetJdk = string.IsNullOrWhiteSpace(jdk) || jdk.Equals("inherit", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : ResolveKnownJdkName(jdk);
                IdeaProjectWriter.SetModuleJdk(iml, targetJdk);
                break;
            }
            case "mark_folder":
            {
                RequireIdeaProject(isIdea, normalized);
                string iml = RequireModuleIml(snapshot, module);
                if (string.IsNullOrWhiteSpace(path))
                {
                    throw new ArgumentException("mark_folder requires path", nameof(path));
                }
                string folder = PathNames.Canonical(Named(path));
                ResolveChange(folder);
                string? folderKind = string.IsNullOrWhiteSpace(kind) || kind.Equals("unmark", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : IdeaProjectWriter.FolderKinds.FirstOrDefault(k => k.Equals(kind.Trim(), StringComparison.OrdinalIgnoreCase))
                      ?? throw new ArgumentException($"kind '{kind}' is none of {string.Join(", ", IdeaProjectWriter.FolderKinds)}, or unmark", nameof(kind));
                IdeaProjectWriter.SetSourceFolder(iml, folder, folderKind);
                break;
            }
            case "add_dependency":
            {
                RequireIdeaProject(isIdea, normalized);
                string iml = RequireModuleIml(snapshot, module);
                if (string.IsNullOrWhiteSpace(library))
                {
                    throw new ArgumentException("add_dependency requires library", nameof(library));
                }
                if (!SafeIdeaLibraries(root).Any(l => l.Name == library))
                {
                    throw new ArgumentException($"No project library named '{library}' exists; library_add adds one", nameof(library));
                }
                string scopeName = NormalizeIdeaScope(scope);
                IdeaProjectWriter.AddDependency(iml, library, scopeName);
                break;
            }
            case "set_dependency_scope":
            {
                RequireIdeaProject(isIdea, normalized);
                string iml = RequireModuleIml(snapshot, module);
                if (string.IsNullOrWhiteSpace(library))
                {
                    throw new ArgumentException("set_dependency_scope requires library", nameof(library));
                }
                string type = string.IsNullOrWhiteSpace(dependencyType) ? "library" : dependencyType.Trim().ToLowerInvariant();
                if (type is not ("library" or "module"))
                {
                    throw new ArgumentException("dependencyType must be 'library' or 'module'", nameof(dependencyType));
                }
                string scopeName = NormalizeIdeaScope(scope ?? throw new ArgumentException("set_dependency_scope requires scope", nameof(scope)));
                IdeaProjectWriter.SetDependencyScope(iml, type, library, scopeName);
                break;
            }
            case "remove_dependency":
            {
                RequireIdeaProject(isIdea, normalized);
                string iml = RequireModuleIml(snapshot, module);
                if (string.IsNullOrWhiteSpace(library))
                {
                    throw new ArgumentException("remove_dependency requires library", nameof(library));
                }
                IdeaProjectWriter.RemoveDependency(iml, library);
                break;
            }
            case "remove_library":
            {
                RequireIdeaProject(isIdea, normalized);
                if (string.IsNullOrWhiteSpace(library))
                {
                    throw new ArgumentException("remove_library requires library", nameof(library));
                }
                ValidateIdeaPath(Path.Combine(root, ".idea"), forWrite: true);
                ValidateIdeaPath(Path.Combine(root, ".idea", "libraries"), forWrite: true);
                List<IdeaProjectLibrary> matching = [.. SafeIdeaLibraries(root).Where(l => l.Name == library)];
                if (matching.Count == 0)
                {
                    throw new ArgumentException($"No project library named '{library}' exists", nameof(library));
                }
                foreach (IdeaProjectLibrary lib in matching)
                {
                    ValidateIdeaPath(lib.File, forWrite: true);
                }
                string[] imls = [.. (snapshot?.Modules ?? []).Select(ProjectStructureDialog.ImlOf).Where(File.Exists).Distinct(PathNames.Comparer)];
                foreach (string iml in imls)
                {
                    ValidateIdeaPath(iml, forWrite: true);
                }
                IdeaProjectWriter.RemoveLibrary(root, library, imls);
                break;
            }
            default:
                throw new ArgumentException(
                    $"Unknown project_structure action '{action}'; valid actions are read, set_project_jdk, set_language_level, " +
                    "set_compiler_output, set_module_jdk, mark_folder, add_dependency, set_dependency_scope, remove_dependency, remove_library",
                    nameof(action));
        }

        await window.ReimportForAgentAsync(session, cancel);
        return BuildProjectStructureInfo(root, session.Snapshot, isIdea);
    });

    private ProjectStructureInfo BuildProjectStructureInfo(string root, WorkspaceSnapshot? snapshot, bool isIdea)
    {
        string? projectJdk = CurrentProjectJdkName(root, snapshot);
        int? languageLevel = snapshot?.Modules.FirstOrDefault()?.CompileToolchain.LanguageVersion;
        string? compilerOutput = isIdea ? Relative(snapshot?.OutputRoot ?? Path.Combine(root, "out")) : null;

        List<ProjectModuleStructure> modules = [];
        foreach (JvmModule m in snapshot?.Modules ?? [])
        {
            string iml = ProjectStructureDialog.ImlOf(m);
            bool hasIml = isIdea && File.Exists(iml) && IsIdeaPathReadable(iml);
            string? ownJdk = hasIml ? IdeaProjectWriter.ModuleJdk(iml) : null;
            bool inheritsJdk = hasIml && ownJdk is null;
            string? jdkLabel = inheritsJdk ? projectJdk : ownJdk ?? m.CompileToolchain.Home;

            List<ModuleFolderInfo> folders = hasIml
                ? [.. IdeaProjectWriter.SourceFolders(iml).Select(f => new ModuleFolderInfo(Relative(f.Folder), f.Kind))]
                : [.. m.SourceRoots.Select(s => new ModuleFolderInfo(Relative(s.Path), s.Kind.ToString()))];

            JvmSourceSet? mainSet = m.SourceSet("main");
            List<ModuleDependencyInfo> deps = hasIml
                ? [.. ProjectStructureDialog.OrderEntries(iml).Select(e => new ModuleDependencyInfo(e.Name, e.Type, e.Scope))]
                : [
                    .. (mainSet?.CompileClasspath ?? []).Select(c => new ModuleDependencyInfo(c.Coordinates ?? c.ModuleRef ?? Path.GetFileName(c.Path), c.ModuleRef is not null ? "module" : "library", "COMPILE")),
                    .. (mainSet?.RuntimeClasspath ?? []).Where(r => (mainSet?.CompileClasspath ?? []).All(c => !PathNames.Same(c.Path, r.Path)) && r.ModuleRef != m.Id + ":main")
                        .Select(r => new ModuleDependencyInfo(r.Coordinates ?? r.ModuleRef ?? Path.GetFileName(r.Path), r.ModuleRef is not null ? "module" : "library", "RUNTIME")),
                ];

            IReadOnlyList<string> problems = ProjectStructureDialog.ModuleProblems(m);
            modules.Add(new ProjectModuleStructure(m.Id, m.Name, Relative(m.Root), jdkLabel, inheritsJdk, m.CompileToolchain.LanguageVersion, folders, deps, problems));
        }

        List<ProjectLibraryInfo> libraries = isIdea
            ? [.. SafeIdeaLibraries(root).Select(l => new ProjectLibraryInfo(l.Name, l.MavenId, [.. l.Classes.Select(ProjectStructureDialog.RootName)]))]
            : [];

        List<string> allProblems = [.. modules.SelectMany(m => m.Problems.Select(p => $"{m.Name}: {p}"))];
        if (snapshot is not null)
        {
            foreach (MissingJdk missing in JdkEnvironment.Current.Missing(snapshot))
            {
                string line = missing.Module is null ? $"Missing JDK: {missing.Requirement.Describe()}" : $"{missing.Module}: Missing JDK {missing.Requirement.Describe()}";
                if (!allProblems.Contains(line))
                {
                    allProblems.Add(line);
                }
            }
        }

        return new ProjectStructureInfo(
            root,
            Path.GetFileName(root),
            snapshot?.BuildSystem.ToString() ?? (isIdea ? "Idea" : "NotImported"),
            isIdea,
            projectJdk,
            languageLevel,
            compilerOutput,
            modules,
            libraries,
            allProblems);
    }

    private static List<JvmModule> ResolveTargetModules(WorkspaceSnapshot snapshot, string? module, bool allWhenNull)
    {
        if (snapshot.Modules.Count == 0)
        {
            throw new InvalidOperationException("The project has no modules");
        }
        if (string.IsNullOrWhiteSpace(module))
        {
            if (allWhenNull)
            {
                return [.. snapshot.Modules];
            }
            if (snapshot.Modules.Count == 1)
            {
                return [snapshot.Modules[0]];
            }
            JvmModule? rootModule = snapshot.Modules.FirstOrDefault(m => PathNames.Same(m.Root, snapshot.Root));
            return rootModule is not null
                ? [rootModule]
                : throw new ArgumentException($"The project has {snapshot.Modules.Count} modules ({string.Join(", ", snapshot.Modules.Select(m => m.Name))}): specify module", nameof(module));
        }
        JvmModule? matched = snapshot.Modules.FirstOrDefault(m => m.Id.Equals(module, StringComparison.OrdinalIgnoreCase)
            || m.Name.Equals(module, StringComparison.OrdinalIgnoreCase));
        return matched is not null
            ? [matched]
            : throw new ArgumentException($"No module named '{module}'; modules are: {string.Join(", ", snapshot.Modules.Select(m => m.Name))}", nameof(module));
    }

    private string RequireModuleIml(WorkspaceSnapshot? snapshot, string? module)
    {
        if (snapshot is null)
        {
            throw new InvalidOperationException("The project has not been imported yet");
        }
        JvmModule target = ResolveTargetModules(snapshot, module, allWhenNull: false)[0];
        string iml = PathNames.Canonical(ProjectStructureDialog.ImlOf(target));
        if (!File.Exists(iml))
        {
            throw new InvalidOperationException($"Module '{target.Name}' has no .iml file at {Relative(iml)}");
        }
        ResolveChange(iml);
        return iml;
    }

    private static void RequireIdeaProject(bool isIdea, string action)
    {
        if (!isIdea)
        {
            throw new InvalidOperationException($"{action} is only editable on IntelliJ IDEA projects; edit pom.xml or build.gradle directly for Maven/Gradle");
        }
    }

    private static string ResolveKnownJdkName(string name)
    {
        if (JdkEnvironment.Current.Registry.Named(name) is null)
        {
            throw new ArgumentException($"No JDK named '{name}' is registered; jdks lists available JDKs", nameof(name));
        }
        return ProjectStructureDialog.KeptName(name);
    }

    private static string NormalizeIdeaScope(string? scope)
    {
        string value = string.IsNullOrWhiteSpace(scope) ? "COMPILE" : scope.Trim().ToUpperInvariant();
        return IdeaProjectWriter.Scopes.Contains(value)
            ? value
            : throw new ArgumentException($"scope '{scope}' is none of {string.Join(", ", IdeaProjectWriter.Scopes)}", nameof(scope));
    }

    private string? CurrentProjectJdkName(string root, WorkspaceSnapshot? snapshot)
    {
        bool isIdea = snapshot?.BuildSystem == JvmBuildSystem.Idea || (snapshot is null && Directory.Exists(Path.Combine(root, ".idea")));
        if (isIdea)
        {
            string misc = Path.Combine(root, ".idea", "misc.xml");
            if (!File.Exists(misc) || !IsIdeaPathReadable(misc))
            {
                return null;
            }
            try
            {
                XmlDocument document = new() { XmlResolver = null };
                using XmlReader reader = XmlReader.Create(misc, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                document.Load(reader);
                return document.GetElementsByTagName("component").OfType<XmlElement>()
                    .FirstOrDefault(c => c.GetAttribute("name") == "ProjectRootManager")?.GetAttribute("project-jdk-name") is { Length: > 0 } value
                    ? value
                    : null;
            }
            catch (Exception unreadable) when (unreadable is XmlException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        return JdkEnvironment.Current.Choices.Chosen(root) ?? JdkEnvironment.Current.ProjectRequirement(root)?.Name ?? JdkEnvironment.Current.ResolveProject(root)?.Name;
    }

    private bool IsIdeaPathReadable(string path)
    {
        string check = File.Exists(path) || Directory.Exists(path) ? PathNames.Canonical(path) : ExistingAncestorCanonical(path);
        return AgentReach.Reads(check, window.Folder);
    }

    private void ValidateIdeaPath(string path, bool forWrite)
    {
        string? folder = window.Folder;
        string check = File.Exists(path) || Directory.Exists(path) ? PathNames.Canonical(path) : ExistingAncestorCanonical(path);
        bool allowed = forWrite ? AgentReach.Changes(check, folder) : AgentReach.Reads(check, folder);
        if (!allowed)
        {
            throw new InvalidOperationException($"{path} resolves outside {folder ?? "the open folder"}, which is all an agent may {(forWrite ? "change" : "read")}");
        }
        if (forWrite)
        {
            string parent = ExistingAncestorCanonical(Path.GetDirectoryName(Path.GetFullPath(path)) ?? path);
            if (!AgentReach.Changes(parent, folder))
            {
                throw new InvalidOperationException($"{path}'s folder resolves outside {folder ?? "the open folder"}, which is all an agent may change");
            }
        }
    }

    private IReadOnlyList<IdeaProjectLibrary> SafeIdeaLibraries(string root)
    {
        string ideaDir = Path.Combine(root, ".idea");
        string librariesDir = Path.Combine(ideaDir, "libraries");
        if (!Directory.Exists(librariesDir) || !IsIdeaPathReadable(ideaDir) || !IsIdeaPathReadable(librariesDir))
        {
            return [];
        }
        return [.. IdeaProjectWriter.Libraries(root).Where(l => IsIdeaPathReadable(l.File))];
    }

    private static string ExistingAncestorCanonical(string path)
    {
        string? current = Path.GetFullPath(path);
        while (current is not null && !File.Exists(current) && !Directory.Exists(current))
        {
            current = Path.GetDirectoryName(current);
        }
        return current is null ? Path.GetFullPath(path) : PathNames.Canonical(current);
    }
}

public sealed record MavenArtifactInfo(string Group, string Artifact, string Latest, string Coordinates);

public sealed record LibraryAddedInfo(string Coordinates, string BuildSystem, IReadOnlyList<string> Modules, string Scope, IReadOnlyList<string> Files, string Message);

public sealed record JdkInfo(string Name, string Version, int Feature, string? Vendor, string Distribution, string Home, string Origin, bool HasSources, bool IsTooling, bool IsProjectJdk);

public sealed record MissingJdkEntry(string Name, string Home, string Origin);

public sealed record JavaImportStatusAnswer(
    JavaServerAnswer? Server,
    bool Running,
    JavaServerAnswer? WayfarerCopy,
    JavaServerAnswer? VsCodeCopy,
    string SettingsChoice,
    string? JdtlsHomeVariable,
    IReadOnlyList<JavaModuleLevel> Modules,
    IReadOnlyList<JavaImportProblemAnswer> Problems,
    JavaAdviceAnswer? Advice,
    string? LogPath,
    IReadOnlyList<string> LogErrors);

public sealed record JavaServerAnswer(string Description, string Home, string Source, string? Version, string? GradleToolingApi, int? KnownNewestJava);

public sealed record JavaModuleLevel(string Module, int? JavaVersion);

public sealed record JavaImportProblemAnswer(string? Module, string Summary, string Details, string? Cause);

public sealed record JavaAdviceAnswer(string Title, string Explanation, bool WayfarerServerImportsIt, string WayfarerServerVersion, int? Java);

public sealed record JdksAnswer(
    string? ToolingJdk,
    string? AutomaticTooling,
    string? ProjectJdk,
    IReadOnlyList<JdkInfo> Installed,
    IReadOnlyList<MissingJdkEntry> MissingKept,
    IReadOnlyList<string> WorkspaceMissing);

public sealed record ModuleFolderInfo(string Path, string Kind);

public sealed record ModuleDependencyInfo(string Name, string Type, string Scope);

public sealed record ProjectModuleStructure(
    string Id,
    string Name,
    string Path,
    string? Jdk,
    bool InheritsProjectJdk,
    int? LanguageLevel,
    IReadOnlyList<ModuleFolderInfo> SourceFolders,
    IReadOnlyList<ModuleDependencyInfo> Dependencies,
    IReadOnlyList<string> Problems);

public sealed record ProjectLibraryInfo(string Name, string? MavenId, IReadOnlyList<string> Classes);

public sealed record ProjectStructureInfo(
    string Root,
    string Name,
    string BuildSystem,
    bool Editable,
    string? ProjectJdk,
    int? LanguageLevel,
    string? CompilerOutput,
    IReadOnlyList<ProjectModuleStructure> Modules,
    IReadOnlyList<ProjectLibraryInfo> Libraries,
    IReadOnlyList<string> Problems);
