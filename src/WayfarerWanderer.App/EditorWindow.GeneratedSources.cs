using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The notice that a project's generated sources are not there yet, shown while the Java server misses types of
/// source sets that use them: its errors are no mistakes of the person's, and Generate Sources has the build write them. It
/// runs only when asked, and only in a trusted project. What a run left missing is not asked about again: there is nothing
/// to generate there, or the Build window says what failed.</summary>
public sealed partial class EditorWindow
{
    /// <summary>How long the Java server's errors pause before the notice follows them.</summary>
    private static readonly TimeSpan GeneratedSourcesPause = TimeSpan.FromSeconds(2);

    private DispatcherTimer? generatedSourcesTimer;
    private readonly HashSet<string> generatedSourcesTried = new(PathNames.Comparer);
    private bool generatingSources;

    public Border GeneratedSourcesBanner { get; private set; } = null!;

    public TextBlock GeneratedSourcesText { get; } = new() { TextWrapping = TextWrapping.Wrap };

    public Button GenerateSourcesButton { get; } = new() { Content = "Generate Sources" };

    /// <summary>The missing folders the notice is about.</summary>
    public IReadOnlyList<GeneratedSourceRoot> MissedSources { get; private set; } = [];

    private Border GeneratedSourcesNotice()
    {
        GenerateSourcesButton.Click += (_, _) => UnawaitedWork.Observe(GenerateSourcesAsync());
        return GeneratedSourcesBanner = new Border { IsVisible = false, Child = NoticeStack.Body(GeneratedSourcesText, GenerateSourcesButton) };
    }

    /// <summary>Another folder is open: nothing of the last one's is missed or tried.</summary>
    private void ForgetGeneratedSources()
    {
        generatedSourcesTimer?.Stop();
        generatedSourcesTried.Clear();
        MissedSources = [];
        GeneratedSourcesBanner?.IsVisible = false;
    }

    private void FollowGeneratedSources(JvmLanguageClient client)
    {
        if (generatedSourcesTimer is null)
        {
            generatedSourcesTimer = new DispatcherTimer { Interval = GeneratedSourcesPause };
            generatedSourcesTimer.Tick += (_, _) =>
            {
                generatedSourcesTimer.Stop();
                UnawaitedWork.Observe(RefreshGeneratedSourcesAsync());
            };
            Closed += (_, _) => generatedSourcesTimer.Stop();
        }
        client.DiagnosticsChanged += (_, _, _) => UiThread.Post(() =>
        {
            if (languageClients.GetValueOrDefault("java") != client || closing) return;
            generatedSourcesTimer.Stop();
            generatedSourcesTimer.Start();
        });
    }

    /// <summary>Shows the notice for the sources the Java server's errors miss now, or puts it away.</summary>
    internal async Task RefreshGeneratedSourcesAsync()
    {
        if (generatingSources) return;
        ProjectSession? session = Session;
        IReadOnlyList<GeneratedSourceRoot> missed = [];
        IReadOnlyList<SelectedBuild> builds = session?.Linked.Builds ?? [];
        if (session is { IsTrusted: true } && builds.Count > 0 && languageClients.GetValueOrDefault("java") is { HasExited: false } java)
        {
            string[] unresolved = [.. java.Diagnostics.Where(file => file.Value.Any(problem => problem.Severity == JvmDiagnosticSeverity.Error
                && problem.Message.Contains("cannot be resolved", StringComparison.Ordinal))).Select(file => file.Key)];
            missed = await Task.Run(() => builds.SelectMany(build => GeneratedSources.Missed(build.Snapshot, unresolved)).ToArray());
            if (Session != session || closing) return;
            missed = [.. missed.Where(root => !generatedSourcesTried.Contains(root.Path))];
        }
        MissedSources = missed;
        if (missed.Count > 0)
        {
            string[] modules = [.. missed.Select(root => With(builds, root)?.Label(root.Module.Name) ?? root.Module.Name).Distinct(StringComparer.Ordinal)];
            string who = modules.Length switch
            {
                1 => modules[0],
                2 => $"{modules[0]} and {modules[1]}",
                _ => $"{modules[0]}, {modules[1]} and {modules.Length - 2} more",
            };
            GeneratedSourcesText.Text = $"The build generates sources for {who}, and they are not there yet. Types in them show as errors until they are.";
        }
        GeneratedSourcesBanner.IsVisible = missed.Count > 0;
    }

    /// <summary>The build whose module a folder is of; null where none has it by now.</summary>
    private static SelectedBuild? With(IReadOnlyList<SelectedBuild> builds, GeneratedSourceRoot root) => builds.FirstOrDefault(build => build.Snapshot.Module(root.Module.Key) is not null);

    /// <summary>Generate Sources: the build writes the missing folders, and the Java server takes them as it ends
    /// (<see cref="FollowFxmlBuilds"/>), whether all of it succeeded or not.</summary>
    public async Task GenerateSourcesAsync()
    {
        if (generatingSources || MissedSources is not { Count: > 0 } missed || Session is not { IsTrusted: true } session) return;
        generatingSources = true;
        GenerateSourcesButton.IsEnabled = false;
        try
        {
            ToolDock.ShowBehind(ToolWindowIds.Build);
            IReadOnlyList<SelectedBuild> builds = session.Linked.Builds;
            // Each build writes its own.
            foreach (IGrouping<JvmOwnerKey?, GeneratedSourceRoot> its in missed.GroupBy(root => With(builds, root)?.Owner))
                await session.GenerateSourcesAsync([.. its], owner: its.Key);
            foreach (GeneratedSourceRoot root in missed) generatedSourcesTried.Add(root.Path);
        }
        catch (OperationCanceledException)
        {
            // Stopped: offered again.
        }
        finally
        {
            generatingSources = false;
            GenerateSourcesButton.IsEnabled = true;
        }
        if (Session == session) await RefreshGeneratedSourcesAsync();
    }
}
