using Avalonia.Controls;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

public sealed partial class EditorWindow
{
    private readonly Button javaImportButton = StatusWidget();
    private string? javaImportCompletionMessage;
    private bool retryingJavaImport;

    private JavaImportProblem? JavaImportProblemFor(string path)
    {
        if (Language(path) != "java" || Session is not { IsTrusted: true } session || !HasModelFor(session, "java"))
            return null;
        return languageClients.TryGetValue("java", out JvmLanguageClient? client)
            ? client.JavaImportProblemFor(path) : JavaImportProblem.For([.. session.Linked.Builds.Select(build => build.Snapshot)], javaImportCarryOver.Problems, path);
    }

    private string EmptyCompletionMessage(JvmLanguageClient client, string path)
    {
        if (client.JavaImportProblemFor(path) is { } problem)
            return javaImportCompletionMessage = $"Java import failed. {problem.Summary}";
        if (!client.IsReady)
            return $"{(Language(path) == "kotlin" ? "Kotlin" : "Java")} is still importing the project.";
        return "No suggestions here.";
    }

    private void ShowJavaImportMenu(Control anchor)
    {
        if (SourcePath is not { } path || Session is not { IsTrusted: true } session || JavaImportProblemFor(path) is null)
            return;
        Control details = MenuChoice.Of("Show Details", false, () =>
        {
            if (Session != session || JavaImportProblemFor(path) is not { } problem) return;
            BuildTool.AppendError($"Java language-server import failed. {problem.Summary}");
            if (problem.Details != problem.Summary) BuildTool.Append(problem.Details);
            ToolDock.Activate(ToolWindowIds.Build);
        });
        Control retry = MenuChoice.Of("Retry Java Import", false, () => UnawaitedWork.Observe(RetryJavaImportAsync(session)));
        retry.IsEnabled = !retryingJavaImport && !(startingClients.TryGetValue("java", out var starting) && !starting.IsCompleted);
        ShowOver(anchor, [details, retry]);
    }

    internal async Task RetryJavaImportAsync(ProjectSession session)
    {
        if (retryingJavaImport || Session != session || !session.IsTrusted) return;
        retryingJavaImport = true;
        try { await ImportAgainAsync(session, retryJava: true); }
        finally { retryingJavaImport = false; }
    }
}
