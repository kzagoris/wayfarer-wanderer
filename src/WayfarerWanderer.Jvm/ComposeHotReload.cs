using System.Diagnostics;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// Compose Hot Reload (<c>org.jetbrains.compose.hot-reload</c>, bundled with Compose Multiplatform from 1.10 on) driven
/// as IntelliJ IDEA's "Run with Compose Hot Reload" drives it, in its explicit mode: the program is started by the
/// module's <c>hotRun</c> task (<c>hotRunJvm</c> in a Kotlin Multiplatform module) with the chosen main class, and each
/// save asks the module's <c>reload</c> task to compile what changed and swap it into the running program, its state
/// kept. Wayfarer runs <c>reload</c> itself rather than the task's <c>--auto</c>, so it knows when a reload ended and
/// whether it compiled.
/// </summary>
public static class ComposeHotReload
{
    /// <summary>The run task of a Kotlin/JVM module.</summary>
    public const string RunTask = "hotRun";

    /// <summary>The run task of a Kotlin Multiplatform module's JVM target.</summary>
    public const string MultiplatformRunTask = "hotRunJvm";

    /// <summary>The task that reloads the module's code in every program it runs.</summary>
    public const string ReloadTask = "reload";

    /// <summary>Whether a module draws with Compose: its runtime classpath (else its compile classpath) has Compose's
    /// runtime, as Compose Multiplatform's Gradle plugin puts it there.</summary>
    public static bool UsesCompose(JvmModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        IReadOnlyList<string> classpath = module.Classpath.Runtime.Count > 0 ? module.Classpath.Runtime : module.Classpath.Compile;
        return classpath.Any(IsComposeRuntime);
    }

    /// <summary>Whether a classpath entry is Compose's runtime jar (<c>runtime-desktop-1.12.1.jar</c> of
    /// <c>androidx.compose.runtime</c> or <c>org.jetbrains.compose.runtime</c>).</summary>
    public static bool IsComposeRuntime(string entry)
    {
        string file = Path.GetFileName(entry);
        if (!file.StartsWith("runtime-", StringComparison.Ordinal) || !file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        string normalized = entry.Replace('\\', '/');
        return normalized.Contains("/androidx.compose.runtime/", StringComparison.Ordinal)
            || normalized.Contains("/org.jetbrains.compose.runtime/", StringComparison.Ordinal)
            || normalized.Contains("/androidx/compose/runtime/", StringComparison.Ordinal)
            || normalized.Contains("/org/jetbrains/compose/runtime/", StringComparison.Ordinal);
    }

    /// <summary>The module's run task: <see cref="MultiplatformRunTask"/> where its sources are a multiplatform
    /// project's (a <c>jvmMain</c> or <c>desktopMain</c> folder), else <see cref="RunTask"/>.</summary>
    public static string RunTaskOf(JvmModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        bool multiplatform = module.SourceRoots.Any(root =>
            root.Path.Replace('\\', '/').Split('/').Any(part => part is "jvmMain" or "desktopMain" or "commonMain"));
        return multiplatform ? MultiplatformRunTask : RunTask;
    }

    /// <summary>The program started with Hot Reload: the wrapper's <c>:module:hotRun --mainClass=…</c> on the module's
    /// runtime JDK (or <paramref name="javaHome"/>), with the program's arguments as the task's <c>--args</c>.</summary>
    public static ProcessStartInfo RunCommand(WorkspaceSnapshot snapshot, JvmModule module, string mainClass,
        IReadOnlyList<string> arguments, string? javaHome = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(mainClass);
        ArgumentNullException.ThrowIfNull(arguments);
        List<string> taskArguments = ["--mainClass=" + mainClass];
        if (arguments.Count > 0)
        {
            taskArguments.Add("--args=" + string.Join(" ", arguments.Select(Quote)));
        }
        return Command(snapshot, module, RunTaskOf(module), taskArguments, javaHome);
    }

    /// <summary>The reload of what changed in the module's running programs: the wrapper's <c>:module:reload</c>.</summary>
    public static ProcessStartInfo ReloadCommand(WorkspaceSnapshot snapshot, JvmModule module, string? javaHome = null) =>
        Command(snapshot, module, ReloadTask, [], javaHome);

    private static ProcessStartInfo Command(WorkspaceSnapshot snapshot, JvmModule module, string task,
        IReadOnlyList<string> arguments, string? javaHome)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(module);
        ProcessStartInfo start = new GradleJvmBuildAdapter().Command(
            new JvmBuildRequest(snapshot.Root, JvmBuild.ModuleOnly(snapshot, module.Id), task, arguments));
        ProjectJdk.Apply(start, string.IsNullOrWhiteSpace(javaHome) ? ProjectJdk.WrapperHome(module) : javaHome);
        return start;
    }

    private static string Quote(string value) =>
        value.IndexOfAny([' ', '"']) >= 0 ? "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"" : value;
}
