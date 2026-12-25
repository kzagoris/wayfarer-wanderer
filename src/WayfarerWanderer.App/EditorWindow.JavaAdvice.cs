using Avalonia.Controls;
using Avalonia.Media;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The notice that tells why the Java editor does not read the project as its build does (<see cref="JavaImportAdvice"/>):
/// what failed and why where Wayfarer can tell, with Use JDT LS n where Wayfarer's own copy knows the build's Java, Ask an Agent
/// (a prompt on the clipboard for the person's own agent, pointing it at the java_import_status tool), and Details. Closed,
/// it stays closed until the cause changes.</summary>
public sealed partial class EditorWindow
{
    private Border javaAdviceBanner = null!;
    private string? javaAdviceKey;
    private bool switchingJavaServer;

    public TextBlock JavaAdviceTitle { get; } = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };

    public TextBlock JavaAdviceText { get; } = new() { TextWrapping = TextWrapping.Wrap };

    public Button UseWayfarerJdtlsButton { get; } = new();

    public CopyButton AskAgentButton { get; } = new("Ask an Agent");

    public Button JavaAdviceDetailsButton { get; } = new() { Content = "Details" };

    /// <summary>The notice's card, shown while the window has advice to give.</summary>
    public Border JavaAdviceBanner => javaAdviceBanner;

    /// <summary>The window's running Java language server, or null with none.</summary>
    public JvmLanguageClient? JavaLanguageClient => languageClients.GetValueOrDefault("java");

    /// <summary>The advice the window gives now, or null where the Java server took all of the project.</summary>
    public JavaImportAdvice? JavaAdvice { get; private set; }

    private Border JavaAdviceNotice()
    {
        UseWayfarerJdtlsButton.Content = $"Use JDT LS {JavaImportAdvice.WayfarerServer}";
        UseWayfarerJdtlsButton.Click += (_, _) => UnawaitedWork.Observe(JavaAdvice is { OfferWayfarerServer: false, RetryHelps: true } && Session is { } session
            ? RetryJavaImportAsync(session) : UseWayfarerJdtlsAsync());
        JavaAdviceDetailsButton.Click += (_, _) => ShowJavaAdviceDetails();
        ToolTip.SetTip(AskAgentButton, "Copies a prompt for your agent (Claude Code, Codex…) with what Wayfarer knows and where to look");
        JavaAdviceText.Bind(TextBlock.ForegroundProperty, JavaAdviceText.GetResourceObservable(TokenKeys.TextMuted));
        javaAdviceBanner = new Border
        {
            IsVisible = false,
            Child = NoticeStack.Body(new StackPanel { Spacing = 2, Children = { JavaAdviceTitle, JavaAdviceText } },
                UseWayfarerJdtlsButton, AskAgentButton, JavaAdviceDetailsButton),
        };
        return javaAdviceBanner;
    }

    /// <summary>The advice as the evidence stands: the running Java server's problems (or those the last one left), its
    /// install, and the build's Java.</summary>
    private JavaImportAdvice? CurrentJavaAdvice()
    {
        if (Session is not { IsTrusted: true } session || !session.Linked.Builds.SelectMany(build => build.Snapshot.Modules).Any(module => module.SourceRoots.Any(root =>
                root.Kind is JvmSourceKind.MainJava or JvmSourceKind.TestJava)))
            return null;
        JvmLanguageClient? client = languageClients.GetValueOrDefault("java");
        // Which install would serve is told by the login shell's environment; the server's start, after it, looks again.
        if (client is null && !ShellReady.Landed.IsCompleted) return null;
        IReadOnlyList<JavaImportProblem> problems = client?.JavaImportProblems ?? javaImportCarryOver.Problems;
        JdtlsInstall? install = client?.JdtlsInstall ?? JdtlsInstalls.Find();
        return JavaImportAdvice.For(session.Snapshot?.Root ?? session.Root, problems, install) ?? JavaImportAdvice.Older(install, JdtlsInstalls.Preference.Choice);
    }

    /// <summary>The prompt Ask an Agent copies for the advice given now.</summary>
    public string? JavaAgentPrompt() =>
        JavaAdvice is { } advice && Session is { } session
            ? advice.AgentPrompt(session.Root, languageClients.GetValueOrDefault("java")?.ServerLogPath)
            : null;

    private void RefreshJavaAdvice()
    {
        if (javaAdviceBanner is null) return;
        JavaAdvice = CurrentJavaAdvice();
        if (JavaAdvice is not { } advice)
        {
            javaAdviceKey = null;
            javaAdviceBanner.IsVisible = false;
            return;
        }
        if (advice.Key != javaAdviceKey)
        {
            // A new cause shows its card again, even after the last one's was closed.
            javaAdviceBanner.IsVisible = false;
            javaAdviceKey = advice.Key;
            AskAgentButton.Text = JavaAgentPrompt();
        }
        JavaAdviceTitle.Text = advice.Title;
        JavaAdviceText.Text = advice.Explanation;
        // Nothing failed that an agent could look into.
        AskAgentButton.IsVisible = JavaAdviceDetailsButton.IsVisible = !advice.OlderOnly;
        UseWayfarerJdtlsButton.IsVisible = advice.OfferWayfarerServer || advice.RetryHelps;
        UseWayfarerJdtlsButton.IsEnabled = !switchingJavaServer && !retryingJavaImport && serverDownload is null;
        UseWayfarerJdtlsButton.Content = switchingJavaServer ? "Switching…"
            : advice.OfferWayfarerServer ? $"Use JDT LS {JavaImportAdvice.WayfarerServer}" : "Retry Java Import";
        javaAdviceBanner.IsVisible = true;
    }

    private void ShowJavaAdviceDetails()
    {
        if (JavaAdvice is not { } advice) return;
        BuildTool.AppendError($"{advice.Title}. {advice.Explanation}");
        if (advice.Install is { } install) BuildTool.Append($"Java language server: {install.Description} at {install.Home}");
        if (advice.Problem.Details != advice.Problem.Summary) BuildTool.Append(advice.Problem.Details);
        if (languageClients.GetValueOrDefault("java")?.ServerLogPath is { } log && File.Exists(log)) BuildTool.Append($"Server log: {log}");
        ToolDock.Activate(ToolWindowIds.Build);
    }

    /// <summary>Use JDT LS n: Wayfarer's own copy downloaded where it is not, Settings' choice set back to Automatic (which
    /// takes the newer copy) where it names another, and Java's import tried again on it.</summary>
    public async Task UseWayfarerJdtlsAsync()
    {
        if (switchingJavaServer || serverDownload is not null || Session is not { IsTrusted: true } session) return;
        switchingJavaServer = true;
        try
        {
            RefreshJavaAdvice();
            if (JdtlsInstalls.Candidates().Wayfarer is not { Version: { } own } || own < JavaImportAdvice.WayfarerServer)
            {
                // The download is the status bar's work, as any language server's: its progress there, Stop cancelling it.
                try
                {
                    if (await DownloadServerAsWorkAsync("java", null) is null) return;
                }
                catch (LanguageServerDownloadFailed)
                {
                    // The status bar told it, with the work's end.
                    return;
                }
            }
            if (Session != session) return;
            AppSettings before = SettingsKept.Value;
            if (before.JavaLanguageServer is not (JavaLanguageServerChoice.Automatic or JavaLanguageServerChoice.Wayfarer))
                SettingsKept.Apply(before, before with { JavaLanguageServer = JavaLanguageServerChoice.Automatic });
            switchingJavaServer = false;
            await RetryJavaImportAsync(session);
        }
        finally
        {
            switchingJavaServer = false;
            RefreshJavaAdvice();
        }
    }

    /// <summary>What the Java Language Server page of Settings shows of this window.</summary>
    private JavaServerFacts JavaServerFactsNow()
    {
        JvmLanguageClient? client = languageClients.GetValueOrDefault("java");
        JavaImportAdvice? advice = CurrentJavaAdvice();
        string? prompt = advice is not null && Session is { } session ? advice.AgentPrompt(session.Root, client?.ServerLogPath) : null;
        return new(client?.JdtlsInstall, advice, prompt, client?.ServerLogPath,
            Session is { IsTrusted: true } ? UseWayfarerJdtlsAsync : null, OpenSource);
    }
}
