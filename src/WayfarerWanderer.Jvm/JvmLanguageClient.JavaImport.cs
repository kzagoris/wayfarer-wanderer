using System.Text.Json;

namespace WayfarerWanderer.Jvm;

public sealed partial class JvmLanguageClient
{
    private readonly JdtImportHealth? javaImport;

    public IReadOnlyList<JavaImportProblem> JavaImportProblems => OwnsModel ? modelProblems : javaImport?.Problems ?? [];

    /// <summary>The JDT LS this client started, read when it started; null for another language's server.</summary>
    public JdtlsInstall? JdtlsInstall { get; private set; }

    /// <summary>JDT LS's own log, which holds every entry it forwarded and those it did not; null for another server.</summary>
    public string? ServerLogPath => language == "java" && state is { } workspace ? Path.Combine(workspace, "workspace", ".metadata", ".log") : null;

    public JavaImportProblem? JavaImportProblemFor(string path) =>
        OwnsModel ? snapshot is { } current ? JdtImportHealth.ForPath(current, modelProblems, path) : null : javaImport?.ProblemFor(path);

    public static JavaImportProblem? JavaImportProblemFor(
        WorkspaceSnapshot snapshot, string path, IReadOnlyList<JavaImportProblem> problems) =>
        JdtImportHealth.ForPath(snapshot, problems, path);

    private void CheckJavaImportRecovery()
    {
        if (javaImport is not { } health || !Commands.Contains("java.project.getSettings"))
            return;
        _ = CheckJavaImportAsync(health);
    }

    private async Task CheckJavaImportAsync(JdtImportHealth health)
    {
        bool changed;
        try { changed = await health.CheckAsync(JavaProjectSettingsAsync, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception error) when (error is InvalidOperationException or IOException or TimeoutException or OperationCanceledException)
        {
            return;
        }
        if (changed) StatusChanged?.Invoke();
    }

    /// <summary>The classpath check's seam: a module's Eclipse project settings, as JDT LS's
    /// <c>java.project.getSettings</c> command answers them.</summary>
    private Task<JsonElement> JavaProjectSettingsAsync(string moduleRoot, IReadOnlyList<string> keys, CancellationToken cancel) =>
        RequestAsync("workspace/executeCommand", new
        {
            command = "java.project.getSettings",
            arguments = new object[] { new Uri(moduleRoot).AbsoluteUri, keys },
        }, cancel);
}
