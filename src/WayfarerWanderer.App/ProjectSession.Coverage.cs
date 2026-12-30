using Passenger.Core;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Coverage;

namespace WayfarerWanderer.App;

/// <summary>What the last run of tests with coverage ran of the project's code.</summary>
public sealed partial class ProjectSession
{
    /// <summary>Runs JaCoCo's report tool; a test gives its own.</summary>
    internal IChildProcessRunner CoverageReader { get; set; } = new ChildProcessRunner();

    /// <summary>The coverage shown: of the last run with it, until that is hidden or another takes its place.</summary>
    public CoverageReport? Coverage { get; private set; }

    /// <summary>Raised on the window's thread as <see cref="Coverage"/> changes.</summary>
    public event Action? CoverageChanged;

    public void HideCoverage() => ShowCoverage(null);

    internal void ShowCoverage(CoverageReport? report) => OnUi(() =>
    {
        if (!ReferenceEquals(Coverage, report))
        {
            Coverage = report;
            CoverageChanged?.Invoke();
        }
    });

    /// <summary>Reads what a run recorded and shows it, tests failed or not. What cannot be read is said in the Build window, and leaves
    /// the run's own results as they are.</summary>
    private async Task ReadCoverageAsync(JvmCoverage recorded, WorkspaceSnapshot snapshot, TestSelector selector, JvmModule? tested, CancellationToken cancel)
    {
        try
        {
            ShowCoverage(await Task.Run(() => recorded.ReadAsync(snapshot, tested, CoverageTitle(selector, tested), CoverageReader, cancel), cancel));
        }
        catch (Exception unread) when (unread is CoverageFailure or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ToolingJvmMissingException)
        {
            ShowCoverage(null);
            OnUi(() => BuildWindow.AppendError(unread.Message));
        }
    }

    private static string CoverageTitle(TestSelector selector, JvmModule? tested) => selector.Scope switch
    {
        TestSelectorScope.Method => $"{EditorWindow.TestSimpleName(selector.ClassName)}.{selector.MethodName}()",
        TestSelectorScope.Class => EditorWindow.TestSimpleName(selector.ClassName),
        TestSelectorScope.Package => selector.PackageName!,
        TestSelectorScope.Multi => $"{selector.Targets!.Count} tests",
        _ => tested?.Name ?? "All tests",
    };
}
