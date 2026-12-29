using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Welcome;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>
/// An import is never silent, however long it takes: while one runs the status bar says so beside the spinner, with its
/// running time and the step the build tool is on (a download with its megabytes), and Stop ends it; the build tool's
/// lines go to Build. Its end is told in the status bar and Build, and an import that failed or was stopped leaves a
/// banner that says why, with Try Again. The window never waits on an import to be usable.
/// </summary>
public sealed partial class EditorWindow
{
    /// <summary>The work id the import runs under in the status bar.</summary>
    public const string ImportWork = "app.import";

    private readonly DispatcherTimer importClock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly System.Diagnostics.Stopwatch importTime = new();
    private Working? importWorking;
    private long importGeneration;
    private ImportStep? importStep;
    private string importName = string.Empty;

    /// <summary>Shown when the last import failed or was stopped: the folder has no model until one succeeds.</summary>
    public Border ImportBanner { get; private set; } = null!;

    public TextBlock ImportBannerTitle { get; } = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };

    public TextBlock ImportBannerText { get; } = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 4, TextTrimming = TextTrimming.CharacterEllipsis };

    public Button ImportAgainButton { get; } = new() { Content = "Try Again", VerticalAlignment = VerticalAlignment.Center };

    public Button ImportOutputButton { get; } = new() { Content = "Show Output", VerticalAlignment = VerticalAlignment.Center };

    /// <summary>What the status bar says of the import running, or null with none.</summary>
    public string? ImportShown => importWorking?.Stage;

    /// <summary>Try Again: the trusted folder imported anew; the banner goes as the import starts.</summary>
    public Task TryImportAgainAsync() => Session is { IsTrusted: true } session ? ImportAgainAsync(session) : Task.CompletedTask;

    private Border ImportProblemBanner()
    {
        ImportAgainButton.Click += (_, _) => UnawaitedWork.Observe(TryImportAgainAsync());
        ImportOutputButton.Click += (_, _) => ToolDock.Activate(ToolWindowIds.Build);
        ImportBannerText.Bind(TextBlock.ForegroundProperty, ImportBannerText.GetResourceObservable(TokenKeys.TextMuted));
        ImportBanner = new Border
        {
            IsVisible = false,
            Child = NoticeStack.Body(
                new StackPanel { Spacing = 2, Children = { ImportBannerTitle, ImportBannerText } },
                ImportAgainButton, ImportOutputButton),
        };
        importClock.Tick += (_, _) => SayImport();
        return ImportBanner;
    }

    /// <summary>Follows a new session's imports, from the first.</summary>
    private void FollowImports(ProjectSession session)
    {
        ImportBanner.IsVisible = false;
        session.ImportStarted += generation => { if (Session == session) ImportStarted(session, generation); };
        session.ImportStepped += step => { if (Session == session && step.Generation == importGeneration) { importStep = step; SayImport(); } };
        session.ImportPrinted += line => { if (Session == session && line.Generation == importGeneration) BuildTool.Append(line.Line); };
        session.ImportEnded += ending => { if (Session == session) ImportEnded(ending); };
    }

    private void ImportStarted(ProjectSession session, long generation)
    {
        importGeneration = generation;
        importStep = null;
        importName = Path.GetFileName(Path.TrimEndingDirectorySeparator(session.Root));
        string kind = RecentRow.KindOf(session.Root);
        if (kind is "Maven" or "Gradle")
        {
            importName += $" with {kind}";
        }
        ImportBanner.IsVisible = false;
        importMissing = null;
        BuildTool.Append($"Importing {session.Root}…");
        importTime.Restart();
        importClock.Start();
        if (importWorking is null)
        {
            importWorking = Actions.Registry.Work.Begin(ImportWork, ImportStage());
            if (importWorking is { } work)
            {
                // Stop in the window ends the import, as it ends a build.
                work.Stopping.Register(() => Dispatcher.UIThread.Post(() => UnawaitedWork.Observe(session.CancelCommandAsync("Stop was pressed", withImports: true))));
            }
        }
        SayImport();
        FollowActionButtons();
    }

    private string ImportStage()
    {
        string stage = $"Importing {importName}… {ImportClock.Running(importTime.Elapsed)}";
        return importStep is { } step ? $"{stage} · {step.Shown}" : stage;
    }

    private void SayImport()
    {
        if (importWorking is { HasEnded: false } work)
        {
            work.Say(ImportStage());
        }
    }

    private void ImportEnded(ImportEnding ending)
    {
        if (ending.Generation != importGeneration)
        {
            // A superseded import: the newer one carries on under the same status.
            return;
        }
        // Whether the Kotlin server answers by an older project now is of how this one ended.
        ShowLanguage();
        importClock.Stop();
        importTime.Stop();
        Working? work = importWorking;
        importWorking = null;
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(ending.Root));
        BuildTool.Append(ending.Said);
        switch (ending.Outcome)
        {
            case ImportOutcome.Succeeded:
                // It has a build again, whoever asked for it: what becomes of that is seen anew.
                withoutBuild = null;
                ImportBanner.IsVisible = false;
                work?.Tell(true, $"Imported {name} in {ImportClock.Say(ending.Elapsed)}");
                break;
            case ImportOutcome.Failed when ending.Failure is ProjectHostFailed { InnerException: ToolingJvmMissingException }:
                // The tooling banner says this, with a way out.
                work?.Tell(false, $"{name} was not imported: no JVM to read it with");
                break;
            case ImportOutcome.Failed when ending.Failure is ProjectHostFailed { MissingJdk: { } wanted }:
                // The missing-JDK banner says this, as it does for a module's, and imports again once there is one.
                importMissing = new MissingJdk(null, wanted);
                work?.Tell(false, $"{name} was not imported: it needs {wanted.Describe()}");
                break;
            case ImportOutcome.Failed:
                ShowImportProblem($"Wayfarer could not import {name}", ending.Reason ?? "The build tool gave no reason.");
                work?.Tell(false, $"Import of {name} failed");
                break;
            case ImportOutcome.Cancelled when ending.Reason == ProjectSession.FolderClosed || closing || Session?.WhyNoBuild is not null:
                break;
            case ImportOutcome.Cancelled:
                ShowImportProblem($"The import of {name} was stopped after {ImportClock.Say(ending.Elapsed)}",
                    "Java and Kotlin support, Build and Run need the project imported. Try Again keeps what the build tool finished downloading.");
                work?.Tell(false, $"Import of {name} stopped");
                break;
        }
        ShowMissingJdks();
        work?.Dispose();
        UpdateToolbar();
    }

    /// <summary>The session last found to have no build of its own, whose language servers were let go of then.</summary>
    private ProjectSession? withoutBuild;

    /// <summary>What an earlier import of the folder's own build failed for is of no build any more where the folder has none, and
    /// its language servers are of a model that is no more: they are let go of once, as a folder without a build has none.</summary>
    private void PutImportProblemAway(ProjectSession session)
    {
        if (Session != session) return;
        if (session.WhyNoBuild is null)
        {
            withoutBuild = null;
            return;
        }
        ImportBanner.IsVisible = false;
        importMissing = null;
        if (withoutBuild == session) return;
        withoutBuild = session;
        ResetSemanticSession();
        // Those of builds linked in it are not: Java's starts for them alone.
        JavaFollowsLinks(session);
        KotlinFollowsLinks(session);
    }

    private void ShowImportProblem(string title, string detail)
    {
        ImportBannerTitle.Text = title;
        ImportBannerText.Text = detail;
        ToolTip.SetTip(ImportBannerText, detail);
        ImportBanner.IsVisible = true;
    }
}
