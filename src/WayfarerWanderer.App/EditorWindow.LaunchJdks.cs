using Avalonia.Controls;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The JDK a run configuration runs on: Run and Debug take the configuration saved for the current main class,
/// a JDK it names that no JDK here meets shows the missing-JDK banner instead of starting, and Choose JDK for Run…
/// saves a JDK by name for it.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The run configuration whose JDK is missing, shown in the banner beside the model's own.</summary>
    private MissingJdk? launchMissing;

    /// <summary>The linked build whose run configuration that is; null for one of the opened folder's own.</summary>
    private JvmOwnerKey? launchMissingOf;

    /// <summary>Asks for the JDK a run configuration runs on: a name, empty for the module's JDK, null to leave it; the
    /// dialog unless a test sets another.</summary>
    public Func<JvmLaunchConfiguration, Task<string?>> PickRunJdk { get; set; } = null!;

    /// <summary>Asks for a run configuration's VM options as one line, null to leave them; the dialog unless a test sets
    /// another.</summary>
    public Func<JvmLaunchConfiguration, Task<string?>> AskVmOptions { get; set; } = null!;

    private void AddLaunchJdkActions()
    {
        PickRunJdk = async configuration =>
        {
            await ShellReady.Landed;
            return await new RunJdkDialog(configuration).ShowDialog<string?>(this);
        };
        AskVmOptions = configuration => new VmOptionsDialog(configuration).ShowDialog<string?>(this);
        Actions.Add(new EditorAction(EditorActions.EditVmOptions, "Edit VM Options…", () => Session is { IsTrusted: true } && SelectedShellRun() is null && SelectedGradleRun() is null && CurrentLaunch() is not null,
            () => UnawaitedWork.Observe(EditVmOptionsAsync())));
        Actions.Add(new EditorAction(EditorActions.ChooseRunJdk, "Choose JDK for Run…", () => Session is { IsTrusted: true } && SelectedShellRun() is null && SelectedGradleRun() is null && CurrentLaunch() is not null,
            () => UnawaitedWork.Observe(ChooseRunJdkAsync())));
    }

    /// <summary>The tool window shown as a run begins: Build when the launch compiles before starting the program,
    /// Run when the build tool's own run task compiles and runs in the console directly.</summary>
    private static string RunStartWindow(ProjectSession session, JvmLaunchConfiguration configuration) =>
        ModelOf(session, configuration) is { } snapshot && !JvmLaunch.BuildsBeforeLaunch(snapshot, configuration)
            ? ToolWindowIds.Run
            : ToolWindowIds.Build;

    /// <summary>Run: saves modified files, then runs the current main class on its saved configuration's JDK, or shows the
    /// banner when that JDK is missing.</summary>
    public Task RunCurrentAsync() => RunCurrentAsync(LaunchMode.Run);

    private async Task RunCurrentAsync(LaunchMode mode)
    {
        if (Session is not { } session || await CurrentLaunchAsync() is not { } configuration)
        {
            return;
        }
        await StartLaunchAsync(session, configuration, mode);
    }

    private async Task StartLaunchAsync(ProjectSession session, JvmLaunchConfiguration configuration, LaunchMode mode)
    {
        if (!LaunchJdkReady(session, configuration, out string? refused))
        {
            if (refused is not null)
            {
                ToolDock.ShowBehind(ToolWindowIds.Build);
                BuildTool.Reset();
                BuildTool.AppendError(refused);
            }
            return;
        }
        if (SaveAllModified() is { } unsaved)
        {
            ToolDock.ShowBehind(ToolWindowIds.Build);
            BuildTool.Reset();
            BuildTool.AppendError(unsaved);
            return;
        }
        if (mode == LaunchMode.Debug)
        {
            lastOfBuild = configuration.Owner is null ? null : configuration;
            ToolDock.ShowBehind(ToolWindowIds.Debug);
            MainDebugPage().Console.Reset();
            await session.DebugAsync(configuration);
            return;
        }
        await RunLaunchAsync(session, configuration, mode);
    }

    private async Task RunLaunchAsync(ProjectSession session, JvmLaunchConfiguration configuration, LaunchMode mode)
    {
        lastOfBuild = configuration.Owner is null ? null : configuration;
        string startWindow = RunStartWindow(session, configuration);
        ToolDock.ShowBehind(startWindow);
        ProcessResult? result = null;
        if (mode == LaunchMode.Profile)
        {
            await ProfileOrSayAsync(async () => result = await session.ProfileAsync(configuration));
        }
        else
        {
            result = await session.RunAsync(configuration);
        }
        if (result is null)
        {
            return;
        }
        if (startWindow != ToolWindowIds.Build && result.ExitCode != 0 && result.Output.Count > 0)
        {
            ToolDock.ShowBehind(ToolWindowIds.Build);
        }
    }

    private async Task DebugAsync(ProjectSession session, JvmLaunchConfiguration configuration)
    {
        JvmLaunchConfiguration chosen = await CurrentLaunchAsync() ?? configuration;
        if (!LaunchJdkReady(session, chosen, out string? refused))
        {
            if (refused is not null)
            {
                MainDebugPage().Status = refused;
            }
            return;
        }
        lastOfBuild = chosen.Owner is null ? null : chosen;
        await session.DebugAsync(chosen);
    }

    /// <summary>Whether a configuration's JDK can be launched on: a missing one shows the banner, one too old for the
    /// module says so in <paramref name="refused"/>.</summary>
    private bool LaunchJdkReady(ProjectSession session, JvmLaunchConfiguration configuration, out string? refused)
    {
        refused = null;
        launchMissing = null;
        if (configuration.Jdk.Length == 0 || ModelOf(session, configuration) is not { } snapshot || JvmTarget.Named(snapshot, configuration.Module).Module is not { } module)
        {
            ShowMissingJdks();
            return true;
        }
        try
        {
            JdkEnvironment.Current.ResolveLaunchHome(module, configuration);
            ShowMissingJdks();
            return true;
        }
        catch (LaunchJdkMissingException missing)
        {
            SelectedBuild? link = session.Linked.Builds.FirstOrDefault(build => build.IsLink && ReferenceEquals(build.Snapshot, snapshot));
            launchMissing = new MissingJdk(missing.Configuration, missing.Requirement) { Build = link?.Called };
            launchMissingOf = link?.Owner;
            ShowMissingJdks();
            return false;
        }
        catch (InvalidDataException tooOld)
        {
            refused = tooOld.Message;
            ShowMissingJdks();
            return false;
        }
    }

    /// <summary>Choose JDK for Run…: a JDK by name (or the module's) saved in the current main class's configuration.</summary>
    public async Task ChooseRunJdkAsync()
    {
        if (Session is not { } session || await CurrentLaunchAsync() is not { } configuration || await PickRunJdk(configuration) is not { } name)
        {
            return;
        }
        string main = configuration.MainClass[(configuration.MainClass.LastIndexOf('.') + 1)..];
        if (!await SavedLaunchAsync(session, configuration with
        {
            Name = configuration.Name is "Current" or "" ? main : configuration.Name,
            Jdk = name,
            JavaHome = string.Empty,
        }))
        {
            return;
        }
        launchMissing = null;
        ShowMissingJdks();
    }
}

/// <summary>Edit VM Options…: the options the JVM starts with, saved in the current main class's configuration, as
/// IntelliJ's run configuration keeps them.</summary>
public sealed partial class EditorWindow
{
    public async Task EditVmOptionsAsync()
    {
        if (Session is not { } session || await CurrentLaunchAsync() is not { } configuration || await AskVmOptions(configuration) is not { } line)
        {
            return;
        }
        string main = configuration.MainClass[(configuration.MainClass.LastIndexOf('.') + 1)..];
        await SavedLaunchAsync(session, configuration with
        {
            Name = configuration.Name is "Current" or "" ? main : configuration.Name,
            VmOptions = VmOptionsLine.Split(line),
        });
    }

    /// <summary>Saves a launch configuration; false where it could not be, which the status bar says.</summary>
    private async Task<bool> SavedLaunchAsync(ProjectSession session, JvmLaunchConfiguration configuration)
    {
        try
        {
            await session.Launches.SaveAsync(configuration);
            return true;
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            StatusText = $"The launch configuration was not saved: {refused.Message}";
            return false;
        }
    }
}

/// <summary>Choose JDK for Run: the module's own JDK, or one of the JDK table by name; closes with the name (empty for
/// the module's), or null.</summary>
public sealed class RunJdkDialog : IdeWindow
{
    public const string ModulesJdk = "The module's JDK";

    public RunJdkDialog(JvmLaunchConfiguration configuration)
    {
        Title = "Choose JDK for Run";
        Width = 520;
        List<string> names = [ModulesJdk, .. JdkEnvironment.Current.Registry.All().Select(jdk => jdk.Name)];
        ListBox list = new() { ItemsSource = names, Height = 220 };
        list.SelectedItem = configuration.Jdk.Length > 0 && names.Contains(configuration.Jdk) ? configuration.Jdk : ModulesJdk;
        string Chosen() => list.SelectedItem as string is { } name && name != ModulesJdk ? name : string.Empty;
        Button choose = DialogFooter.Default("Choose");
        choose.Click += (_, _) => Close(Chosen());
        list.DoubleTapped += (_, _) => Close(Chosen());
        DialogFooter.Question(this, Title,
            [DialogFooter.Paragraph($"The JDK {configuration.MainClass} runs and debugs on. A JDK chosen by name travels with the run configuration; another machine finds one of the same release."), list],
            DialogFooter.Of(choose, DialogFooter.Cancel(() => Close(null))));
        FirstKeys = list;
    }
}
