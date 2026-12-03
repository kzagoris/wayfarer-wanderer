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
    private GradleRunConfiguration? SelectedGradleRun()
    {
        if (Session is not { Snapshot.BuildSystem: JvmBuildSystem.Gradle } session)
        {
            return null;
        }
        GradleRunConfigurations.Contents runs = session.GradleRuns.Read();
        return runs.Configurations.FirstOrDefault(configuration => configuration.Id == runs.Selected);
    }

    private IReadOnlyList<object?> RunConfigurationMenu()
    {
        List<object?> items = [EditorActions.Run, EditorActions.Debug, null, EditorActions.ChooseRunJdk, EditorActions.EditVmOptions];
        if (Session is not { Snapshot.BuildSystem: JvmBuildSystem.Gradle } session)
        {
            return items;
        }

        GradleRunConfigurations.Contents runs = session.GradleRuns.Reload();
        UpdateToolbar();
        items.Add(null);
        items.Add(new ListedItem(runs.Selected is null ? "✓ Current File" : "Current File",
            () => ChangeGradleRuns(() => session.GradleRuns.Select(null))));
        foreach (GradleRunConfiguration configuration in runs.Configurations.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            string label = configuration.Id == runs.Selected ? $"✓ {configuration.Name}" : configuration.Name;
            items.Add(new ListedItem(label, () => ChangeGradleRuns(() => session.GradleRuns.Select(configuration.Id))));
        }
        items.Add(null);
        bool canEdit = !session.IsRunning;
        string? editWhyNot = canEdit ? null : "A build or run is under way";
        // Defer past MenuItem.Click so the MenuFlyout closes before the dialog opens.
        items.Add(new ListedItem("New Gradle Configuration…",
            () => Dispatcher.UIThread.Post(() => UnawaitedWork.Observe(EditGradleRunAsync(null))),
            IsEnabled: canEdit, WhyNot: editWhyNot));
        if (runs.Configurations.FirstOrDefault(configuration => configuration.Id == runs.Selected) is { } selected)
        {
            items.Add(new ListedItem("Edit Selected Configuration…",
                () => Dispatcher.UIThread.Post(() => UnawaitedWork.Observe(EditGradleRunAsync(selected))),
                IsEnabled: canEdit, WhyNot: editWhyNot));
            items.Add(new ListedItem("Remove Selected Configuration", () => ChangeGradleRuns(() => session.GradleRuns.Remove(selected.Id))));
        }
        return items;
    }

    private async Task EditGradleRunAsync(GradleRunConfiguration? configuration)
    {
        if (Session is not { Snapshot.BuildSystem: JvmBuildSystem.Gradle, IsRunning: false } session)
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
        GradleRunDialog dialog = new(session, configuration, closed.Token);
        dialog.Closed += (_, _) => closed.Cancel();
        if (await dialog.ShowDialog<GradleRunConfiguration?>(this) is { } saved && Session == session)
        {
            ChangeGradleRuns(() => session.GradleRuns.Save(saved));
        }
    }

    private void ChangeGradleRuns(Action change)
    {
        try
        {
            change();
            UpdateToolbar();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Could not save Gradle run configurations. {failure.Message}";
        }
    }

    private async Task RunGradleConfigurationAsync(ProjectSession session, GradleRunConfiguration configuration)
    {
        string guard = Path.Combine(AppContext.BaseDirectory, "Gradle", "saved-task.gradle");
        Task running = session.BuildAsync(".", configuration.Task,
            ["-I", guard, $"-Dwayfarer.savedTask={configuration.Task}", .. configuration.Arguments],
            heading: $"Running {configuration.Name}…");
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
    private IReadOnlyList<string> discovered = [];
    private bool loading;
    private string? selectedTask;

    public GradleRunDialog(ProjectSession session, GradleRunConfiguration? configuration, CancellationToken cancellationToken)
    {
        existing = configuration;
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

        StackPanel form = new()
        {
            Spacing = Gaps.Normal,
            Children =
            {
                FormRows.Of("Name", name),
                FormRows.Of("Gradle arguments", arguments),
            },
        };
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
        Opened += (_, _) =>
        {
            Dispatcher.UIThread.Post(() => search.Focus(), DispatcherPriority.Loaded);
            UnawaitedWork.Observe(LoadAsync(session, cancellationToken));
        };
    }

    private void TrySave()
    {
        if (!loading && name.Text?.Trim() is { Length: > 0 } title && tasks.SelectedItem is string task)
        {
            Close(new GradleRunConfiguration(existing?.Id ?? Guid.NewGuid(), title, task,
                [.. VmOptionsLine.Split(arguments.Text ?? string.Empty)]));
        }
    }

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
        loading = true;
        refresh.IsEnabled = false;
        progress.IsVisible = true;
        UpdateSave();
        SetStatus("Discovering Gradle tasks…");
        try
        {
            discovered = await session.DiscoverGradleTasksAsync(cancellationToken);
            SetStatus(discovered.Count == 0 ? "Gradle reported no tasks." : string.Empty);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception failure) when (failure is IOException or InvalidOperationException or ProjectHostFailed)
        {
            discovered = [];
            SetStatus($"Could not discover Gradle tasks. {failure.Message}", isError: true);
        }
        finally
        {
            loading = false;
            if (!cancellationToken.IsCancellationRequested)
            {
                progress.IsVisible = false;
                refresh.IsEnabled = true;
            }
        }
        FilterTasks();
    }
}
