using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

public sealed partial class EditorWindow
{
    /// <summary>The Gradle run that Run starts. One of a linked build stays chosen while that build cannot run it: Run says why, and starts nothing else for it.</summary>
    private GradleRunConfiguration? SelectedGradleRun()
    {
        if (Session is not { } session)
        {
            return null;
        }
        GradleRunConfigurations.Contents runs = session.GradleRuns.Read();
        return runs.Configurations.FirstOrDefault(configuration => configuration.Id == runs.Selected) is { } selected
            && (session.Linked.HasLinks || selected.Owner is not null || selected.OwnerProblem is not null || GradleBuilds(session).Count > 0) ? selected : null;
    }

    /// <summary>Why it is not known which Gradle run was chosen, so that Run and Debug start nothing in its place.</summary>
    private string? WhyNotChosenRun() => SelectedShellRun() is not null ? null : Session?.GradleRuns.WhyNotSelected;

    /// <summary>The builds that have Gradle tasks to run.</summary>
    private static IReadOnlyList<SelectedBuild> GradleBuilds(ProjectSession session) => [.. session.Linked.Builds.Where(build => build.Snapshot.BuildSystem == JvmBuildSystem.Gradle)];

    /// <summary>Whether Gradle runs are offered: there is a Gradle build, or one of those kept is of a build that is no Gradle build by now, or is gone, or it is not known which there are.</summary>
    private static bool HasGradleRuns(ProjectSession session) => GradleBuilds(session).Count > 0 || session.GradleRuns.WhyNotRead is not null
        || session.GradleRuns.Read().Configurations.Any(configuration => configuration.Owner is not null || configuration.OwnerProblem is not null);

    /// <summary>What a saved run is called among the others: with its build in brackets where builds are linked and another build has a run of the same name.</summary>
    private static string RunCalled(ProjectSession session, GradleRunConfiguration run)
    {
        if (!session.Linked.HasLinks || run.OwnerProblem is not null) return run.Name;
        JvmOwnerKey? owner = SelectionOwners.OfLink(session.Linked, run.Owner);
        return session.GradleRuns.Read().Configurations.Any(other => other.OwnerProblem is null && string.Equals(other.Name, run.Name, StringComparison.CurrentCultureIgnoreCase)
            && !SelectionOwners.Same(SelectionOwners.OfLink(session.Linked, other.Owner), owner)) ? $"{run.Name} ({SelectionOwners.Called(session.Linked, owner)})" : run.Name;
    }

    private IReadOnlyList<object?> RunConfigurationMenu()
    {
        List<object?> items = [EditorActions.Run, EditorActions.Debug, AppActions.RunAnotherCopy, AppActions.DebugAnotherCopy, null, EditorActions.ChooseRunJdk, EditorActions.EditVmOptions];
        if (Session is not { } session)
        {
            return items;
        }
        bool hasGradle = HasGradleRuns(session);
        items.Add(AppActions.NewShellRun);
        items.Add(AppActions.EditRunSteps);
        if (!hasGradle && session.KeptRuns.Shells.Count == 0)
        {
            return items;
        }

        GradleRunConfigurations.Contents runs = session.GradleRuns.Reload();
        UpdateToolbar();
        items.Add(null);
        items.Add(new ListedItem(runs.Selected is null && WhyNotChosenRun() is null ? "✓ Current File" : "Current File",
            () => ChangeGradleRuns(() => session.GradleRuns.Select(null))));
        ListShellRuns(session, items, runs.Selected);
        foreach (GradleRunConfiguration configuration in (hasGradle ? runs.Configurations : []).OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            string name = RunCalled(session, configuration), label = configuration.Id == runs.Selected ? $"✓ {name}" : name;
            items.Add(new ListedItem(label, () => ChangeGradleRuns(() => session.GradleRuns.Select(configuration.Id))));
        }
        items.Add(null);
        if (SelectedShellRun() is { } shell)
        {
            items.Add(new ListedItem("Edit Selected Configuration…", () => Later(() => EditShellRunAsync(shell))));
            items.Add(new ListedItem("Remove Selected Configuration", () => ChangeGradleRuns(() =>
            {
                session.GradleRuns.Select(null);
                session.KeptRuns.Remove(shell.Id);
            })));
        }
        if (!hasGradle)
        {
            return items;
        }
        string? editWhyNot = session.IsRunning ? "A build or run is under way" : GradleBuilds(session).Count == 0 ? "No Gradle build is open here" : null;
        bool canEdit = editWhyNot is null;
        // Defer past MenuItem.Click so the MenuFlyout closes before the dialog opens.
        items.Add(new ListedItem("New Gradle Configuration…",
            () => Dispatcher.UIThread.Post(() => UnawaitedWork.Observe(EditGradleRunAsync(null))),
            IsEnabled: canEdit, WhyNot: editWhyNot));
        if (runs.Configurations.FirstOrDefault(configuration => configuration.Id == runs.Selected) is { } selected)
        {
            items.Add(new ListedItem("Edit Selected Configuration…",
                () => Dispatcher.UIThread.Post(() => UnawaitedWork.Observe(EditGradleRunAsync(selected))),
                IsEnabled: canEdit, WhyNot: editWhyNot));
            items.Add(new ListedItem("Remove Selected Configuration", () => ChangeGradleRuns(() =>
            {
                session.GradleRuns.Remove(selected.Id);
                session.KeptRuns.Remove(selected.Id);
            })));
        }
        return items;
    }

    private async Task EditGradleRunAsync(GradleRunConfiguration? configuration)
    {
        if (Session is not { IsRunning: false } session || GradleBuilds(session) is not { Count: > 0 } builds)
        {
            return;
        }
        if (!session.IsTrusted)
        {
            await EnsureTrustedAndRunAsync("discover Gradle tasks", "Discover Gradle Tasks",
                () => UnawaitedWork.Observe(EditGradleRunAsync(configuration)));
            return;
        }
        if (SaveAllModified() is { } unsaved)
        {
            StatusText = unsaved;
            return;
        }

        using CancellationTokenSource closed = new();
        GradleRunDialog dialog = new(session, builds, configuration, closed.Token);
        dialog.Closed += (_, _) => closed.Cancel();
        if (await dialog.ShowDialog<GradleRunConfiguration?>(this) is { } saved && Session == session)
        {
            ChangeGradleRuns(() => session.GradleRuns.Save(saved with { Unknown = configuration?.Unknown }));
        }
    }

    /// <summary>A change to the Gradle run configurations, kept; whether it could be, saying why not where it could not.</summary>
    private bool ChangeGradleRuns(Action change)
    {
        try
        {
            change();
            UpdateToolbar();
            return true;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Could not save Gradle run configurations. {failure.Message}";
            return false;
        }
    }

    private async Task RunGradleConfigurationAsync(ProjectSession session, GradleRunConfiguration configuration)
    {
        RemembersTask(session, configuration);
        Task running = session.RunGradleAsync(configuration);
        UpdateToolbar();
        try
        {
            await running;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            UpdateToolbar();
        }
    }
}

internal sealed class GradleRunDialog : IdeWindow
{
    private readonly TextBox name = new() { Classes = { StyleClasses.Form }, PlaceholderText = "Configuration name" };
    private readonly ComboBox build = new FormDropDown { [AutomationProperties.NameProperty] = "Build" };
    private readonly TextBox arguments = new() { Classes = { StyleClasses.Form }, PlaceholderText = "Optional flags, e.g. --info --stacktrace" };
    private readonly TextBox search = new()
    {
        Classes = { StyleClasses.Form },
        PlaceholderText = "Find a Gradle task…",
        [AutomationProperties.NameProperty] = "Find a Gradle task",
    };
    private readonly ListBox tasks = new()
    {
        Classes = { StyleClasses.Tree },
        [AutomationProperties.NameProperty] = "Gradle tasks",
    };
    private readonly ProgressBar progress = new() { IsIndeterminate = true, Height = 4, MinHeight = 4, IsVisible = false };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Classes = { StyleClasses.Muted } };
    private readonly ScrollViewer statusScroller;
    private readonly Button save = DialogFooter.Default("Save");
    private readonly Button refresh = new() { Content = "Refresh Tasks" };
    private readonly GradleRunConfiguration? existing;
    /// <summary>The opened folder's build where nothing is linked and the edited run states that build; null else.</summary>
    private readonly SelectedBuild? kept;
    private IReadOnlyList<string> discovered = [];
    private bool loading;
    private string? selectedTask;

    private readonly IReadOnlyList<SelectedBuild> builds;
    private int asked;
    private CancellationTokenSource? asking;

    /// <param name="session">The open folder.</param>
    /// <param name="builds">Its Gradle builds, one at least; it is asked which only where there are several.</param>
    /// <param name="configuration">The one that is edited; null for a new one.</param>
    /// <param name="cancellationToken">Ends what the dialog asks Gradle.</param>
    public GradleRunDialog(ProjectSession session, IReadOnlyList<SelectedBuild> builds, GradleRunConfiguration? configuration, CancellationToken cancellationToken)
    {
        existing = configuration;
        this.builds = builds;
        build.ItemsSource = builds.Select(one => one.Called).ToArray();
        // One of a build that is not among these is edited only by choosing one that is; an older one states none, and is of the only build that has its task's project.
        JvmOwnerKey? its = configuration?.Owner ?? (configuration is null ? null : session.Linked.Selected(WorkSelection.OfTask(null, configuration.OwnerProblem, configuration.Task)).Build?.Owner);
        // With no link left the opened folder's build states no owner, and one that was kept is still its.
        kept = configuration?.Owner is { } stated ? builds.FirstOrDefault(one => one is { IsLink: false, Owner: null } && stated.System == one.Snapshot.BuildSystem && !OwnerInFiles.IsLink(stated, OwnerInFiles.Opened(session.Root))) : null;
        int at = builds.ToList().FindIndex(one => kept is not null ? ReferenceEquals(one, kept) : SelectionOwners.Same(one.Owner, its));
        build.SelectedIndex = at >= 0 ? at : configuration is null || builds.Count == 1 && configuration is { Owner: null, OwnerProblem: null } ? 0 : -1;
        Title = configuration is null ? "New Gradle Configuration" : "Edit Gradle Configuration";
        Width = DialogWidths.Form;
        Height = 520;
        MinWidth = 460;
        MinHeight = 420;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        name.Text = configuration?.Name;
        arguments.Text = configuration is null ? string.Empty : VmOptionsLine.Join(configuration.Arguments);
        selectedTask = configuration?.Task;
        save.IsEnabled = false;

        statusScroller = new ScrollViewer
        {
            MaxHeight = 96,
            Margin = new Thickness(0, Gaps.Normal, 0, 0),
            IsVisible = false,
            Content = status,
        };

        search.TextChanged += (_, _) => FilterTasks();
        search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && tasks.ItemCount > 0)
            {
                if (tasks.SelectedIndex < 0)
                {
                    tasks.SelectedIndex = 0;
                }
                tasks.ContainerFromIndex(tasks.SelectedIndex)?.Focus();
                e.Handled = true;
            }
        };
        tasks.SelectionChanged += (_, _) =>
        {
            if (tasks.SelectedItem is string task)
            {
                selectedTask = task;
            }
            UpdateSave();
        };
        tasks.DoubleTapped += (_, _) =>
        {
            if (tasks.SelectedItem is not string task)
            {
                return;
            }
            if (string.IsNullOrWhiteSpace(name.Text))
            {
                int colon = task.LastIndexOf(':');
                name.Text = colon >= 0 && colon + 1 < task.Length ? task[(colon + 1)..] : task;
            }
            TrySave();
        };
        name.TextChanged += (_, _) => UpdateSave();
        save.Click += (_, _) => TrySave();
        refresh.Click += (_, _) => UnawaitedWork.Observe(LoadAsync(session, cancellationToken));
        build.SelectionChanged += (_, _) => UnawaitedWork.Observe(LoadAsync(session, cancellationToken));

        StackPanel form = new()
        {
            Spacing = Gaps.Normal,
            Children =
            {
                FormRows.Of("Name", name),
                FormRows.Of("Gradle arguments", arguments),
            },
        };
        if (builds.Count > 1 || build.SelectedIndex < 0)
        {
            form.Children.Insert(1, FormRows.Of("Build", build));
        }
        FormRows.Scope(form);

        StackPanel header = new()
        {
            Spacing = Gaps.Wide,
            Margin = new Thickness(0, 0, 0, Gaps.Normal),
            Children =
            {
                new TextBlock { Classes = { StyleClasses.DialogTitle }, Text = Title, TextWrapping = TextWrapping.Wrap },
                form,
                search,
                progress,
            },
        };

        Border taskList = new()
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = tasks,
        };
        taskList.Bind(Border.BorderBrushProperty, taskList.GetResourceObservable(TokenKeys.Divider));

        DockPanel page = new() { [DialogFooter.InsetProperty] = true };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(statusScroller, Dock.Bottom);
        page.Children.Add(header);
        page.Children.Add(statusScroller);
        page.Children.Add(taskList);

        Content = DialogFooter.Page(page, DialogFooter.OkCancel(save, () => Close(null), left: refresh));
        FirstKeys = search;
        Opened += (_, _) => UnawaitedWork.Observe(LoadAsync(session, cancellationToken));
    }

    private void TrySave()
    {
        if (!loading && Chosen is { } of && name.Text?.Trim() is { Length: > 0 } title && tasks.SelectedItem is string task)
        {
            Close(new GradleRunConfiguration(existing?.Id ?? Guid.NewGuid(), title, task,
                [.. VmOptionsLine.Split(arguments.Text ?? string.Empty)]) { Owner = Stated });
        }
    }

    /// <summary>The build whose tasks are shown; null where the one it was of is not here and no other was chosen.</summary>
    private SelectedBuild? Chosen => builds.ElementAtOrDefault(build.SelectedIndex);

    /// <summary>The owner that is kept with what is saved: the chosen build's, and what the run stated before where that is the build it still is of.</summary>
    internal JvmOwnerKey? Stated => Chosen is not { } of ? null : of.Owner ?? (ReferenceEquals(of, kept) ? existing?.Owner : null);

    private void SetStatus(string text, bool isError = false)
    {
        status.Text = text;
        status.Classes.Set(StyleClasses.Muted, !isError);
        status.Classes.Set(StyleClasses.Error, isError);
        statusScroller.IsVisible = text.Length > 0;
    }

    private void FilterTasks()
    {
        string filter = search.Text?.Trim() ?? string.Empty;
        tasks.ItemsSource = discovered.Where(task => task.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        tasks.SelectedItem = selectedTask;
        UpdateSave();
    }

    private void UpdateSave() => save.IsEnabled =
        !loading && tasks.SelectedItem is string && !string.IsNullOrWhiteSpace(name.Text);

    private async Task LoadAsync(ProjectSession session, CancellationToken cancellationToken)
    {
        int mine = ++asked;
        // What was asked of the build chosen before is of no use any more.
        asking?.Cancel();
        if (Chosen is not { } of)
        {
            SetStatus($"{session.Linked.Selected(WorkSelection.OfTask(existing?.Owner, existing?.OwnerProblem, existing?.Task ?? string.Empty)).WhyNot} Choose the build it is to run in.".TrimStart(), isError: true);
            return;
        }
        loading = true;
        refresh.IsEnabled = false;
        progress.IsVisible = true;
        UpdateSave();
        SetStatus("Discovering Gradle tasks…");
        using CancellationTokenSource mineAlone = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        asking = mineAlone;
        try
        {
            IReadOnlyList<string> found = await session.DiscoverGradleTasksAsync(mineAlone.Token, of.IsLink ? of.Owner : null);
            // Another build was chosen meanwhile: its tasks are shown, whichever answers last.
            if (mine != asked) return;
            discovered = found;
            SetStatus(discovered.Count == 0 ? "Gradle reported no tasks." : string.Empty);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception failure) when (failure is IOException or InvalidOperationException or ProjectHostFailed)
        {
            if (mine != asked) return;
            discovered = [];
            SetStatus($"Could not discover Gradle tasks. {failure.Message}", isError: true);
        }
        finally
        {
            if (asking == mineAlone) asking = null;
            if (mine == asked) loading = false;
            if (mine == asked && !cancellationToken.IsCancellationRequested)
            {
                progress.IsVisible = false;
                refresh.IsEnabled = true;
            }
        }
        FilterTasks();
    }
}
