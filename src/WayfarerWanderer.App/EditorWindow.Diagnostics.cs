using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Live language-server diagnostics: maps <c>textDocument/publishDiagnostics</c> onto the open editor's squiggles
/// and error stripe, the Problems tool window, and the status bar's inspection widget.</summary>
public sealed partial class EditorWindow
{
    private readonly Dictionary<string, IReadOnlyList<JvmDiagnostic>> workspaceDiagnostics = new(PathNames.Comparer);

    private void FollowDiagnostics(JvmLanguageClient client) =>
        client.DiagnosticsChanged += (path, list) => UiThread.Post(() => ApplyDiagnostics(path, list));

    /// <summary>Updates diagnostics for a single workspace file and refreshes editor markers, Problems, and the status bar.</summary>
    public void ApplyDiagnostics(string path, IReadOnlyList<JvmDiagnostic> list)
    {
        string canonical = PathNames.Canonical(path);
        if (list.Count == 0)
        {
            workspaceDiagnostics.Remove(canonical);
        }
        else
        {
            workspaceDiagnostics[canonical] = list;
        }
        if (documents.TryGetValue(canonical, out OpenDocument? open))
        {
            ApplyDiagnosticsToDocument(open, list);
        }
        RefreshProblemsViews();
    }

    private void ClearDiagnostics()
    {
        foreach (string path in workspaceDiagnostics.Keys.ToArray())
        {
            if (documents.TryGetValue(path, out OpenDocument? open) && AssistFor(open.Path) is null)
            {
                Decorated(open.Document)?.SetMarkers([]);
            }
        }
        workspaceDiagnostics.Clear();
        RefreshProblemsViews();
    }

    private void ApplyKnownDiagnostics(OpenDocument open)
    {
        if (AssistFor(open.Path) is not null)
        {
            return;
        }
        if (workspaceDiagnostics.TryGetValue(PathNames.Canonical(open.Path), out IReadOnlyList<JvmDiagnostic>? list))
        {
            ApplyDiagnosticsToDocument(open, list);
        }
    }

    private void ApplyDiagnosticsToDocument(OpenDocument open, IReadOnlyList<JvmDiagnostic> list)
    {
        if (Decorated(open.Document) is not { } decorations)
        {
            return;
        }
        TextSnapshot snapshot = open.Document.Snapshot;
        List<Marker> markers = new(list.Count);
        foreach (JvmDiagnostic item in list)
        {
            MarkerKind kind = item.Unnecessary ? MarkerKind.Unnecessary : item.Severity switch
            {
                JvmDiagnosticSeverity.Error => MarkerKind.Error,
                JvmDiagnosticSeverity.Warning => MarkerKind.Warning,
                _ => MarkerKind.Info,
            };
            TextRange range = RangeOf(snapshot, item);
            markers.Add(Marker.Coded(range, kind, item.Code, item.Message));
        }
        decorations.SetMarkers(markers);
    }

    private static TextRange RangeOf(TextSnapshot snapshot, JvmDiagnostic item)
    {
        if (snapshot.LineCount == 0 || snapshot.Length == 0)
        {
            return new TextRange(0, 0);
        }
        int startLine = Math.Clamp(item.StartLine, 0, snapshot.LineCount - 1);
        int startCol = Math.Clamp(item.StartColumn, 0, snapshot.GetLine(startLine).Length);
        int endLine = Math.Clamp(item.EndLine, startLine, snapshot.LineCount - 1);
        int endCol = Math.Clamp(item.EndColumn, 0, snapshot.GetLine(endLine).Length);
        int start = snapshot.GetOffset(new TextPosition(startLine, startCol));
        int end = snapshot.GetOffset(new TextPosition(endLine, endCol));
        if (end <= start && start < snapshot.Length)
        {
            end = start + 1;
        }
        return TextRange.FromBounds(start, Math.Max(start, end));
    }

    private void RefreshProblemsViews()
    {
        ProblemsTool.Update(workspaceDiagnostics.Values.SelectMany(d => d), Session?.Root);
        if (ToolDock.Windows.FirstOrDefault(w => w.Id == ToolWindowIds.Problems) is { } problemsWindow)
        {
            int count = ProblemsTool.Items.Count;
            problemsWindow.Title = count > 0 ? $"Problems {count}" : "Problems";
        }
        ShowProblemsWidget();
    }

    private void ShowProblemsWidget()
    {
        if (SourcePath is not { } path || Language(path) is null)
        {
            problemsButton.IsVisible = false;
            problemsText.Text = string.Empty;
            return;
        }
        IReadOnlyList<JvmDiagnostic> fileProblems = workspaceDiagnostics.GetValueOrDefault(PathNames.Canonical(path)) ?? [];
        int errors = fileProblems.Count(d => d.Severity == JvmDiagnosticSeverity.Error);
        int warnings = fileProblems.Count(d => d.Severity == JvmDiagnosticSeverity.Warning);
        problemsButton.IsVisible = true;
        problemsText.Text = errors == 0 && warnings == 0
            ? "✓"
            : string.Join("  ", new[] { errors > 0 ? $"{errors}E" : null, warnings > 0 ? $"{warnings}W" : null }.OfType<string>());
    }
}
