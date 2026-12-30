// From Passenger v0.5.11 tests/Passenger.UnitTests/Vcs/GitPointersTests.cs, MIT (notices/Passenger/LICENSE).
using Passenger.Vcs;

namespace WayfarerWanderer.Tests;

/// <summary>What of a repository's own files leads git to another machine, told from their text: each way git reads a path on a share
/// out of its configuration, and none of what it takes for an address, a pattern or a path of this machine; and the files that name
/// one folder for another. A share's path is told alike on every system.</summary>
public sealed class GitPointersTests : IDisposable
{
    private readonly string folder = TestFolders.Create("git-pointers-");

    public void Dispose() => TestFolders.Delete(folder);

    [Fact]
    public void AConfigurationsValueOnAShareIsToldHoweverItIsWritten()
    {
        foreach ((string settings, string? key) in ((string, string?)[])
        [
            ("[core]\n\tattributesFile = //host/share/x\n", "attributesFile"), ("[core]\n\texcludesfile=\\\\\\\\host\\\\share\n", "excludesfile"), ("[core]\n\texcludesFile = \"//host/x\"\n", "excludesFile"),
            ("[core]\n\texcludesFile = /\"/\"host/x\n", "excludesFile"), ("[core]\n\texcludesFile = /\\\n/host/x\n", "excludesFile"), ("[core]\r\n\texcludesFile = \\\r\n//host/x\r\n", "excludesFile"),
            ("[core] excludesFile = //host/x\n", "excludesFile"), ("[core]\n\texcludesFile \t= \t/\\\\host/x\n", "excludesFile"), ("[core]\n\texcludesFile = :(optional)//host/x\n", "excludesFile"),
            ("[core]\n\texcludesFile = \\\\\\\\?\\\\UNC\\\\host\\\\x\n", "excludesFile"), ("[some \"new = one\"]\n\tthing = //host/x\n", "thing"), ("[core]\n\ta = url=//b\n\texcludesFile = //host/url = //x\n", "excludesFile"),
            ("[INCLUDE]\n\tpath = near\n", "include"), ("[includeIf \"onbranch:x\"]\n\tpath = near\n", "include"),
            ("[remote \"origin\"]\n\turl = //host/share/a.git\n\tpushurl = \\\\\\\\host\\\\a.git\n[url \"//host/\"]\n\tinsteadOf = //other/\n", null),
            ("[remote \"origin\"]\n\turl = https://host/a.git\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n[core]\n\texcludesFile = /home/a//b\n\thooksPath = .git//hooks\n\tbare = false\n", null),
            (string.Empty, null),
        ])
        {
            Assert.True(GitPointers.InSettings(settings) == key, $"{settings}: {GitPointers.InSettings(settings) ?? "nothing"}, where it is {key ?? "nothing"}");
        }
    }

    [Fact]
    public void AConfigurationOfNothingButSlashesIsReadAtOnce()
    {
        // Read again from each '=' to its line's end, a larger one would take hours.
        Assert.Null(GitPointers.InSettings("[a]\n\tb = " + string.Concat(Enumerable.Repeat("=/a", 50_000))));
    }

    [Fact]
    public void FilesThatNameOneFolderForAnotherAreFollowedOnThisMachineAndToldWhereTheyLeadAway()
    {
        string git = Repository("tree/.git"), far = "//host/share/x";
        Assert.Null(GitPointers.Away(Made("tree/a/b")));

        Assert.Equal(Written("tree/.git/objects/info/alternates", $"{far}\n"), GitPointers.Away(In("tree")));
        string other = Repository("other/.git");
        Written("tree/.git/objects/info/alternates", $"# a list\n{Path.Combine(other, "objects")}\n");
        Assert.Null(GitPointers.Away(In("tree")));
        Assert.Equal(Written("other/.git/objects/info/alternates", $"{far}\n"), GitPointers.Away(In("tree")));
        Written("other/.git/objects/info/alternates", "\n");
        Assert.Equal(Written("tree/.git/objects/info/alternates", "\"\\057\\057host\"\n"), GitPointers.Away(In("tree")));
        File.Delete(In("tree/.git/objects/info/alternates"));

        Assert.Equal(Written("tree/.git/worktrees/w/gitdir", $"{far}/.git\n"), GitPointers.Away(In("tree")));
        Written("tree/.git/worktrees/w/gitdir", "/nowhere/.git\n");
        Assert.Equal($"{Written("tree/.git/config.worktree", $"[core]\n\texcludesFile = {far}\n")}: excludesFile", GitPointers.Away(In("tree")));
        File.Delete(In("tree/.git/config.worktree"));

        Assert.Equal(Written("tree/.git/commondir", $"{far}\n"), GitPointers.Away(In("tree")));
        Written("tree/.git/commondir", other);
        Assert.Null(GitPointers.Away(In("tree")));
        Assert.Equal($"{Written("other/.git/config", "[include]\n\tpath = x\n")}: include", GitPointers.Away(In("tree")));
        File.Delete(In("tree/.git/commondir"));

        Made("linked");
        Assert.Equal(Written("linked/.git", $"gitdir: {far}\n"), GitPointers.Away(In("linked")));
        Written("linked/.git", $"gitdir: {git}\n");
        Assert.Null(GitPointers.Away(In("linked")));
        Written("linked/.git", $"gitdir: {other}\n");
        Assert.Equal($"{In("other/.git/config")}: include", GitPointers.Away(In("linked")));
    }

    [Fact]
    public void ARepositoryGitCantUseIsPassedOverForTheOneAboveItAndNoFurther()
    {
        Repository("top/.git");
        string settings = Written("top/.git/config", "[core]\n\texcludesFile = //host/x\n");
        string inner = Repository("top/inner/.git");
        Assert.Null(GitPointers.Away(In("top/inner")));
        Written("top/inner/.git/HEAD", "no branch");
        Assert.Equal($"{settings}: excludesFile", GitPointers.Away(In("top/inner")));
        Assert.True(Directory.Exists(inner));
    }

    [Fact]
    public void APathThatClimbsToAnAutomountRootOrALinkThereIsToldFromWhereItIsNamed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "no automount roots, and a link needs Developer Mode there");
        string git = Repository("tree/.git");
        // As many steps up as reach the root from that folder and no more, so from a deeper one they would not.
        string Up(string from) => string.Concat(Enumerable.Repeat("../", In(from).Split('/').Length - 1)) + "net/no-such-host/x";

        Assert.Equal(Written("tree/.git/objects/info/alternates", Up("tree/.git/objects") + "\n"), GitPointers.Away(In("tree")));
        File.Delete(In("tree/.git/objects/info/alternates"));
        Assert.Equal(Written("tree/.git/commondir", Up("tree/.git") + "\n"), GitPointers.Away(In("tree")));
        File.Delete(In("tree/.git/commondir"));
        Made("linked");
        Assert.Equal(Written("linked/.git", $"gitdir: {Up("linked")}\n"), GitPointers.Away(In("linked")));
        Assert.Null(GitPointers.Away(In("tree")));

        File.CreateSymbolicLink(In("hop"), "/net/no-such-host/x");
        Directory.CreateDirectory(Path.Combine(git, "info"));
        File.CreateSymbolicLink(Path.Combine(git, "info", "exclude"), "../../../hop");
        Assert.Equal(Path.Combine(git, "info", "exclude"), GitPointers.Away(In("tree")));
        File.Delete(Path.Combine(git, "info", "exclude"));
        File.CreateSymbolicLink(Path.Combine(git, "info", "exclude"), "nothing-there");
        Assert.Null(GitPointers.Away(In("tree")));
    }

    private string In(string path) => Path.GetFullPath(path, folder);

    private string Made(string path) => Directory.CreateDirectory(In(path)).FullName;

    private string Written(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(In(path))!);
        File.WriteAllText(In(path), text);
        return In(path);
    }

    private string Repository(string path)
    {
        Made(path + "/objects");
        Made(path + "/refs");
        Written(path + "/HEAD", "ref: refs/heads/main\n");
        Written(path + "/config", "[core]\n\tbare = false\n");
        return In(path);
    }
}
