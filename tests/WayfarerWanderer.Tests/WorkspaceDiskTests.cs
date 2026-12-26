using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What is remembered of a disk to tell whether a language server would read anything else there now (<see cref="WorkspaceDisk"/>). That each kind of change is told is in
/// <c>LinkedJavaServerTests.Disk.cs</c>, with the server.</summary>
public sealed partial class WorkspaceDiskTests : IDisposable
{
    private readonly string root = TestFolders.Create("workspace-disk-");

    public void Dispose() => TestFolders.Delete(root);

    private static readonly JvmSourceSetKey Set = new(new(new(new JvmOwnerKey(JvmBuildSystem.Maven, "project", "pom.xml"), ":"), "pom.xml"), "main");

    /// <summary>A look at folders alone, as those of compiled classes.</summary>
    private WorkspaceDisk Look(int most = WorkspaceDisk.MostFiles, CancellationToken? cancel = null) =>
        WorkspaceDisk.Read([], new Dictionary<JvmSourceSetKey, string> { [Set] = root }, cancel ?? TestContext.Current.CancellationToken, most);

    private string Write(string path, string text = "")
    {
        string full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    [Fact]
    public void MoreFilesThanItLooksAtAreADoubt()
    {
        foreach (string name in new[] { "a", "b/c", "b/d/e" }) Write(name);
        // Three files, and three folders with the one looked at.
        WorkspaceDisk all = Look(6), fewer = Look(5);
        Assert.Equal((3, null), (all.Files, all.Doubt));
        Assert.True(all.IsSame(Look(6)));
        Assert.NotNull(fewer.Doubt);
        // One in doubt is the same as none, nor as itself.
        Assert.False(fewer.IsSame(fewer));
        Assert.False(fewer.IsSame(all) || all.IsSame(fewer) || all.IsSame(null));
    }

    [Fact]
    public void AFolderThatIsNotThereIsNoneAndOneThatCannotBeReadIsADoubt()
    {
        Write("in/a");
        WorkspaceDisk had = Look();
        using (new HiddenFromAll(Path.Combine(root, "in")))
        {
            WorkspaceDisk hidden = Look();
            Assert.NotNull(hidden.Doubt);
            Assert.DoesNotContain(root, hidden.Doubt, StringComparison.OrdinalIgnoreCase);
        }
        Assert.True(had.IsSame(Look()));
        Directory.Delete(root, recursive: true);
        WorkspaceDisk gone = Look();
        Assert.Null(gone.Doubt);
        Assert.True(gone.IsSame(Look()));
        Assert.False(gone.IsSame(had));
    }

    [Fact]
    public void AStoppedLookSaysNothing()
    {
        Write("a");
        using CancellationTokenSource stop = new();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => Look(cancel: stop.Token));
        Assert.Null(Look().Doubt);
    }

    /// <summary>Makes a link to a folder, or skips where the system allows none. A junction needs no right.</summary>
    internal static void LinkFolder(string link, string to, bool isJunction)
    {
        try
        {
            if (!isJunction) Directory.CreateSymbolicLink(link, to);
            else
            {
                using System.Diagnostics.Process made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, to]) { CreateNoWindow = true })!;
                made.WaitForExit();
                Assert.Equal(0, made.ExitCode);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Links cannot be made here: " + error.GetType().Name);
        }
    }

    /// <summary>What lies behind a link to a folder can change unseen, so nothing is left out; one that leads to its own parent is no endless walk.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALinkToAFolderIsADoubt(bool isJunction)
    {
        Assert.SkipUnless(!isJunction || OperatingSystem.IsWindows(), "Only Windows has junctions.");
        Write("one/a");
        string link = Path.Combine(root, "one", "link");
        WorkspaceDisk had = Look();
        Assert.Equal((1, null), (had.Files, had.Doubt));
        Assert.True(had.IsSame(Look()));
        LinkFolder(link, root, isJunction);
        WorkspaceDisk linked = Look();
        Assert.NotNull(linked.Doubt);
        Assert.DoesNotContain(root, linked.Doubt, StringComparison.OrdinalIgnoreCase);
        Assert.False(linked.IsSame(Look()));
        // Without it the folder is known again.
        Directory.Delete(link);
        Assert.True(had.IsSame(Look()));
    }

    /// <summary>A file that is a link is what it leads to: another once that is, wherever it lies, and the same while that stays.</summary>
    [Fact]
    public void ALinkToAFileIsWhatItLeadsTo()
    {
        string elsewhere = TestFolders.Create("workspace-disk-elsewhere-"), target = Path.Combine(elsewhere, "Real.kt");
        try
        {
            File.WriteAllText(target, "one");
            try { File.CreateSymbolicLink(Path.Combine(root, "Link.kt"), target); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Assert.Skip("Links cannot be made here: " + error.GetType().Name); }
            WorkspaceDisk had = Look();
            Assert.Equal((1, null), (had.Files, had.Doubt));
            Assert.True(had.IsSame(Look()));
            DateTime time = File.GetLastWriteTimeUtc(target);
            File.WriteAllText(target, "longer");
            File.SetLastWriteTimeUtc(target, time);
            WorkspaceDisk longer = Look();
            Assert.Null(longer.Doubt);
            Assert.False(had.IsSame(longer));
            File.SetLastWriteTimeUtc(target, time.AddSeconds(1));
            Assert.False(longer.IsSame(Look()));
        }
        finally { TestFolders.Delete(elsewhere); }
    }
}
