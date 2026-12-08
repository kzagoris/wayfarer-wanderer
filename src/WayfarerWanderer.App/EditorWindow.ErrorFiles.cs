// From Passenger 018932bc src/Passenger.App/MainWindow.ErrorFiles.cs, MIT (notices/Passenger/LICENSE): a file's errors
// read from the language servers' diagnostics, which Problems lists; the build's and solution-wide analysis's cut.
using Passenger.Core;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The Explorer's marks of the files with errors and of the folders that hold them (<see cref="ErrorFiles"/>), as
/// Problems knows a file's errors: by the diagnostics the language servers published for it. Only the files that came to
/// have errors or no longer have them are asked again.</summary>
public partial class EditorWindow
{
    private readonly ErrorFiles errorFiles = new();

    /// <summary>The files with errors as last told to the Explorer.</summary>
    private HashSet<string> erroredFiles = new(PathNames.Comparer);

    /// <summary>The Explorer's files with errors and the folders over them, for tests.</summary>
    internal ErrorFiles ErrorFiles => errorFiles;

    private void AddErrorFiles() => Explorer.Tree.FollowErrors(errorFiles);

    /// <summary>The files the diagnostics now name errors in, taken in: those that came or ceased to have them asked again.</summary>
    private void FollowErrorFiles()
    {
        HashSet<string> now = new(workspaceDiagnostics.Where(pair => pair.Value.Any(d => d.Severity == JvmDiagnosticSeverity.Error)).Select(pair => pair.Key),
            PathNames.Comparer);
        HashSet<string> moved = new(now, PathNames.Comparer);
        moved.SymmetricExceptWith(erroredFiles);
        erroredFiles = now;
        errorFiles.Set(moved.Select(file => (file, now.Contains(file))));
    }
}
