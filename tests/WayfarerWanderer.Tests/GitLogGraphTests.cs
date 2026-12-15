using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.Tests;

/// <summary>The Git log across long-lived branches (after Passenger #3073): a line too long to follow is cut into arrows
/// that lead to its other end, a commit's refs stand in one label, and the author column goes before a subject is cut
/// short.</summary>
public sealed class GitLogGraphTests : IDisposable
{
    private const int Branches = 5;
    private const int Main = 40;
    private const int Commits = 1 + Main + (Branches * 3);
    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-gitlog-").FullName);

    public GitLogGraphTests()
    {
        Git(null, "init", "-q", "-b", "main");
        Git(MergedLate(), "fast-import", "--quiet");
        Git(null, "reset", "-q", "--hard");
        Git(null, "branch", "another-name");
        Git(null, "tag", "release");
    }

    public void Dispose()
    {
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    /// <summary>Five branches each merged long after its one commit take no lane between their ends: each line is an arrow
    /// under its merge and one over its parent, of one colour, and Go to the Line's Other End follows it both ways, refused
    /// where every line is drawn whole.</summary>
    [AvaloniaFact]
    public async Task ALineTooLongToFollowIsCutIntoArrowsThatLeadToItsOtherEnd()
    {
        EditorWindow window = await OpenAsync(1300);
        try
        {
            GitLogView log = window.GitWindow.Log;
            Assert.InRange(log.Rows.Max(r => r.Width), 1, 3);
            GraphRow merge = Row(log, "Merge side 1");
            GraphRow side = Row(log, "Side 1");
            GraphArrow down = log.Rows[IndexOf(log, merge) + 1].Arrows.Single(a => a.Down && a.To == side.Commit.Hash);
            GraphArrow up = log.Rows[IndexOf(log, side) - 1].Arrows.Single(a => !a.Down && a.To == merge.Commit.Hash);
            Assert.Equal(down.Colour, up.Colour);

            log.Select(merge.Commit);
            Assert.Equal([side.Commit.Hash], log.OtherEnds);
            Assert.Null(window.Actions.Registry.Run(AppActions.GitLogOtherEnd));
            await Until(() => log.Selected?.Hash == side.Commit.Hash);
            Assert.Equal(side.Commit.Hash, log.Selected?.Hash);
            Assert.Contains(merge.Commit.Hash, log.OtherEnds);

            log.Select(Row(log, "Main 20").Commit);
            Assert.Empty(log.OtherEnds);
            Assert.Equal(GitLogView.NoLineCutShort, window.Actions.Registry.Run(AppActions.GitLogOtherEnd));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Filtered, the log draws no arrow or line to a commit the filter hides.</summary>
    [AvaloniaFact]
    public async Task AFilteredLogLeadsToNoCommitItHides()
    {
        EditorWindow window = await OpenAsync(1300);
        try
        {
            GitLogView log = window.GitWindow.Log;
            log.FilterText = log.Rows[IndexOf(log, Row(log, "Merge side 1")) + 1].Commit.Hash;
            await Until(() => log.Rows.Count == 1);
            GraphRow alone = Assert.Single(log.Rows);
            Assert.Empty(alone.Arrows);
            Assert.Empty(alone.ParentLanes);
            Assert.Equal(1, alone.Width);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A commit's branches and tags are one label, the current branch's, and a count of the rest; the author column
    /// shows on every row or on none, and goes as the log narrows while the subjects stay readable.</summary>
    [AvaloniaFact]
    public async Task RefsShareOneLabelAndTheAuthorColumnGoesFirst()
    {
        EditorWindow window = await OpenAsync(1500);
        try
        {
            GitLogView log = window.GitWindow.Log;
            await Until(() => Texts(log).Contains("+2"));
            Assert.Contains("+2", Texts(log));
            Assert.Contains("main", Texts(log));
            Assert.DoesNotContain("another-name", Texts(log));
            Assert.Contains("Test Author", Texts(log));
            Save(window, "git-log-wide.png");

            window.Width = 760;
            await Until(() => !Texts(log).Contains("Test Author"));
            Assert.DoesNotContain("Test Author", Texts(log));
            Save(window, "git-log-narrow.png");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The words the log's rows show.</summary>
    private static List<string> Texts(GitLogView log) =>
        [.. log.GetVisualDescendants().OfType<ListBox>().First(l => l.ItemsSource is IReadOnlyList<GraphRow>).GetVisualDescendants()
            .OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Bounds.Width > 0).Select(t => t.Text ?? string.Empty)];

    private static void Save(EditorWindow window, string name)
    {
        if (Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            window.CaptureRenderedFrame()?.Save(Path.Combine(folder, name), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
    }

    private static GraphRow Row(GitLogView log, string subject) => log.Rows.Single(r => r.Commit.Subject == subject);

    private static int IndexOf(GitLogView log, GraphRow row) => log.Rows.ToList().IndexOf(row);

    private async Task<EditorWindow> OpenAsync(double width)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = width;
        window.Height = 900;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        await Until(() => window.Vcs.Repository is not null);
        window.ToolDock.Show(ToolWindowIds.Git);
        window.GitWindow.ShowLog();
        await window.GitWindow.Log.LoadAsync();
        window.UpdateLayout();
        Assert.Equal(Commits, window.GitWindow.Log.Rows.Count);
        return window;
    }

    private static async Task Until(Func<bool> done)
    {
        Stopwatch waited = Stopwatch.StartNew();
        while (!done() && waited.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>git fast-import's stream of main and five branches of one commit each, made first and merged last.</summary>
    private static string MergedLate()
    {
        StringBuilder stream = new();
        int time = 0;
        Commit("main", "First", from: 0, merge: 0);
        for (int branch = 1; branch <= Branches; branch++)
        {
            Commit($"side{branch}", $"Side {branch}", from: branch, merge: 0);
        }
        int tip = 1;
        for (int commit = 0; commit < Main; commit++)
        {
            tip = Commit("main", $"Main {commit}", tip, merge: 0);
        }
        for (int branch = 1; branch <= Branches; branch++)
        {
            tip = Commit("main", $"Merge side {branch}", tip, merge: 1 + branch);
            tip = Commit("main", $"After side {branch}", tip, merge: 0);
        }
        return stream.ToString();

        int Commit(string branch, string subject, int from, int merge)
        {
            time++;
            stream.Append(CultureInfo.InvariantCulture, $"commit refs/heads/{branch}\nmark :{time}\n");
            stream.Append(CultureInfo.InvariantCulture, $"committer Test Author <test@example.invalid> {1_700_000_000 + (time * 60)} +0000\n");
            stream.Append(CultureInfo.InvariantCulture, $"data {subject.Length}\n{subject}\n");
            stream.Append(from > 0 ? $"from :{from}\n" : string.Empty).Append(merge > 0 ? $"merge :{merge}\n" : string.Empty).Append('\n');
            return time;
        }
    }

    private void Git(string? input, params string[] args)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = root, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using Process git = Process.Start(start)!;
        git.StandardInput.Write(input ?? string.Empty);
        git.StandardInput.Close();
        git.StandardOutput.ReadToEnd();
        string error = git.StandardError.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, error);
    }
}
