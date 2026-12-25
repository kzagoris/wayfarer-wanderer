using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The Build menu, as IntelliJ IDEA's: Build Project and Build Module 'core' (the open file's module), Rebuild
/// Project and Clean Project, Package Project, then the build tool's own Reload and Execute Task… (IntelliJ IDEA keeps
/// those two in its Maven and Gradle tool windows). Each saves the modified files, then runs the project's Maven or
/// Gradle wrapper at its root, its output in the Build tool window. An IntelliJ project compiles with javac alone, so it
/// has Build Project and Build Module and nothing to clean, package or run a task with. In Safe Mode each asks to trust
/// the folder first.</summary>
public sealed partial class EditorWindow
{
    /// <summary>Asks for the tasks or goals Execute Task… runs, with their options, as one line; null to leave it. The
    /// dialog unless a test sets another.</summary>
    public Func<JvmBuildSystem, string, Task<string?>> AskBuildTask { get; set; } = null!;

    /// <summary>The line Execute Task… ran last, offered again the next time.</summary>
    private string lastBuildTask = string.Empty;

    private void AddBuildActions()
    {
        AskBuildTask = (system, last) => new AskDialog(ExecuteTitle(system).TrimEnd('…'),
            system == JvmBuildSystem.Maven ? "Goals and options (as clean install -DskipTests):" : "Tasks and options (as build --info):",
            last).ShowDialog<string?>(this);

        Actions.Add(new EditorAction(EditorActions.Build, "Build Project", () => WhyNotBuild() is null,
            () => BuildProject(ProjectBuildKind.Build))
        {
            WhyNot = WhyNotBuild,
            Words = ["Build Solution", "Make Project", "Compile Project"],
        });
        Actions.Add(new EditorAction(EditorActions.BuildModule, "Build Current Module", () => WhyNotBuildModule() is null, BuildOpenFileModule)
        {
            WhyNot = WhyNotBuildModule,
            TitleNow = () => OpenFileModule() is { } module ? $"Build Module '{BuildOf(SourcePath!).Build?.Label(module.Name) ?? module.Name}'" : "Build Module",
            Words = ["Make Module", "Compile Module"],
        });
        AddProjectBuild(EditorActions.Rebuild, "Rebuild Project", ProjectBuildKind.Rebuild, ["Rebuild Solution"]);
        AddProjectBuild(EditorActions.Clean, "Clean Project", ProjectBuildKind.Clean, ["Clean Solution"]);
        AddProjectBuild(EditorActions.Package, "Package Project", ProjectBuildKind.Package, ["Build Artifacts", "Assemble", "Package"]);
        Actions.Add(new EditorAction(EditorActions.ReloadProject, "Reload Project", () => WhyNotReload() is null, ReloadProject)
        {
            WhyNot = WhyNotReload,
            TitleNow = () => Session?.Snapshot?.BuildSystem switch
            {
                JvmBuildSystem.Maven => "Reload Maven Project",
                JvmBuildSystem.Gradle => "Reload Gradle Project",
                _ => "Reload Project",
            },
            Words = ["Reload All Maven Projects", "Reload All Gradle Projects", "Reimport", "Sync Project"],
        });
        Actions.Add(new EditorAction(EditorActions.ExecuteBuildTask, "Execute Build Task…", () => WhyNotToolTask() is null,
            () => UnawaitedWork.Observe(ExecuteBuildTaskAsync()))
        {
            WhyNot = WhyNotToolTask,
            TitleNow = () => ExecuteTitle(ProjectBuild().Build?.Snapshot.BuildSystem),
            Words = ["Execute Maven Goal", "Execute Gradle Task", "Run Maven Goal", "Run Gradle Task"],
        });

        void AddProjectBuild(string id, string title, ProjectBuildKind kind, IReadOnlyList<string> words) =>
            Actions.Add(new EditorAction(id, title, () => WhyNotToolTask() is null, () => BuildProject(kind))
            {
                WhyNot = WhyNotToolTask,
                Words = words,
            });
    }

    private static string ExecuteTitle(JvmBuildSystem? system) => system switch
    {
        JvmBuildSystem.Maven => "Execute Maven Goal…",
        JvmBuildSystem.Gradle => "Execute Gradle Task…",
        _ => "Execute Build Task…",
    };

    private string? WhyNotBuild() => WhyNotBuildNow() ?? ProjectBuild().WhyNot?.TrimEnd('.');

    private string? WhyNotBuildNow() =>
        Session is not { } session ? Refusals.NoFolder
        : session.IsRunning ? "A build or run is under way"
        : WhyNoBuilds(session);

    private string? WhyNotBuildModule() =>
        WhyNotBuildNow()
        ?? (SourcePath is null ? Refusals.NoFile
            : BuildOf(SourcePath).WhyNot is { } whyNot ? whyNot.TrimEnd('.')
            : OpenFileModule() is null ? $"{Path.GetFileName(SourcePath)} is in no module"
            : null);

    /// <summary>Why the build tool cannot run a task of its own here: an IntelliJ project has none, and a project not yet
    /// imported has no build tool known.</summary>
    private string? WhyNotToolTask() =>
        WhyNotBuild()
        ?? (ProjectBuild().Build is not { } of ? "The project is not imported yet"
            : of.Snapshot.BuildSystem == JvmBuildSystem.Idea ? "An IntelliJ project builds with javac alone; it has no Maven or Gradle"
            : null);

    private string? WhyNotReload() =>
        Session is not { } session ? Refusals.NoFolder
        : session.IsRunning ? "A build or run is under way"
        : session.IsImporting ? "The project is being imported"
        : null;

    /// <summary>Build Project, Rebuild, Clean and Package: the build tool's task for it at the project's root.</summary>
    private void BuildProject(ProjectBuildKind kind) => RunBuild(session =>
    {
        // A project not yet imported builds once the import ends, so only Build Project, which every build tool has, runs then.
        (SelectedBuild? of, string? whyNot) = ProjectBuild();
        if (whyNot is not null)
        {
            BuildTool.Reset();
            BuildTool.AppendError(whyNot);
            return Task.CompletedTask;
        }
        JvmBuildSystem system = of?.Snapshot.BuildSystem ?? JvmBuildSystem.Maven;
        string name = of is { IsLink: true } ? of.Called : session.Name;
        if (ProjectBuildTasks.Of(kind, system) is not { } run)
        {
            BuildTool.Reset();
            BuildTool.AppendError(WhyNotToolTask() ?? $"{kind} is not available here");
            return Task.CompletedTask;
        }
        string heading = kind switch
        {
            ProjectBuildKind.Rebuild => $"Rebuilding {name}…",
            ProjectBuildKind.Clean => $"Cleaning {name}…",
            ProjectBuildKind.Package => $"Packaging {name}…",
            _ => $"Building {name}…",
        };
        return session.BuildAsync(".", run.Task, run.Arguments, heading: heading, owner: of?.Owner);
    });

    /// <summary>Build Module: the open file's module, with the modules it needs.</summary>
    private void BuildOpenFileModule() => RunBuild(session =>
    {
        if (OpenFileModule() is not { } module)
        {
            BuildTool.Reset();
            BuildTool.AppendError(WhyNotBuildModule() ?? "No module was found for the open file.");
            return Task.CompletedTask;
        }
        return session.BuildModuleAsync(module.Id, "classes", owner: BuildOf(SourcePath!).Build?.Owner);
    });

    /// <summary>Execute Task…: a line of tasks or goals and their options, run at the project's root.</summary>
    private async Task ExecuteBuildTaskAsync()
    {
        if (ProjectBuild().Build is not { } of || await AskBuildTask(of.Snapshot.BuildSystem, lastBuildTask) is not { } line)
        {
            return;
        }
        IReadOnlyList<string> words = VmOptionsLine.Split(line);
        if (words.Count == 0)
        {
            return;
        }
        lastBuildTask = line.Trim();
        RunBuild(session => session.BuildAsync(".", words[0], [.. words.Skip(1)], heading: $"Running {lastBuildTask}…", owner: of.Owner, isNamed: true));
    }

    /// <summary>Reload: the project imported again from its build files, as Try Again on the import banner does.</summary>
    private void ReloadProject()
    {
        if (Session is { IsTrusted: false })
        {
            UnawaitedWork.Observe(EnsureTrustedAndRunAsync("import", "Reload", ReloadProject));
            return;
        }
        UnawaitedWork.Observe(TryImportAgainAsync());
    }

    /// <summary>A build: asks to trust the folder first in Safe Mode, shows the Build tool window, saves the modified files
    /// (saying why not, if one cannot be), then starts it.</summary>
    private void RunBuild(Func<ProjectSession, Task> start)
    {
        if (Session is not { } session)
        {
            return;
        }
        if (!session.IsTrusted)
        {
            UnawaitedWork.Observe(EnsureTrustedAndRunAsync("build", "Build", () => RunBuild(start)));
            return;
        }
        ToolDock.ShowBehind(ToolWindowIds.Build);
        if (SaveAllModified() is { } unsaved)
        {
            BuildTool.Reset();
            BuildTool.AppendError(unsaved);
            return;
        }
        UnawaitedWork.Observe(start(session));
    }
}
