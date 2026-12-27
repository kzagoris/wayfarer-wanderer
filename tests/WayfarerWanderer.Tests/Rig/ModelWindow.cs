using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Modules, sets and compilations made by hand below a folder: a set's Java, and its Kotlin where it has a folder of it, is compiled by a
/// compilation of its own.</summary>
internal static class HandModels
{
    public static JvmToolchain None { get; } = new(null, null, null);

    public static JvmSourceSet Set(string module, string name, bool test, params JvmSourceRoot[] roots) =>
        new($"{module}:{name}", name, test, roots, [], [], []) { Key = TestKeys.Set($"{module}:{name}"), Compile = Java(module, name) };

    /// <summary>The main set of a module that is told by its folders and libraries alone, of which no compilation is known.</summary>
    public static JvmSourceSet MainSet(string module, IReadOnlyList<JvmSourceRoot>? roots = null, IReadOnlyList<string>? compile = null, IReadOnlyList<string>? runtime = null, string? output = null)
    {
        static JvmClasspathEntry[] Entries(IReadOnlyList<string>? paths) => [.. (paths ?? []).Select(path => new JvmClasspathEntry(path, null, null))];
        return new($"{module}:main", "main", false, roots ?? [], output is null ? [] : [output], Entries(compile), Entries(runtime)) { Key = TestKeys.Set($"{module}:main") };
    }

    public static JvmCompilationKey Java(string module, string name) => new(TestKeys.Module(module), "java-" + name);

    /// <summary>A module compiled for Java 17, where <paramref name="options"/> says no other of a set.</summary>
    public static JvmModule Module(string id, string folder, JvmSourceSet[] sets, Func<JvmSourceSet, JvmCompilerSettings?>? options = null) =>
        new(id, id[(id.LastIndexOf(':') + 1)..], folder, None, new(null, 17, null), None, [], [])
        {
            Key = TestKeys.Module(id),
            SourceSets = sets,
            Compilations =
            [
                .. sets.Select(set => new JvmCompilation(Java(id, set.Name), "java", "jvm", set.IsTest, [set.Key]) { Options = options is null ? new() { Release = 17 } : options(set) }),
                .. sets.Where(set => set.Roots.Any(root => root.Kind is JvmSourceKind.MainKotlin or JvmSourceKind.TestKotlin))
                    .Select(set => new JvmCompilation(new(TestKeys.Module(id), "kotlin-" + set.Name), "kotlin", "jvm", set.IsTest, [set.Key]) { Options = options?.Invoke(set) ?? new() }),
            ],
        };
}

/// <summary>A shown window on a trusted folder whose model is told by the test, and whose answers are made when the test lets them be.</summary>
internal sealed class ModelWindow : IAsyncDisposable
{
    private readonly bool serversBefore = EditorWindow.StartsLanguageServersOnOpen;
    private readonly ManualResetEventSlim answers = new(true);
    private readonly Told importer = new();

    private ModelWindow(string root) => Root = root;

    public string Root { get; }

    public EditorWindow Window { get; private set; } = null!;

    /// <summary>How many times an index of answers was begun in all that the test started.</summary>
    public StrongBox<int> Indexes { get; } = new();

    public WorkspaceSnapshot Snapshot => Window.Session!.Snapshot!;

    public static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Opens a new folder on the modules <paramref name="modules"/> makes in it; <paramref name="held"/> holds the answers from the first.</summary>
    public static async Task<ModelWindow> OpenAsync(Func<string, JvmModule[]> modules, bool held = false, bool unattended = false, JvmBuildSystem system = JvmBuildSystem.Gradle,
        Action<string>? files = null)
    {
        ModelWindow made = new(TestFolders.Create("wayfarer-model-window-"));
        EditorWindow.StartsLanguageServersOnOpen = false;
        WorkspaceTrust.Trust(made.Root);
        files?.Invoke(made.Root);
        made.Watch();
        if (held) made.answers.Reset();
        made.importer.Next = generation => made.Of(generation, system, modules(made.Root));
        made.Window = EditorApplication.CreateWindow(null);
        made.Window.AgentsUnattended = unattended;
        (made.Window.Width, made.Window.Height) = (1200, 800);
        made.Window.WorkspaceImporter = () => made.importer;
        made.Window.Show();
        await made.Window.OpenWorkspaceAsync(made.Root, Cancel);
        if (!held) await made.AnsweredAsync();
        return made;
    }

    /// <summary>Has every index begun from here on counted, and wait to be let be made. It is of the flow it is called in.</summary>
    private void Watch()
    {
        WorkspaceQueries.Counting.Value = Indexes;
        WorkspaceQueries.Starting.Value = _ => Assert.True(answers.Wait(TimeSpan.FromMinutes(1)), "the answers were never let be made");
    }

    private WorkspaceSnapshot Of(long generation, JvmBuildSystem system, JvmModule[] modules) =>
        new(generation, Root, system, Path.Combine(Root, system == JvmBuildSystem.Maven ? "pom.xml" : "build.gradle"), HandModels.None, modules);

    /// <summary>Makes <paramref name="link"/> a link to a folder: a junction on Windows, which needs no right.</summary>
    public static void LinkFolder(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            using System.Diagnostics.Process made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
            made.WaitForExit();
        }
        else Directory.CreateSymbolicLink(link, target);
        Assert.True(Directory.Exists(link));
    }

    /// <summary>Another model with the very modules there are: only the JDK of the build tool is another, as an equal model leaves the one there is.</summary>
    public static WorkspaceSnapshot Another(WorkspaceSnapshot had) => had with { ToolingToolchain = had.ToolingToolchain with { LanguageVersion = (had.ToolingToolchain.LanguageVersion ?? 16) + 1 } };

    /// <summary>The project read again, as after a build file changed, to what <paramref name="change"/> makes of the model there is.</summary>
    public async Task ReadAgainAsync(Func<WorkspaceSnapshot, WorkspaceSnapshot> change)
    {
        Watch();
        WorkspaceSnapshot had = Snapshot;
        importer.Next = generation => change(had) with { Generation = generation };
        await Window.Session!.ReimportAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.NotSame(had, Snapshot);
    }

    /// <summary>Begins to read the project again and does not end it: the model there is is older than the build files until <paramref name="end"/>.</summary>
    public Task BeginReading(Task end)
    {
        Watch();
        WorkspaceSnapshot had = Snapshot;
        importer.Next = generation => had with { Generation = generation };
        importer.Until = end;
        return Window.Session!.ReimportAsync();
    }

    public void Hold() => answers.Reset();

    /// <summary>Lets the answers be made, and waits until the window has heard of them.</summary>
    public async Task AnsweredAsync()
    {
        answers.Set();
        WorkspaceSnapshot of = Snapshot;
        await Wait.UntilAsync(() => of.ReadyQueries is not null, "the answers to be made", cancel: Cancel);
        Dispatcher.UIThread.RunJobs();
    }

    public string Write(string relative, string text = "")
    {
        string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Opens a file and lets the window follow it.</summary>
    public void Show(string path)
    {
        Window.OpenSource(path);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The tip of the status bar's language.</summary>
    public string LanguageTip() => Window.GetVisualDescendants().OfType<TextBlock>().Where(block => block.Text == Window.LanguageShown)
        .Select(block => ToolTip.GetTip(block) as string).OfType<string>().LastOrDefault() ?? string.Empty;

    public async ValueTask DisposeAsync()
    {
        // Closed with the answers held back, where a test holds them: what is made of them after that is of no one's.
        Window.Close();
        await Wait.UntilAsync(() => Window.Session is null && !Window.IsVisible, "the window to let go of its folder");
        answers.Set();
        EditorWindow.StartsLanguageServersOnOpen = serversBefore;
        WorkspaceTrust.TakeBack(Root);
        TestFolders.Delete(Root);
    }

    private sealed class Told : IWorkspaceImporter
    {
        public Func<long, WorkspaceSnapshot> Next { get; set; } = null!;

        public Task Until { get; set; } = Task.CompletedTask;

        public async Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            await Until.WaitAsync(cancellationToken);
            return new(Next(generation));
        }

        public string SettingsOf(string workspaceRoot, JvmBuildSystem system) => string.Empty;
    }
}
