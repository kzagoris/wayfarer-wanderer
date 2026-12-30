using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Run with Compose Hot Reload, as IntelliJ IDEA offers it for a Compose for Desktop main: the current main class
/// of a Gradle module that draws with Compose is started by the module's <c>hotRun</c> task
/// (<see cref="ProjectSession.HotRunAsync"/>), its output in the Run window; each save of a file of the project while it
/// runs asks the module's <c>reload</c> task (<see cref="ProjectSession.HotReloadAsync"/>) to swap what changed into the
/// running program, its state kept; and the toolbar's ⚡ chip says how the last reload went (a compile error stops one:
/// the chip says so and opens Build). A reload that compiled draws the open Compose previews again too.</summary>
public sealed partial class EditorWindow
{
    /// <summary>How long after a save the program is reloaded, so a Save All reloads once.</summary>
    public static readonly TimeSpan HotReloadPause = TimeSpan.FromMilliseconds(300);

    private Debounce hotReload = null!;
    private bool reloading;
    private bool reloadAgain;

    /// <summary>The toolbar's ⚡ chip: how the program running with Hot Reload last reloaded; opens Build.</summary>
    public Button HotReloadChip { get; } = new()
    {
        Classes = { StyleClasses.Caption },
        VerticalAlignment = VerticalAlignment.Center,
        IsVisible = false,
    };

    /// <summary>What the chip says, while it shows: for tests.</summary>
    public string? HotReloadShown => HotReloadChip.IsVisible ? HotReloadChip.Content as string : null;

    /// <summary>How many reloads ended: for tests.</summary>
    public int HotReloads { get; private set; }

    private void AddHotReloadActions()
    {
        Actions.Add(new EditorAction(EditorActions.RunWithHotReload, "Run with Compose Hot Reload",
            () => HotReloadWhyNot() is null, RunWithHotReload)
        {
            WhyNot = HotReloadWhyNot,
        });
        hotReload = new Debounce(HotReloadPause, ReloadAsync);
        HotReloadChip.Click += (_, _) => ToolDock.Show(ToolWindowIds.Build);
        ToolTip.SetTip(HotReloadChip, "Compose Hot Reload: the last reload. Click to see its output in Build");
        Closed += (_, _) => hotReload.Stop();
    }

    /// <summary>Why Run with Compose Hot Reload cannot start now, or null.</summary>
    private string? HotReloadWhyNot()
    {
        if (Session is not { } session)
        {
            return "Open a Gradle project to run it with Compose Hot Reload";
        }
        (SelectedBuild Of, JvmLaunchConfiguration Launch)? current = CurrentRun();
        if ((current?.Of.Snapshot ?? session.Snapshot) is { BuildSystem: not JvmBuildSystem.Gradle })
        {
            return "Compose Hot Reload runs through Gradle";
        }
        if (session.IsRunning)
        {
            return "Something is running: stop it first";
        }
        if (current is not var (of, launch) || JvmTarget.Named(of.Snapshot, launch.Module).Module is not { } module)
        {
            return (session.Linked.HasLinks ? WhyNotCurrentFile()?.TrimEnd('.') : null) ?? "Open a file with a main function to run it";
        }
        WorkspaceSnapshot snapshot = of.Snapshot;
        return WhyNotCurrentFile() is { } alike ? alike.TrimEnd('.')
            : !ComposeHotReload.UsesCompose(module) ? $"{module.Name} does not use Compose"
            : JvmTarget.ForLaunch(snapshot, launch with { BuildTask = string.Empty }) is ({ } target, _) && ComposeHotReload.WhyNot(target, launch.MainClass) is { } why ? why
            : session.WhyNotSteps(session.TargetOf(launch));
    }

    private void RunWithHotReload()
    {
        if (Session is { IsTrusted: false })
        {
            UnawaitedWork.Observe(EnsureTrustedAndRunAsync("run", "Run with Compose Hot Reload", RunWithHotReload));
            return;
        }
        UnawaitedWork.Observe(RunWithHotReloadAsync());
    }

    /// <summary>Saves modified files, then runs the current main class with Compose Hot Reload until it ends.</summary>
    public async Task RunWithHotReloadAsync()
    {
        if (Session is not { } session || await CurrentLaunchAsync() is not { } configuration)
        {
            return;
        }
        ToolDock.ShowBehind(ToolWindowIds.Build);
        if (SaveAllModified() is { } unsaved)
        {
            BuildTool.Reset();
            BuildTool.AppendError(unsaved);
            return;
        }
        if (!LaunchJdkReady(session, configuration, out string? refused))
        {
            if (refused is not null)
            {
                BuildTool.AppendError(refused);
            }
            return;
        }
        lastLaunch = LaunchMode.Run;
        lastOfBuild = configuration.Owner is null ? null : configuration;
        ShowHotReload("⚡ Starting…");
        try
        {
            await session.HotRunAsync(configuration);
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
        catch (Exception notRun) when (notRun is InvalidDataException or LaunchJdkMissingException or TargetChangedException or SelectionRefusedException)
        {
            BuildTool.AppendError(notRun.Message);
        }
        finally
        {
            hotReload.Stop();
            ShowHotReload(null);
            UpdateToolbar();
        }
    }

    /// <summary>A file of the project was saved while a program runs with Hot Reload: it is reloaded after a pause.</summary>
    private void HotReloadFileSaved(string path)
    {
        if (Session is not { HotReloading: not null } session || !PathNames.IsUnder(path, session.Root))
        {
            return;
        }
        hotReload.Restart();
    }

    /// <summary>A save's reload: one at a time, a save during one reloading again once it ends.</summary>
    private async Task ReloadAsync()
    {
        if (Session is not { HotReloading: not null } session)
        {
            return;
        }
        if (reloading)
        {
            reloadAgain = true;
            return;
        }
        reloading = true;
        ShowHotReload("⚡ Reloading…");
        try
        {
            ProcessResult? result = await session.HotReloadAsync();
            HotReloads++;
            if (result is null || Session != session || session.HotReloading is null)
            {
                return;
            }
            if (result.ExitCode == 0)
            {
                ShowHotReload(string.Create(CultureInfo.InvariantCulture, $"⚡ Reloaded · {FormatSeconds(result.Elapsed)}"));
                // The reload compiled the module: its Compose previews draw the new classes too.
                FollowComposeBuild(true);
            }
            else
            {
                ShowHotReload("⚡ Reload failed");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception failure) when (failure is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ShowHotReload("⚡ Reload failed");
            BuildTool.AppendError($"Could not reload: {failure.Message}");
        }
        finally
        {
            reloading = false;
            if (reloadAgain && Session?.HotReloading is not null)
            {
                reloadAgain = false;
                hotReload.Restart();
            }
        }
    }

    /// <summary>A save, followed by what follows saves: the Compose previews' build and Hot Reload's reload.</summary>
    private void FollowSave(string path)
    {
        ComposeFileSaved(path);
        HotReloadFileSaved(path);
    }

    /// <summary>The chip says <paramref name="words"/>, or hides for null.</summary>
    private void ShowHotReload(string? words)
    {
        HotReloadChip.Content = words;
        HotReloadChip.IsVisible = words is not null;
    }

    private static string FormatSeconds(TimeSpan elapsed) => elapsed.TotalSeconds < 1
        ? string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, (int)Math.Round(elapsed.TotalMilliseconds))} ms")
        : string.Create(CultureInfo.InvariantCulture, $"{elapsed.TotalSeconds:0.0} s");
}
