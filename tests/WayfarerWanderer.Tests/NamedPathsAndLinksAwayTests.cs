using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell.Database;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.Tests;

/// <summary>Covers Passenger v0.5.14 pre-trust remote share and symlink guards (GHSA-px7p-rq8p-5h57):
/// NamedPaths, LinksAway, TrustState.LinksTold, ProjectTrustDialog link warnings, DatabaseFiles containment,
/// and EditorWindow refusing/prompting on untrusted folders whose links lead to other computers.</summary>
public sealed class NamedPathsAndLinksAwayTests : IDisposable
{
    private readonly string root;
    private readonly string shop;
    private readonly string share;
    private readonly IDisposable asked;

    public NamedPathsAndLinksAwayTests()
    {
        root = PathNames.Canonical(TestFolders.Create("named-links-"));
        shop = Directory.CreateDirectory(Path.Combine(root, "shop")).FullName;
        share = Directory.CreateDirectory(Path.Combine(root, "share")).FullName;
        FoundPaths.StandInShare = share;
        asked = WorkspaceTrust.Ask(shop);
    }

    public void Dispose()
    {
        asked.Dispose();
        WorkspaceTrust.TakeBack(shop);
        FoundPaths.StandInShare = null;
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void NamedPathsAsksRemoteComputerOnlyAfterTrustAndLook()
    {
        string remoteFile = Path.Combine(share, "one", "data.sqlite");
        Directory.CreateDirectory(Path.GetDirectoryName(remoteFile)!);
        File.WriteAllText(remoteFile, "placeholder");

        Assert.False(NamedPaths.MayAsk(remoteFile, shop));
        Assert.True(NamedPaths.IsElsewhere(remoteFile, shop));
        Assert.False(NamedPaths.IsFile(remoteFile, shop));
        Assert.True(NamedPaths.IsUnasked(remoteFile));
        Assert.Equal(Path.GetFullPath(remoteFile), NamedPaths.Canonical(remoteFile, shop));
        Assert.False(NamedPaths.Look());

        WorkspaceTrust.Trust([shop]);
        Assert.True(NamedPaths.Look());
        Assert.False(NamedPaths.Look());
        Assert.True(NamedPaths.IsFile(remoteFile, shop));
        Assert.False(NamedPaths.IsElsewhere(remoteFile, shop));

        WorkspaceTrust.TakeBack(shop);
        Assert.False(NamedPaths.IsFile(remoteFile, shop));
        Assert.True(NamedPaths.IsElsewhere(remoteFile, shop));
    }

    [Fact]
    public void LinksAwayFindsRemoteSymlinkWithoutFollowingItAndHandlesCircularLinks()
    {
        string remoteDir = Directory.CreateDirectory(Path.Combine(share, "server-a", "drop")).FullName;
        string link = Path.Combine(shop, "remote-link");
        Directory.CreateSymbolicLink(link, remoteDir);

        string loopA = Path.Combine(shop, "loop-a");
        string loopB = Path.Combine(shop, "loop-b");
        File.CreateSymbolicLink(loopA, loopB);
        File.CreateSymbolicLink(loopB, loopA);

        Assert.True(LinksAway.Is(link));
        Assert.False(LinksAway.Is(loopA));

        IReadOnlyList<LinkAway> found = LinksAway.Under(shop, TestContext.Current.CancellationToken);
        LinkAway entry = Assert.Single(found);
        Assert.Equal(link, entry.Link);
        Assert.Equal("server-a", entry.Computer);
    }

    [Fact]
    public void LinksAwayFollowsNonUtf8LinuxSymlinkBytesEndToEnd()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }
        byte[] up = Raw(shop, "caf\u00E9");
        byte[] link = Raw(shop, "App.xml");
        try
        {
            Assert.Equal(0, symlink([.. ".."u8, 0], up));
            Assert.Equal(0, symlink([.. Encoding.Latin1.GetBytes("caf\u00E9/share/one/App.xml"), 0], link));

            IReadOnlyList<LinkAway> found = LinksAway.Under(shop, TestContext.Current.CancellationToken);
            LinkAway entry = Assert.Single(found);
            Assert.Equal(Path.Combine(shop, "App.xml"), entry.Link);
            Assert.Equal("one", entry.Computer);
        }
        finally
        {
            _ = unlink(link);
            _ = unlink(up);
        }

        static byte[] Raw(string folder, string name) => [.. Encoding.UTF8.GetBytes(folder + "/"), .. Encoding.Latin1.GetBytes(name), 0];

        [DllImport("libc")] static extern int symlink(byte[] target, byte[] path);
        [DllImport("libc")] static extern int unlink(byte[] path);
    }

    [Fact]
    public void TrustStateTracksAndForgetsLinksTold()
    {
        TrustState state = new TrustState().Telling(shop, ["server-a", "SERVER-A", "server-b"]).Clamped();
        Assert.True(state.Told(shop, "server-a"));
        Assert.True(state.Told(shop, "SERVER-B"));
        Assert.False(state.Told(shop, "server-c"));

        TrustState forgotten = state.Forgotten(shop);
        Assert.False(forgotten.Told(shop, "server-a"));
        Assert.False(forgotten.Told(shop, "server-b"));
    }

    [Fact]
    public void ProjectFolderOfAndDatabaseFilesSkipLinksAndPathsOnStandInShare()
    {
        string remoteFile = Path.Combine(share, "server-a", "db.sqlite");
        Directory.CreateDirectory(Path.GetDirectoryName(remoteFile)!);
        File.WriteAllText(remoteFile, "SQLite format 3\0padding");

        // ProjectFolderOf must not treat a build file path on an unaskable share as a local build file.
        string remoteBuildFile = Path.Combine(share, "server-a", "pom.xml");
        File.WriteAllText(remoteBuildFile, "<project/>");
        Assert.Equal(remoteBuildFile, EditorWindow.ProjectFolderOf(remoteBuildFile));

        // DatabaseFiles.In must never follow a symlink leading to another computer.
        string localLink = Path.Combine(shop, "linked.sqlite");
        File.CreateSymbolicLink(localLink, remoteFile);
        var (databases, _) = DatabaseFiles.In(shop, ["linked.sqlite"], new Dictionary<string, DatabaseKind>());
        Assert.Empty(databases);

        // SharedConnections.IsContained must refuse a symlink leading to another computer.
        DatabaseSource source = new("shared", DatabaseKind.Sqlite, shop)
        {
            ConnectionString = $"Data Source={localLink}",
        };
        Assert.False(SharedConnections.IsContained(source));
    }

    [AvaloniaFact]
    public async Task OpenWorkspacePromptsForLinksAwayAndRefusesAgents()
    {
        string serverA = Directory.CreateDirectory(Path.Combine(share, "server-a", "x")).FullName;
        string serverB = Directory.CreateDirectory(Path.Combine(share, "server-b", "y")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(shop, "to-a"), serverA);

        EditorWindow window = new(null) { Width = 1200, Height = 800 };
        try
        {
            List<ProjectTrustDialog> prompts = [];
            window.TrustPromptRunner = dialog =>
            {
                prompts.Add(dialog);
                return Task.FromResult(ProjectTrustDecision.Cancel);
            };

            // Cancel leaves the folder closed and does not record LinksTold.
            bool openedAfterCancel = await window.OpenWorkspaceInteractiveAsync(shop, TestContext.Current.CancellationToken);
            Assert.False(openedAfterCancel);
            Assert.Null(window.Session);
            ProjectTrustDialog first = Assert.Single(prompts);
            Assert.Single(first.Away);
            Assert.Null(first.ParentCheckBox);
            Assert.Contains("server-a", ProjectTrustDialog.FormatLinksAway(first.Away));

            // Re-opening still asks because Cancel did not accept LinksTold.
            window.TrustPromptRunner = dialog =>
            {
                prompts.Add(dialog);
                return Task.FromResult(ProjectTrustDecision.SafeMode);
            };
            bool openedInSafeMode = await window.OpenWorkspaceInteractiveAsync(shop, TestContext.Current.CancellationToken);
            Assert.True(openedInSafeMode);
            Assert.Equal(2, prompts.Count);

            // An agent opening an untrusted folder with a new computer link is refused.
            Directory.CreateSymbolicLink(Path.Combine(shop, "to-b"), serverB);
            AgentConnection agent = new(CancellationToken.None, attached: false);
            RefusedException refused = await Assert.ThrowsAsync<RefusedException>(() =>
                window.OpenForAgentAsync(shop, agent, TestContext.Current.CancellationToken));
            Assert.Contains("server-b", refused.Message);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void FormatLinksAwayEllipsisFollowsDistinctAddressesCount()
    {
        LinkAway[] repeated = Enumerable.Range(1, 5)
            .Select(i => new LinkAway(Path.Combine(shop, $"link-{i}"), @"\\server-a\share", "server-a"))
            .ToArray();
        string sameAddress = ProjectTrustDialog.FormatLinksAway(repeated);
        Assert.Contains("5 links", sameAddress);
        Assert.DoesNotContain("…", sameAddress);

        LinkAway[] manyDistinct = Enumerable.Range(1, 5)
            .Select(i => new LinkAway(Path.Combine(shop, $"link-{i}"), $@"\\server-{i}\share", $"server-{i}"))
            .ToArray();
        string truncated = ProjectTrustDialog.FormatLinksAway(manyDistinct);
        Assert.Contains("…", truncated);
    }

    [AvaloniaFact]
    public async Task HeadlessAndAgentOwnedWindowsRefuseUntrustedLinksAway()
    {
        string serverA = Directory.CreateDirectory(Path.Combine(share, "server-a", "x")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(shop, "to-a"), serverA);

        EditorWindow window = new(null) { Width = 1200, Height = 800, AgentsUnattended = true, IsAgentsOwn = true };
        try
        {
            await window.OpenHeadlessWorkspaceAsync(shop, TestContext.Current.CancellationToken);
            Assert.Null(window.Session);
            Assert.Contains("server-a", window.StatusText);

            RefusedException refused = await Assert.ThrowsAsync<RefusedException>(() =>
                window.OpenWorkspaceInteractiveAsync(shop, TestContext.Current.CancellationToken));
            Assert.Contains("server-a", refused.Message);
        }
        finally
        {
            window.Close();
        }
    }
}
