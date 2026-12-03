using Avalonia.Controls;
using Avalonia.Media;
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
        items.Add(new ListedItem("New Gradle Configuration…", () => UnawaitedWork.Observe(EditGradleRunAsync(null))));
        if (runs.Configurations.FirstOrDefault(configuration => configuration.Id == runs.Selected) is { } selected)
        {
            items.Add(new ListedItem("Edit Selected Configuration…", () => UnawaitedWork.Observe(EditGradleRunAsync(selected))));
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
            [.. configuration.Arguments, "-I", guard, $"-Dwayfarer.savedTask={configuration.Task}"],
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
    private readonly TextBox name = new();
    private readonly TextBox arguments = new();
    private readonly TextBox search = new() { PlaceholderText = "Find a Gradle task…" };
    private readonly ListBox tasks = new() { Height = 250 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, MaxHeight = 100 };
    private readonly Button save = DialogFooter.Default("Save");
    private readonly Button refresh = new() { Content = "Refresh Tasks" };
    private IReadOnlyList<string> discovered = [];
    private bool loading;
    private string? selectedTask;

    public GradleRunDialog(ProjectSession session, GradleRunConfiguration? configuration, CancellationToken cancellationToken)
    {
        Title = configuration is null ? "New Gradle Configuration" : "Edit Gradle Configuration";
        name.Text = configuration?.Name;
        arguments.Text = configuration is null ? string.Empty : VmOptionsLine.Join(configuration.Arguments);
        selectedTask = configuration?.Task;
        save.IsEnabled = false;

        search.TextChanged += (_, _) => FilterTasks();
        tasks.SelectionChanged += (_, _) =>
        {
            if (tasks.SelectedItem is string task)
            {
                selectedTask = task;
            }
            UpdateSave();
        };
        name.TextChanged += (_, _) => UpdateSave();
        save.Click += (_, _) =>
        {
            if (name.Text?.Trim() is { Length: > 0 } title && tasks.SelectedItem is string task)
            {
                Close(new GradleRunConfiguration(configuration?.Id ?? Guid.NewGuid(), title, task,
                    [.. VmOptionsLine.Split(arguments.Text ?? string.Empty)]));
            }
        };
        refresh.Click += (_, _) => UnawaitedWork.Observe(LoadAsync(session, cancellationToken));
        DialogFooter.Question(this, Title,
            [FormRows.Of("Name", name), FormRows.Of("Gradle arguments", arguments), search, tasks, status],
            DialogFooter.Of(save, DialogFooter.Cancel(() => Close(null)), refresh));
        Width = 540;
        Opened += (_, _) =>
        {
            search.Focus();
            UnawaitedWork.Observe(LoadAsync(session, cancellationToken));
        };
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
        UpdateSave();
        status.Text = "Discovering Gradle tasks…";
        try
        {
            discovered = await session.DiscoverGradleTasksAsync(cancellationToken);
            status.Text = discovered.Count == 0 ? "Gradle reported no tasks." : string.Empty;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception failure) when (failure is IOException or InvalidOperationException or ProjectHostFailed)
        {
            discovered = [];
            status.Text = $"Could not discover Gradle tasks. {failure.Message}";
        }
        finally
        {
            loading = false;
            refresh.IsEnabled = true;
        }
        FilterTasks();
    }
}
