using System.ComponentModel;
using System.Text.Json.Serialization;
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
        "the dependency to module, by its name or its folder in full (or every module when omitted). On Maven (pom.xml) or Gradle (build.gradle / build.gradle.kts), " +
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
        module = await ModuleAskedAsync(module, cancel);
        ProjectSession session = await WithServerAsync((say, withinLimit) => window.AgentSessionAsync(say, withinLimit, module), cancel);
        SelectedBuild of;
        if (session.Linked.HasLinks && !string.IsNullOrWhiteSpace(module))
        {
            (of, JvmModule named, _) = EditorWindow.AgentModule(session, module.Trim());
            module = named.Id;
        }
        else
        {
            of = window.AgentProjectBuild(session);
        }
        if (of.WhyNotEdit() is { } refusedOf)
        {
            throw new InvalidOperationException(refusedOf);
        }
        WorkspaceSnapshot snapshot = of.Snapshot;
        string root = of.IsLink ? snapshot.Root : session.Root;
        DependencyAddition addition = JvmProjectStructure.PlanDependencyAddition(snapshot, coordinates, module, scope, transitive, sources, javadoc);

        if (addition.BuildSystem == JvmBuildSystem.Idea)
        {
            List<string> imls = [];
            bool Moved() => of.Owner is not null && !addition.Modules.Select(target => PathNames.Canonical(JvmProjectStructure.ImlOf(target))).SequenceEqual(imls, PathNames.Comparer);
            foreach (JvmModule target in addition.Modules)
            {
                string iml = PathNames.Canonical(JvmProjectStructure.ImlOf(target));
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
            if (addition.Sources || addition.Javadoc)
            {
                MavenCentral central = window.MavenCentralClient ?? new MavenCentral(JdkDownloads.Http);
                string local = window.MavenLocalRepository ?? MavenCentral.LocalRepository();
                if (addition.Sources)
                {
                    try { await central.FetchAsync(addition.Coordinates.Full, "sources", local, cancel); }
                    catch (MavenSearchFailed missing) { addition = addition with { Sources = false }; notes.Add(missing.Message); }
                }
                if (addition.Javadoc)
                {
                    try { await central.FetchAsync(addition.Coordinates.Full, "javadoc", local, cancel); }
                    catch (MavenSearchFailed missing) { addition = addition with { Javadoc = false }; notes.Add(missing.Message); }
                }
            }
            if (of.Owner is not null && window.BuildFileEditing is { } editingIdea) await editingIdea();
            EnsureCurrent(session, cancel);
            EnsureEditable(of, JvmProjectStructure.IdeaFiles(snapshot));
            if (Moved())
            {
                throw new InvalidOperationException($"A module file of {of.Called} leads elsewhere now, so nothing was written: add it again");
            }
            ValidateIdeaPath(Path.Combine(root, ".idea"), forWrite: true);
            ValidateIdeaPath(Path.Combine(root, ".idea", "libraries"), forWrite: true);
            // Asked again after the download, just before they are written: a file may have been made a link meanwhile.
            foreach (string iml in imls)
            {
                ValidateIdeaPath(iml, forWrite: true);
            }
            IReadOnlyList<IdeaProjectLibrary> libraries = SafeIdeaLibraries(root);
            foreach (IdeaProjectLibrary existing in libraries)
            {
                ValidateIdeaPath(existing.File, forWrite: true);
            }
            IdeaProjectLibrary library = JvmProjectStructure.ApplyToIdea(root, addition, imls, libraries);
            await (of.IsLink ? session.Linked.ReloadAsync(of.Owner!, cancel) : window.ReimportForAgentAsync(session, cancel));
            List<string> touched = [Relative(library.File), .. imls.Select(Relative)];
            return new LibraryAddedInfo(addition.Coordinates.Full, "Idea", [.. addition.Modules.Select(m => EditorWindow.Said(of, m))], addition.Scope, touched,
                notes.Count == 0 ? $"Added {addition.Coordinates.Full} to {Plural.Of(addition.Modules.Count, "module")}" : $"Added {addition.Coordinates.Full}; {string.Join(" ", notes)}");
        }

        JvmModule targetModule = addition.Modules[0];
        string buildFile = PathNames.Canonical(addition.File);
        if (!File.Exists(buildFile))
        {
            throw new InvalidOperationException(addition.BuildSystem == JvmBuildSystem.Maven
                ? $"No pom.xml found for module '{targetModule.Name}' at {Relative(buildFile)}"
                : $"No build.gradle or build.gradle.kts found for module '{targetModule.Name}'");
        }
        ResolveChange(buildFile);
        OpenDocument open = window.OpenDocumentBehind(buildFile);
        if (open.Text.IsReadOnly)
        {
            throw new InvalidOperationException($"{Relative(buildFile)} is read-only");
        }
        if (of.Owner is not null && window.BuildFileEditing is { } editing) await editing();
        // The link, its trust, its folder and the file are looked at again just before the file is changed.
        EnsureEditable(of, [addition.File]);
        if (of.Owner is not null && !PathNames.Same(PathNames.Canonical(addition.File), buildFile))
        {
            throw new InvalidOperationException($"{Relative(addition.File)} leads elsewhere now, so nothing was written: add it again");
        }
        if (of.Owner is not null && EditorWindow.ChangedOnDisk(open))
        {
            throw new InvalidOperationException($"{Relative(buildFile)} was changed on disk meanwhile, so nothing was written: add it again");
        }
        string before = open.Text.Snapshot.ToString();
        string after = JvmProjectStructure.ApplyToBuildFile(addition, before);
        window.ApplyEditsAsOneUndo(open, [new TextEdit(0, before.Length, after)]);
        (string? refused, _) = window.SaveDocumentForAgent(open);
        if (refused is not null)
        {
            throw new InvalidOperationException($"Updated {Relative(buildFile)}, but could not save it: {refused}");
        }
        await (of.IsLink ? session.Linked.ReloadAsync(of.Owner!, cancel) : window.ReimportForAgentAsync(session, cancel));
        return new LibraryAddedInfo(addition.Coordinates.Full, addition.BuildSystem.ToString(), [EditorWindow.Said(of, targetModule)], addition.Scope, [Relative(buildFile)],
            $"Added {addition.Coordinates.Full} to {Relative(buildFile)}");
    });

    /// <summary>The last look before files of a build are written where builds are linked: it may be edited, and by the model the edit was made from.</summary>
    private static void EnsureEditable(SelectedBuild of, IReadOnlyList<string> files)
    {
        if (of.WhyNotEdit(files) is { } whyNot)
        {
            throw new InvalidOperationException(whyNot);
        }
        if (of.Owner is not null && !ReferenceEquals(of.Now(), of.Snapshot))
        {
            throw new InvalidOperationException($"{of.Called} was read again meanwhile: add it again");
        }
    }

    [McpServerTool(Name = McpTools.Jdks, Title = "Installed and missing JDKs", ReadOnly = true), Description(
        "Lists every JDK known to Wayfarer (kept and detected), any missing kept JDKs, which JDK runs Wayfarer's tools " +
        "(tooling), which JDK the open project uses, and any missing JDK requirements of the open workspace.")]
    public Task<JdksAnswer> Jdks(CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        await OpenedAsync(cancel);
        await ShellReady.Landed.WaitAsync(cancel);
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
        List<string> workspaceMissing = window.Session is { IsTrusted: true } trusted
            ? [.. trusted.Linked.Builds.SelectMany(build => JdkEnvironment.Current.Missing(build.Snapshot).Select(m => (m.Module is null ? build.IsLink ? build.Called : null : build.Label(m.Module)) is { } whose ? $"{whose}: {m.Requirement.Describe()}" : m.Requirement.Describe()))]
            : [];
        return new JdksAnswer(toolingName, automaticTooling, projectJdk, installed, missingKept, workspaceMissing);
    });

    [McpServerTool(Name = McpTools.JavaImportStatus, Title = "Why the Java editor and the build disagree", ReadOnly = true), Description(
        "Tells what of the open project Wayfarer's Java editor could not take though Wayfarer's own import of the build works. " +
        "Returns the Eclipse JDT LS in use (version, where it came from: WAYFARER_JDTLS_HOME, Wayfarer's own copy, VS Code's redhat.java or a " +
        "folder; the newest Java its compiler knows, once it runs), the copies installed, the Settings choice, the Java version each module asks " +
        "for (its main sources', with levels where its compilations differ), what the server could not take (each with its details), Wayfarer's advice and whether its own JDT LS knows the build's Java, the " +
        "server's log path and its error entries for this run. A null advice means nothing is wrong.")]
    public Task<JavaImportStatusAnswer> JavaImportStatus(
        [Description("Most error entries of the server's log to return, newest last (default 5, 0 for none)")] int logEntries = 5,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        await OpenedAsync(cancel);
        await ShellReady.Landed.WaitAsync(cancel);
        ProjectSession session = window.Session ?? throw new InvalidOperationException($"{Refusals.NoFolder}: open opens one");
        if (session.IsTrusted && session.IsImporting) await session.WaitForImportAsync(cancel);
        EnsureCurrent(session, cancel);
        JvmLanguageClient? client = window.JavaLanguageClient;
        JavaImportAdvice? advice = window.JavaAdvice;
        var (own, code) = JdtlsInstalls.Candidates();
        string? log = client?.ServerLogPath;
        JavaServerAnswer? Server(JdtlsInstall? install, int? newestJava = null) => install is null ? null
            : new(install.Description, install.Home, install.Source.ToString(), install.Version?.ToString(), newestJava);
        IReadOnlyList<JavaImportProblem> problems = client?.JavaImportProblems ?? [];
        return new JavaImportStatusAnswer(
            Server(client?.JdtlsInstall ?? JdtlsInstalls.Find(), client?.NewestJava), client is not null, Server(own), Server(code),
            window.SettingsKept.Value.JavaLanguageServer.ToString(), Environment.GetEnvironmentVariable(JdtlsInstalls.Variable),
            [.. session.Linked.Builds.SelectMany(build => build.Snapshot.Modules.Select(m => new JavaModuleLevel(EditorWindow.Said(build, m), JvmProjectStructure.LanguageLevel(m)) { Levels = JvmProjectStructure.MixedLevels(m) }))],
            [.. problems.Select(p => new JavaImportProblemAnswer(p.ModuleRoot is null ? null : Relative(p.ModuleRoot), p.Summary, p.Details, p.Cause?.ToString()))],
            advice is null ? null : new JavaAdviceAnswer(advice.Title, advice.Explanation, advice.OfferWayfarerServer, JavaImportAdvice.WayfarerServer.ToString(), advice.Java),
            log, log is null ? [] : JavaServerLog.Errors(log, Math.Clamp(logEntries, 0, 50)));
    });

    [McpServerTool(Name = McpTools.ProjectStructure, Title = "Read or edit Project Structure", Destructive = true), Description(
        "Reads or edits the open project's Project Structure (as File › Project Structure shows it). " +
        "With action omitted or 'read', returns the project's build system, JDK, language level, compiler output, modules " +
        "(JDK, source folders, dependencies, problems), project libraries, and problems. languageLevel is a module's main sources' and " +
        "the project's where all agree (else null, with languageLevels saying which differ, the first few); a dependency whose module " +
        "cannot be told says why in unresolved. " +
        "module is a module's name, or its folder in full. Write actions (re-importing when the folder is trusted): " +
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
        await ShellReady.Landed.WaitAsync(cancel);
        module = await ModuleAskedAsync(module, cancel);
        ProjectSession session = window.Session ?? throw new InvalidOperationException($"{Refusals.NoFolder}: open opens one");
        if (session.IsTrusted && module is not null && session.Linked.Named(module).Count > 0)
        {
            await WithServerAsync((say, within) => window.AgentSessionAsync(say, within, module), cancel);
        }
        else if (session.IsTrusted && session.IsImporting)
        {
            await session.WaitForImportAsync(cancel);
        }
        EnsureCurrent(session, cancel);
        string root = session.Root;
        WorkspaceSnapshot? snapshot = session.Snapshot;
        bool isIdea = JvmProjectStructure.IsIdea(root, snapshot);
        string normalized = string.IsNullOrWhiteSpace(action)
            ? "read"
            : action.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');

        if (normalized == "read")
        {
            return WithLinks(session, BuildProjectStructureInfo(root, snapshot, isIdea));
        }

        if (!session.IsTrusted)
        {
            throw new InvalidOperationException(Refusals.Untrusted);
        }

        JvmOwnerKey? link = null;
        if (session.Linked.HasLinks && !string.IsNullOrWhiteSpace(module))
        {
            (SelectedBuild of, JvmModule named, _) = EditorWindow.AgentModule(session, module.Trim());
            module = named.Id;
            // Nothing is waited for from here to the write.
            EnsureEditable(of, JvmProjectStructure.IdeaFiles(of.Snapshot));
            if (of.IsLink)
            {
                (link, root, snapshot) = (of.Owner, of.Snapshot.Root, of.Snapshot);
                isIdea = JvmProjectStructure.IsIdea(root, snapshot);
            }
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
                }
                JvmProjectStructure.ChooseProjectJdk(root, isIdea, chosenJdk, languageLevel);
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
                string currentJdk = JvmProjectStructure.ProjectJdkName(root, snapshot)
                    ?? throw new InvalidOperationException("No project JDK is set; set_project_jdk first");
                JvmProjectStructure.SetLanguageLevel(root, currentJdk, level);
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
                string scopeName = JvmProjectStructure.NormalizeScope(scope);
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
                string scopeName = JvmProjectStructure.NormalizeScope(scope ?? throw new ArgumentException("set_dependency_scope requires scope", nameof(scope)));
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
                string[] imls = [.. (snapshot?.Modules ?? []).Select(JvmProjectStructure.ImlOf).Where(File.Exists).Distinct(PathNames.Comparer)];
                foreach (string iml in imls)
                {
                    ValidateIdeaPath(iml, forWrite: true);
                }
                IdeaProjectWriter.RemoveLibrary(matching, library, imls);
                break;
            }
            default:
                throw new ArgumentException(
                    $"Unknown project_structure action '{action}'; valid actions are read, set_project_jdk, set_language_level, " +
                    "set_compiler_output, set_module_jdk, mark_folder, add_dependency, set_dependency_scope, remove_dependency, remove_library",
                    nameof(action));
        }

        if (link is not null)
        {
            await session.Linked.ReloadAsync(link, cancel);
            return WithLinks(session, BuildProjectStructureInfo(session.Root, session.Snapshot, JvmProjectStructure.IsIdea(session.Root, session.Snapshot)));
        }
        await window.ReimportForAgentAsync(session, cancel);
        return WithLinks(session, BuildProjectStructureInfo(root, session.Snapshot, isIdea));
    });

    /// <summary>The opened folder's own structure with the modules, libraries and problems of the builds linked in it, each module as workspace names it.</summary>
    private ProjectStructureInfo WithLinks(ProjectSession session, ProjectStructureInfo own)
    {
        if (!session.Linked.HasLinks)
        {
            return own;
        }
        List<ProjectModuleStructure> modules = [];
        List<ProjectLibraryInfo> libraries = [.. own.Libraries];
        List<string> problems = [];
        foreach (SelectedBuild build in session.Linked.Builds)
        {
            string at = build.Snapshot.Root;
            ProjectStructureInfo its = build.IsLink ? BuildProjectStructureInfo(at, build.Snapshot, JvmProjectStructure.IsIdea(at, build.Snapshot)) : own;
            modules.AddRange(its.Modules.Select(module => module with { Name = build.Snapshot.Module(module.Id) is { } known ? EditorWindow.Said(build, known) : module.Name }));
            if (build.IsLink) libraries.AddRange(its.Libraries);
            problems.AddRange(build.IsLink ? its.Problems.Select(problem => $"{build.Called}: {problem}") : its.Problems);
        }
        return own with { Modules = modules, Libraries = libraries, Problems = problems };
    }

    private ProjectStructureInfo BuildProjectStructureInfo(string root, WorkspaceSnapshot? snapshot, bool isIdea)
    {
        string? projectJdk = CurrentProjectJdkName(root, snapshot);
        int? languageLevel = JvmProjectStructure.LanguageLevel(snapshot);
        string? compilerOutput = isIdea ? Relative(snapshot?.OutputRoot ?? Path.Combine(root, "out")) : null;

        List<ProjectModuleStructure> modules = [];
        foreach (JvmModule m in snapshot?.Modules ?? [])
        {
            string iml = JvmProjectStructure.ImlOf(m);
            bool hasIml = isIdea && File.Exists(iml) && IsIdeaPathReadable(iml);
            string? ownJdk = hasIml ? IdeaProjectWriter.ModuleJdk(iml) : null;
            bool inheritsJdk = hasIml && ownJdk is null;
            string? jdkLabel = inheritsJdk ? projectJdk : ownJdk ?? m.CompileToolchain.Home;

            List<ModuleFolderInfo> folders = hasIml
                ? [.. IdeaProjectWriter.SourceFolders(iml).Select(f => new ModuleFolderInfo(Relative(f.Folder), f.Kind))]
                : [.. m.SourceRoots.Select(s => new ModuleFolderInfo(Relative(s.Path), s.Kind.ToString())).Distinct()];

            List<ModuleDependencyInfo> deps = hasIml
                ? [.. JvmProjectStructure.OrderEntries(iml).Select(e => new ModuleDependencyInfo(e.Name, e.Type, e.Scope))]
                : [.. JvmProjectStructure.Dependencies(m).Select(d => new ModuleDependencyInfo(d.Name, d.IsModule ? "module" : "library", d.Runtime ? "RUNTIME" : "COMPILE") { Unresolved = d.Unresolved })];

            IReadOnlyList<string> problems = [.. JvmProjectStructure.ModuleProblems(m, snapshot).Select(p => p.Message)];
            modules.Add(new ProjectModuleStructure(m.Id, m.Name, Relative(m.Root), jdkLabel, inheritsJdk, JvmProjectStructure.LanguageLevel(m), folders, deps, problems)
            {
                LanguageLevels = JvmProjectStructure.MixedLevels(m),
            });
        }

        List<ProjectLibraryInfo> libraries = isIdea
            ? [.. SafeIdeaLibraries(root).Select(l => new ProjectLibraryInfo(l.Name, l.MavenId, [.. l.Classes.Select(JvmProjectStructure.RootName)]))]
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
            allProblems)
        {
            LanguageLevels = JvmProjectStructure.MixedLevels(snapshot),
        };
    }

    private string RequireModuleIml(WorkspaceSnapshot? snapshot, string? module)
    {
        if (snapshot is null)
        {
            throw new InvalidOperationException("The project has not been imported yet");
        }
        JvmModule target = JvmProjectStructure.TargetModules(snapshot, module, allWhenNull: false)[0];
        string iml = PathNames.Canonical(JvmProjectStructure.ImlOf(target));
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
        return JvmProjectStructure.KeptName(name);
    }

    /// <summary>The project's JDK by name, as an agent may read it: an IntelliJ project's misc.xml only where it lies
    /// inside the open folder, else this machine's choice or the project's requirement.</summary>
    private string? CurrentProjectJdkName(string root, WorkspaceSnapshot? snapshot) =>
        JvmProjectStructure.IsIdea(root, snapshot) && !IsIdeaPathReadable(Path.Combine(root, ".idea", "misc.xml"))
            ? null
            : JvmProjectStructure.ProjectJdkName(root, snapshot);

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
        return IdeaProjectWriter.Libraries(root, IsIdeaPathReadable);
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

public sealed record JavaServerAnswer(string Description, string Home, string Source, string? Version, int? NewestJava);

public sealed record JavaModuleLevel(string Module, int? JavaVersion)
{
    /// <summary>The Java of each of its compilations where they differ, in words; null where they do not.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Levels { get; init; }
}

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

public sealed record ModuleDependencyInfo(string Name, string Type, string Scope)
{
    /// <summary>Why it is not known which of the project's modules it is; null where it is known, and for a library.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Unresolved { get; init; }
}

public sealed record ProjectModuleStructure(
    string Id,
    string Name,
    string Path,
    string? Jdk,
    bool InheritsProjectJdk,
    int? LanguageLevel,
    IReadOnlyList<ModuleFolderInfo> SourceFolders,
    IReadOnlyList<ModuleDependencyInfo> Dependencies,
    IReadOnlyList<string> Problems)
{
    /// <summary>The level of each of its compilations where they differ, in words; null where they do not.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LanguageLevels { get; init; }
}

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
    IReadOnlyList<string> Problems)
{
    /// <summary>The levels of the modules where they differ, in words, the first few of them; null where they do not.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LanguageLevels { get; init; }
}
