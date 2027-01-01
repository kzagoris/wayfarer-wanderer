using System.Diagnostics;
using System.Globalization;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The daemons of a Wayfarer that answers about a worktree, ended by what their folder lists.</summary>
[Collection(HelperWatchdogCollection.Name)]
public sealed class PrivateDaemonsTests : IDisposable
{
    private const int Owner = int.MaxValue;
    private readonly string root = TestFolders.Create("wayfarer-daemons-");
    private readonly Func<string> was = HelperFolders.Root;

    public PrivateDaemonsTests() => HelperFolders.Root = () => root;

    public void Dispose()
    {
        HelperFolders.Root = was;
        TestFolders.Delete(root);
    }

    /// <summary>A daemon that passes over being asked to end is killed, with what it started, in the group it leads.</summary>
    [Fact]
    public async Task ADaemonThatDoesNotEndAsAskedIsKilledWithItsGroup()
    {
        // setsid is not on macOS, and Windows has no groups.
        if (!OperatingSystem.IsLinux())
        {
            return;
        }
        using Process daemon = Process.Start(new ProcessStartInfo("setsid", ["sh", "-c", "trap '' TERM; sleep 600 & echo $!; wait"]) { RedirectStandardOutput = true })!;
        try
        {
            int started = int.Parse((await daemon.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken))!, CultureInfo.InvariantCulture);
            string version = Path.Combine(PrivateDaemons.FolderOf(Owner), "9.7.1");
            Directory.CreateDirectory(version);
            File.WriteAllText(Path.Combine(version, $"daemon-{daemon.Id}.out.log"), string.Empty);
            Assert.Equal([daemon.Id], PrivateDaemons.Listed(PrivateDaemons.FolderOf(Owner)));

            await PrivateDaemons.EndAsync(Owner);
            await Wait.UntilAsync(() => daemon.HasExited && !DotnetProcesses.Runs(started), "the daemon and what it started to end");
            Assert.False(Directory.Exists(HelperFolders.Of(Owner)));
        }
        finally
        {
            if (!daemon.HasExited)
            {
                daemon.Kill(entireProcessTree: true);
            }
        }
    }

    /// <summary>Nothing is made, or ended, where no Wayfarer keeps a folder, or where a link stands in its place.</summary>
    [Fact]
    public async Task AFolderThatIsNotTheUsersOwnIsLeftAlone()
    {
        string none = Path.Combine(root, "none");
        HelperFolders.Root = () => none;
        await PrivateDaemons.EndAsync(Owner);
        Assert.False(Path.Exists(none));
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        string elsewhere = Path.Combine(root, "elsewhere"), link = Path.Combine(root, "link");
        HelperFolders.Root = () => elsewhere;
        string kept = HelperFolders.Of(Owner);
        Directory.CreateDirectory(kept);
        Directory.CreateSymbolicLink(link, elsewhere);
        HelperFolders.Root = () => link;
        await PrivateDaemons.EndAsync(Owner);
        Assert.True(Directory.Exists(kept));
    }
}
