using System.Text;

namespace WayfarerWanderer.Jvm;

/// <summary>What Wayfarer tells a person whose Java editor cannot read the project as its build does, made from what the
/// Java language server could not take (<see cref="JvmLanguageClient.JavaImportProblems"/>) and the JDT LS in use.</summary>
/// <param name="Key">Stays the same while the cause does, so a closed notice stays closed until something changes.</param>
/// <param name="OfferWayfarerServer">Whether Wayfarer's pinned JDT LS knows the build's Java where the one in use does not.</param>
public sealed record JavaImportAdvice(string Key, string Title, string Explanation, bool OfferWayfarerServer, int? Java,
    JavaImportProblem Problem, JdtlsInstall? Install)
{
    /// <summary>Whether trying again should help: the failure came from a server since replaced by one that knows the
    /// build's Java.</summary>
    public bool RetryHelps { get; init; }

    /// <summary>Whether nothing is known to be wrong: the server is only older than the one Wayfarer is made for.</summary>
    public bool OlderOnly { get; init; }

    /// <summary>The advice where the one JDT LS found on the machine is older than <see cref="WayfarerServer"/>: VS Code's, or
    /// Wayfarer's from before an update. Null for a newer one, and for one the person chose.</summary>
    public static JavaImportAdvice? Older(JdtlsInstall? install, JavaLanguageServerChoice choice)
    {
        if (choice != JavaLanguageServerChoice.Automatic || install is not { Source: JdtlsSource.VsCode or JdtlsSource.Wayfarer, Version: { } version }
            || version >= WayfarerServer) return null;
        string said = $"Java code intelligence runs on {install.Description}, the newest found here. This Wayfarer is made for JDT LS {WayfarerServer}: "
            + "an older one may report errors that the build does not have.";
        return new($"older:{install.Home}", "The Java language server is an older one", said, true, null, new JavaImportProblem(null, said, said), install) { OlderOnly = true };
    }

    /// <summary>The JDT LS Wayfarer downloads into its own folder.</summary>
    public static Version WayfarerServer { get; } = Version.Parse(LanguageServerCatalogue.JdtlsVersion);

    /// <summary>The newest Java <see cref="WayfarerServer"/>'s compiler knows, as it answers itself once it runs.</summary>
    public const int WayfarerServerJava = 27;

    /// <summary>The advice for a workspace, or null where nothing is wrong.</summary>
    public static JavaImportAdvice? For(WorkspaceSnapshot snapshot, IReadOnlyList<JavaImportProblem> problems, JdtlsInstall? install)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return For(snapshot.Root, problems, install);
    }

    /// <summary>The same for a folder, whichever builds are in it.</summary>
    public static JavaImportAdvice? For(string root, IReadOnlyList<JavaImportProblem> problems, JdtlsInstall? install)
    {
        JavaImportProblem? problem = problems.FirstOrDefault(p => p.ModuleRoot is null)
            ?? problems.FirstOrDefault(p => p.Cause is ServerTooOldForJava) ?? problems.FirstOrDefault();
        if (problem is null) return null;
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        string server = install?.Description ?? "the Java language server";
        string key = $":{problem.ModuleRoot}:{install?.Home}";
        if (problem.Cause is not ServerTooOldForJava tooOld)
        {
            return new((problem.ModuleRoot is null ? "workspace" : "module") + key,
                problem.ModuleRoot is null ? $"The editor can't see {name}'s libraries" : $"The editor may misread some of {name}",
                $"{problem.Summary} Wayfarer's own import of the build worked, so the cause is in the Java language server ({server}).",
                false, null, problem, install);
        }
        bool knows = tooOld.Java <= WayfarerServerJava;
        // The problem may be the last server's, left from before a switch to a newer one.
        bool replaced = knows && install?.Version is { } used && used >= WayfarerServer;
        string fix = replaced ? $" {install!.Description} knows Java {tooOld.Java}: Retry Java Import to use it."
            : knows ? $" Wayfarer's JDT LS {WayfarerServer} knows Java {tooOld.Java}."
            : " Lower the build's Java version, or use a newer JDT LS.";
        return new($"too-old:{tooOld.Java}" + key, $"The editor reads {name} as Java {tooOld.ServerNewestJava}",
            $"The build asks for Java {tooOld.Java}, and {(replaced ? "the last Java language server" : server)} knows Java up to {tooOld.ServerNewestJava}, "
                + $"so newer syntax is an error in the editor and not in the build.{fix}",
            knows && !replaced, tooOld.Java, problem, install) { RetryHelps = replaced };
    }

    /// <summary>A prompt for the person's own agent: what is known, where to look (the MCP tool, the log), and to explain
    /// before changing anything. Carries the facts itself, for an agent without Wayfarer's MCP server.</summary>
    public string AgentPrompt(string root, string? logPath)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        StringBuilder prompt = new();
        prompt.AppendLine($"Wayfarer's Java editor does not read {name} ({root}) as its build does. Wayfarer's own import of the build works.");
        prompt.AppendLine();
        prompt.AppendLine("If you have Wayfarer's MCP tools, call java_import_status for the language server's import errors and the evidence. "
            + "Then explain the cause and the smallest fix. Don't change build files until I agree.");
        prompt.AppendLine();
        prompt.AppendLine("Known so far:");
        prompt.AppendLine($"- {Explanation}");
        if (Install is { } install)
            prompt.AppendLine($"- Language server: {install.Description} at {install.Home}.");
        if (Problem.Details != Problem.Summary)
        {
            string first = string.Join('\n', Problem.Details.Split('\n').Take(3)).Trim();
            prompt.AppendLine($"- Details: {first}");
        }
        if (logPath is not null)
            prompt.AppendLine($"- Full server log: {logPath}");
        return prompt.ToString().TrimEnd();
    }
}
