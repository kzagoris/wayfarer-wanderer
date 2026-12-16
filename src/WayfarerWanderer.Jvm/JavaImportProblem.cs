using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>What the Java language server could not take of the project, of one module or (with no
/// <paramref name="ModuleRoot"/>) of all of it, with its cause where Wayfarer can tell.</summary>
public sealed record JavaImportProblem(string? ModuleRoot, string Summary, string Details, JavaImportCause? Cause = null)
{
    /// <summary>The problem that bears on a file: its module's, else the whole project's.</summary>
    public static JavaImportProblem? For(WorkspaceSnapshot snapshot, IReadOnlyList<JavaImportProblem> problems, string path)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(problems);
        if (problems.Count == 0) return null;
        string? moduleRoot = snapshot.Modules.SelectMany(module => module.SourceRoots.Select(root => new { Module = module, Root = root }))
            .Where(item => PathNames.Within(path, item.Root.Path)).MaxBy(item => item.Root.Path.Length)?.Module.Root;
        moduleRoot ??= snapshot.Modules.Where(module => PathNames.Within(path, module.Root))
            .MaxBy(module => module.Root.Length)?.Root;
        return problems.FirstOrDefault(problem => problem.ModuleRoot is { } root && moduleRoot is not null && PathNames.Same(root, moduleRoot))
            ?? problems.FirstOrDefault(problem => problem.ModuleRoot is null);
    }
}

/// <summary>Why the server could not take it, where Wayfarer can tell.</summary>
public abstract record JavaImportCause;

/// <summary>The server's compiler knows Java up to <paramref name="ServerNewestJava"/> and the module is compiled as
/// <paramref name="Java"/>: its libraries are there, and its code is read as the older Java.</summary>
public sealed record ServerTooOldForJava(int Java, int ServerNewestJava) : JavaImportCause;

/// <summary>The Java server's problems across its restarts: those the last one left, shown while the next one starts, and
/// whether that one must start from a fresh workspace.</summary>
public sealed class JavaImportCarryOver
{
    /// <summary>What the last Java server left, shown while the next one starts.</summary>
    public IReadOnlyList<JavaImportProblem> Problems { get; private set; } = [];

    /// <summary>The cache folder a server starting now may use: none after one that could not take the project at all, or for
    /// a retry, whose workspace must not be the one that failed. A module's own problem says nothing of the workspace.</summary>
    public string? CacheRoot(string? workspaceCacheRoot, bool retry = false) =>
        retry || Problems.Any(problem => problem.ModuleRoot is null) ? null : workspaceCacheRoot;

    /// <summary>Keeps what a server that ended left.</summary>
    public void Take(IReadOnlyList<JavaImportProblem> left) => Problems = left;

    /// <summary>A server started: it says for itself what is wrong now.</summary>
    public void Clear() => Problems = [];
}
