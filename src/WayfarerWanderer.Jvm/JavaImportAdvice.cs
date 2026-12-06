using System.Text;

namespace WayfarerWanderer.Jvm;

/// <summary>What Wayfarer tells a person whose Java editor cannot see the build's libraries, made from the evidence: the
/// problems the server's log and classpath gave (<see cref="JdtImportHealth"/>), the JDT LS in use, and which Java the
/// build asks for, against <see cref="JdtlsJavaSupport"/>. A server the table knows is too old is told before it fails.</summary>
/// <param name="Key">Stays the same while the cause does, so a closed notice stays closed until something changes.</param>
/// <param name="OfferWayfarerServer">Whether Wayfarer's pinned JDT LS imports the build where the one in use cannot.</param>
public sealed record JavaImportAdvice(string Key, string Title, string Explanation, bool OfferWayfarerServer, int? Java,
    JavaImportProblem? Problem, JdtlsInstall? Install)
{
    /// <summary>Whether trying the import again should help: the failure came from a server since replaced by one that imports
    /// the build.</summary>
    public bool RetryHelps { get; init; }

    /// <summary>The JDT LS Wayfarer downloads into its own folder.</summary>
    public static Version WayfarerServer { get; } = Version.Parse(LanguageServerCatalogue.JdtlsVersion);

    /// <summary>The advice for a workspace, or null where nothing is wrong or known to go wrong.</summary>
    public static JavaImportAdvice? For(WorkspaceSnapshot snapshot, IReadOnlyList<JavaImportProblem> problems, JdtlsInstall? install)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(snapshot.Root));
        int? needed = snapshot.Modules.Select(module => module.CompileToolchain.LanguageVersion).Max();
        JavaImportProblem? problem = problems.FirstOrDefault(p => p.Cause is ServerTooOldForJava) ?? problems.FirstOrDefault();

        int? java = null;
        int? newest = install?.KnownNewestJava;
        if (problem?.Cause is ServerTooOldForJava stated)
        {
            java = stated.Java;
            newest = stated.ServerNewestJava ?? newest;
        }
        else if (install?.Version is { } version && needed is int level && JdtlsJavaSupport.KnownTooOld(version, level))
        {
            java = level;
        }
        if (problem is null && java is null) return null;

        bool inUseIsCurrent = install?.Version is { } used && used >= WayfarerServer;
        bool offer = java is int asked && !inUseIsCurrent && JdtlsJavaSupport.KnownToImport(WayfarerServer, asked);
        string server = install?.Description ?? "The Java language server";
        string fix = offer ? $" Wayfarer's JDT LS {WayfarerServer} can import it." : java is null ? "" : " Lower the build's Java version, or use a newer JDT LS.";
        string reads = newest is int n ? $" reads Java up to {n}" : " can't read it";

        if (problem is null)
        {
            return new($"predicted:{java}:{install?.Home}", $"{server} can't import Java {java} builds",
                $"{name} asks for Java {java}, and {server}{reads}, so the editor would not see the build's libraries.{fix}",
                offer, java, null, install);
        }
        // The problem may be the last server's, left from before a switch to one that imports this Java.
        bool installImports = java is int wanted && install?.Version is { } now && JdtlsJavaSupport.KnownToImport(now, wanted);
        string explanation = java is null
            ? $"{problem.Summary} Wayfarer's own import of the build worked, so the cause is in the Java language server ({server})."
            : installImports
                ? $"The Java language server couldn't import this Java {java} build:{(newest is int last ? $" it read Java up to {last}." : " it couldn't read it.")} "
                    + $"{server} imports Java {java}: Retry Java Import to use it."
                : $"The Java language server couldn't import this Java {java} build: {server}{reads}. Wayfarer's own import of the build worked.{fix}";
        string cause = problem.Cause switch
        {
            ServerTooOldForJava => "too-old",
            LibrariesMissing => "libraries",
            _ => "log",
        };
        return new($"problem:{cause}:{java}:{problem.ModuleRoot}:{install?.Home}", $"The editor can't see {name}'s libraries", explanation,
            offer, java, problem, install) { RetryHelps = installImports };
    }

    /// <summary>A prompt for the person's own agent: what is known, where to look (the MCP tool, the log), and to explain
    /// before changing anything. Carries the facts itself, for an agent without Wayfarer's MCP server.</summary>
    public string AgentPrompt(string root, string? logPath)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        StringBuilder prompt = new();
        prompt.AppendLine($"Wayfarer's Java editor can't resolve the libraries of {name} ({root}). Wayfarer's own Gradle/Maven import of it works.");
        prompt.AppendLine();
        prompt.AppendLine("If you have Wayfarer's MCP tools, call java_import_status for the language server's import errors and the evidence. "
            + "Then explain the cause and the smallest fix. Don't change build files until I agree.");
        prompt.AppendLine();
        prompt.AppendLine("Known so far:");
        prompt.AppendLine($"- {Explanation}");
        if (Install is { } install)
            prompt.AppendLine($"- Language server: {install.Description} at {install.Home}"
                + (install.ToolingApi is { } api ? $" (bundled Gradle Tooling API {api})." : "."));
        if (Problem is { } problem && problem.Details != problem.Summary)
        {
            string first = string.Join('\n', problem.Details.Split('\n').Take(3)).Trim();
            prompt.AppendLine($"- Server log: {first}");
        }
        if (logPath is not null)
            prompt.AppendLine($"- Full server log: {logPath}");
        return prompt.ToString().TrimEnd();
    }
}
