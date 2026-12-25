using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The missing-JDK banner, as IntelliJ shows a missing SDK: after every import whose model asks for a JDK no JDK
/// here meets, it names the first and how many more, with Choose… (pick from the JDK table, or add one from disk) and
/// Download… (the Download JDK dialog), each followed by a new import. A second banner offers to download Temurin 21
/// when no JVM new enough to run Wayfarer's project host is found.</summary>
public sealed partial class EditorWindow
{
    public Border JdkBanner { get; private set; } = null!;

    public TextBlock JdkBannerText { get; } = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap };

    public Button ChooseJdkButton { get; } = new() { Content = "Choose…" };

    public Button DownloadJdkButton { get; } = new() { Content = "Download…" };

    public Button ProjectStructureButton { get; } = new() { Content = "Project Structure…" };

    /// <summary>Shows Project Structure at a page and waits for it to close; the dialog unless a test sets another.</summary>
    public Func<ProjectStructureDialog, Task<bool>> ShowStructure { get; set; } = null!;

    /// <summary>Shown when no tooling JVM is found: Wayfarer cannot read the project until one is.</summary>
    public Border ToolingJvmBanner { get; private set; } = null!;

    public Button DownloadToolingJvmButton { get; } = new() { Content = "Download Temurin 21…" };

    public Button ChooseToolingJvmButton { get; } = new() { Content = "Choose…" };

    /// <summary>What the banner's model asks for that no JDK meets, in the order the banner names them.</summary>
    public IReadOnlyList<MissingJdk> MissingJdkList { get; private set; } = [];

    /// <summary>The JDK the last import could not start without; null when it could.</summary>
    private MissingJdk? importMissing;

    /// <summary>Asks the person for a JDK for a missing requirement; the picker dialog unless a test sets another.</summary>
    public Func<MissingJdk, Task<Jdk?>> PickJdk { get; set; } = null!;

    /// <summary>Downloads a JDK for a requirement, or null when the person cancels; the Download JDK dialog unless a test
    /// sets another.</summary>
    public Func<JdkRequirement, Task<Jdk?>> DownloadJdk { get; set; } = null!;

    /// <summary>Maven Central client used by MCP library tools; defaults to <see cref="JdkDownloads.Http"/> when null.</summary>
    public MavenCentral? MavenCentralClient { get; set; }

    /// <summary>Local Maven repository folder used by MCP library tools; defaults to <see cref="MavenCentral.LocalRepository"/> when null.</summary>
    public string? MavenLocalRepository { get; set; }

    /// <summary>Re-imports the trusted workspace after an agent changes project structure or adds a library.</summary>
    internal async Task ReimportForAgentAsync(ProjectSession session, CancellationToken cancel)
    {
        if (Session == session && session.IsTrusted)
        {
            await ImportAgainAsync(session).WaitAsync(cancel);
        }
    }

    private void AddMissingJdkNotices()
    {
        // Each lists or adds to the JDK table, which stands once the login shell's environment does.
        PickJdk = async missing =>
        {
            await ShellReady.Landed;
            return await new JdkPickerDialog(missing).ShowDialog<Jdk?>(this);
        };
        DownloadJdk = async wanted =>
        {
            await ShellReady.Landed;
            return await new JdkDownloadDialog(wanted).ShowDialog<Jdk?>(this);
        };
        ChooseJdkButton.Click += (_, _) => UnawaitedWork.Observe(ChooseJdkAsync());
        DownloadJdkButton.Click += (_, _) => UnawaitedWork.Observe(DownloadMissingJdkAsync());
        ProjectStructureButton.Click += (_, _) => UnawaitedWork.Observe(ShowProjectStructureAsync(ProjectStructureDialog.ProblemsPage));
        ShowStructure = dialog => dialog.ShowDialog<bool>(this);
        JdkBanner = new Border
        {
            IsVisible = false,
            Child = NoticeStack.Body(JdkBannerText, ChooseJdkButton, DownloadJdkButton, ProjectStructureButton),
        };
        DownloadToolingJvmButton.Click += (_, _) => UnawaitedWork.Observe(DownloadToolingJvmAsync());
        ChooseToolingJvmButton.Click += (_, _) => UnawaitedWork.Observe(ChooseToolingJvmAsync());
        ToolingJvmBanner = new Border
        {
            IsVisible = false,
            Child = NoticeStack.Body(
                new TextBlock
                {
                    Text = $"Wayfarer needs Java {JdkEnvironment.Minimum} or later to read projects, and none was found.",
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                },
                DownloadToolingJvmButton, ChooseToolingJvmButton),
        };
        Notices.Add(ToolingJvmBanner);
        Notices.Add(ImportProblemBanner());
        Notices.Add(JdkBanner);
    }

    /// <summary>Shows the banner for the session's accepted model, or puts it away when nothing is missing.</summary>
    private void ShowMissingJdks()
    {
        MissingJdkList = Session is { IsTrusted: true } session
            ? [.. importMissing is { } import ? new[] { import } : [], .. JdkEnvironment.Current.Missing(session.Snapshot), .. launchMissing is { } launch ? new[] { launch } : []]
            : [];
        JdkBannerText.Text = JdkEnvironment.Current.SayMissing(MissingJdkList);
        JdkBanner.IsVisible = MissingJdkList.Count > 0;
    }

    /// <summary>Whether an import failed for want of a tooling JVM: the tooling banner shows until one is found.</summary>
    private static bool ToolingJvmMissing(Exception failure) =>
        failure is ProjectHostFailed { InnerException: ToolingJvmMissingException };

    private void ShowToolingJvmMissing(bool missing) => ToolingJvmBanner.IsVisible = missing;

    /// <summary>Choose…: a JDK for the first missing requirement, put where that requirement looks, then the folder
    /// imported again through the session, as a changed build file would have it.</summary>
    public async Task ChooseJdkAsync()
    {
        if (Session is not { } session || MissingJdkList.Count == 0)
        {
            return;
        }
        MissingJdk missing = MissingJdkList[0];
        if (await PickJdk(missing) is not { } chosen || Session != session)
        {
            return;
        }
        await UseJdkAsync(session, missing, chosen);
    }

    /// <summary>Download…: the Download JDK dialog for the first missing requirement; the JDK it downloads is put where
    /// that requirement looks, as Choose… puts one, and the folder imported again.</summary>
    public async Task DownloadMissingJdkAsync()
    {
        if (Session is not { } session || MissingJdkList.Count == 0)
        {
            return;
        }
        MissingJdk missing = MissingJdkList[0];
        if (await DownloadJdk(missing.Requirement) is not { } downloaded || Session != session)
        {
            return;
        }
        await UseJdkAsync(session, missing, downloaded);
    }

    private async Task UseJdkAsync(ProjectSession session, MissingJdk missing, Jdk chosen)
    {
        JdkEnvironment.Current.ChooseMissing(session.Root, missing, chosen);
        if (missing.Requirement.Source == JdkRequirement.Launch)
        {
            // A run configuration's JDK: nothing the import reads changed.
            launchMissing = null;
            ShowMissingJdks();
            return;
        }
        await ImportAgainAsync(session);
    }

    private async Task ImportAgainAsync(ProjectSession session, bool retryJava = false)
    {
        long previousGeneration = session.Snapshot?.Generation ?? 0;
        CancellationToken lifetime = semanticLifetime.Token;
        try
        {
            await session.ImportOwnAsync();
            PutImportProblemAway(session);
            // Where that let the language servers go, the rest of this is of the ones after them.
            if (Session == session && session.WhyNoBuild is not null) lifetime = semanticLifetime.Token;
            ShowToolingJvmMissing(false);
        }
        catch (OperationCanceledException) when (retryJava && !lifetime.IsCancellationRequested
            && (session.IsImporting || session.Snapshot?.Generation > previousGeneration))
        {
            // A watched build-file edit can start a newer model import just as Retry is clicked.
            await session.WaitForImportAsync(lifetime).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception failure) when (ToolingJvmMissing(failure))
        {
            ShowToolingJvmMissing(true);
            return;
        }
        catch (ProjectHostFailed)
        {
            // The import banner says why, with Try Again; the model shown stays the last good one.
            return;
        }
        if (Session != session || lifetime.IsCancellationRequested)
        {
            return;
        }
        await MarkExplorerAsync(session);
        if (Session != session || lifetime.IsCancellationRequested)
        {
            return;
        }
        if (!session.IsStale && session.Snapshot is { } snapshot)
        {
            ReloadLanguageModels(snapshot, restartJava: retryJava);
        }
        else if (retryJava && session.Snapshot is null && HasModelFor(session, "java"))
        {
            UnawaitedWork.Observe(RestartJavaAfterImportAsync(semanticLifetime.Token));
        }
        ShowMissingJdks();
    }

    /// <summary>Project Structure, at <paramref name="page"/> (and on the Modules page at <paramref name="module"/>, by its
    /// <paramref name="key"/> where that is known); what it changed is imported again as it closes. Of the opened folder's own build, or
    /// of a linked one where <paramref name="of"/> is one: its files are edited then, and it alone is imported again.</summary>
    public async Task ShowProjectStructureAsync(string? page = null, string? module = null, JvmModuleKey? key = null, SelectedBuild? of = null)
    {
        if (Session is not { } session)
        {
            return;
        }
        await ShellReady.Landed;
        if (Session != session)
        {
            return;
        }
        if (of is { IsLink: true })
        {
            ProjectStructureDialog its = new(of.Snapshot.Root, of.Snapshot, page, module, key) { OpenFile = OpenSource, WhyNotEdit = of.WhyNotEditAsShown };
            if (await ShowStructure(its) && Session == session && session.IsTrusted) await session.Linked.ReloadAsync(of.Owner!);
            return;
        }
        SelectedBuild? own = session.Linked.HasLinks ? session.Linked.Builds.FirstOrDefault(build => !build.IsLink) : null;
        ProjectStructureDialog dialog = new(session.Root, own?.Snapshot ?? session.Snapshot, page, module, key) { OpenFile = OpenSource, WhyNotEdit = own is null ? null : own.WhyNotEditAsShown };
        if (await ShowStructure(dialog) && Session == session && session.IsTrusted)
        {
            await ImportAgainAsync(session);
        }
    }

    /// <summary>Download Temurin 21…: the JDK downloaded becomes the tooling JDK, and the folder is read again.</summary>
    public async Task DownloadToolingJvmAsync()
    {
        if (await DownloadJdk(JdkEnvironment.RecoveryRequirement) is not { } downloaded)
        {
            return;
        }
        await UseToolingJvmAsync(downloaded);
    }

    /// <summary>Choose…: a JDK of the table new enough to run the host, or one added from disk.</summary>
    public async Task ChooseToolingJvmAsync()
    {
        MissingJdk tooling = new(null, new JdkRequirement(null, JdkEnvironment.Minimum, null, JdkRequirement.Tooling));
        if (await PickJdk(tooling) is not { } chosen)
        {
            return;
        }
        await UseToolingJvmAsync(chosen.Origin == JdkOrigin.Detected ? JdkEnvironment.Current.Registry.Add(chosen.Home) : chosen);
    }

    private async Task UseToolingJvmAsync(Jdk jdk)
    {
        JdkEnvironment.Current.Registry.ToolingName = jdk.Name;
        ShowToolingJvmMissing(false);
        if (Session is { IsTrusted: true } session)
        {
            await ImportAgainAsync(session);
        }
    }
}

/// <summary>Choose JDK: the JDKs of the table that meet a missing requirement's feature, and Add JDK from Disk… for one
/// that is not there yet; closes with the JDK chosen, or null.</summary>
public sealed class JdkPickerDialog : IdeWindow
{
    private readonly MissingJdk missing;
    private readonly ListBox list = new() { Height = 220 };
    private readonly TextBlock problem = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false };

    public JdkPickerDialog(MissingJdk missing)
    {
        this.missing = missing;
        Title = "Choose JDK";
        Width = 560;
        list.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(Row.Text));
        Button choose = DialogFooter.Default("Choose");
        choose.Click += (_, _) => Close(list.SelectedItem is Row row ? row.Jdk : null);
        list.DoubleTapped += (_, _) => Close(list.SelectedItem is Row row ? row.Jdk : null);
        Button add = new() { Content = "Add JDK from Disk…" };
        add.Click += (_, _) => UnawaitedWork.Observe(AddFromDiskAsync());
        Button download = new() { Content = "Download JDK…" };
        download.Click += (_, _) => UnawaitedWork.Observe(DownloadAsync());
        string heading = missing.Requirement.Source == JdkRequirement.Tooling
            ? $"Wayfarer's project host needs {missing.Requirement.Describe()}."
            : JdkEnvironment.Current.SayMissing([missing]).Replace(" No installed JDK matches.", string.Empty, StringComparison.Ordinal);
        List<Control> paragraphs = [DialogFooter.Paragraph(heading), list, problem];
        DialogFooter.Question(this, "Choose JDK", paragraphs, DialogFooter.Of(choose, DialogFooter.Cancel(() => Close(null))),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { add, download } });
        FirstKeys = list;
        Fill(null);
    }

    private void Fill(Jdk? select)
    {
        Row[] rows = [.. JdkEnvironment.Current.MissingCandidates(missing.Requirement).Select(jdk => new Row(jdk))];
        list.ItemsSource = rows;
        list.SelectedItem = rows.FirstOrDefault(row => select is not null && PathNames.Same(row.Jdk.Home, select.Home)) ?? rows.FirstOrDefault();
        if (rows.Length == 0)
        {
            Say($"No JDK in the table meets {missing.Requirement.Describe()}. Add one from disk.");
        }
    }

    private async Task DownloadAsync()
    {
        if (await new JdkDownloadDialog(missing.Requirement).ShowDialog<Jdk?>(this) is { } downloaded)
        {
            Close(downloaded);
        }
    }

    private async Task AddFromDiskAsync()
    {
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Add JDK from Disk" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } home)
        {
            return;
        }
        try
        {
            Jdk added = JdkEnvironment.Current.Registry.Add(home);
            problem.IsVisible = false;
            Fill(added);
            if (missing.Requirement.Feature is int feature && added.Feature != feature)
            {
                Say($"{added.Name} is JDK {added.Feature}; this needs JDK {feature}. It was added to the JDK table.");
            }
        }
        catch (ArgumentException refused)
        {
            Say(refused.Message);
        }
    }

    private void Say(string text)
    {
        problem.Text = text;
        problem.IsVisible = true;
    }

    private sealed record Row(Jdk Jdk)
    {
        public string Text => $"{Jdk.Name}    {Jdk.Version}    {Jdk.Home}";
    }
}
