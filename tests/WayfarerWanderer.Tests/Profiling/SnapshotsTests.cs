using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>The recordings Wayfarer keeps for a project: it deletes those it made itself, and no other file.</summary>
public sealed class SnapshotsTests : IDisposable
{
    private readonly string state = TestFolders.Create("wayfarer-snapshots-");

    public void Dispose() => TestFolders.Delete(state);

    [Fact]
    public void TrimRemovesTheOldestItMadeAndNoFileAPersonPutThere()
    {
        string folder = Snapshots.OwnedFolder(state);
        string mine = Make(Path.Combine(folder, "mine.jfr"), -100);
        for (int i = 0; i < Snapshots.Kept + 2; i++)
        {
            string created = Make(Snapshots.NewRecording(state, $"run-{i:00}"), i);
            Snapshots.RegisterRecording(state, created);
        }

        Assert.Equal(["run-01", "run-00"], Snapshots.Trim(state).Select(file => file.Name));
        Assert.True(File.Exists(mine));
        Assert.Equal(Snapshots.Kept + 1, Snapshots.List(folder).Count);
        Assert.Empty(Snapshots.Trim(state));

        // A name given up is not Wayfarer's any more, so a person's file of it stays.
        string reused = Make(Path.Combine(folder, "run-00.jfr"), -200);
        string latest = Make(Snapshots.NewRecording(state, "run-99"), 99);
        Snapshots.RegisterRecording(state, latest);
        Assert.Equal("run-02", Assert.Single(Snapshots.Trim(state)).Name);
        Assert.True(File.Exists(reused));
    }

    [Fact]
    public void UnregisteredOrExternallyReplacedRecordingsAreNeverDeleted()
    {
        string folder = Snapshots.OwnedFolder(state);
        // A path reserved for a failed recording is never registered, so a later user file with that name stays.
        string failedPath = Snapshots.NewRecording(state, "failed");
        Make(failedPath, -300);

        // A completed recording that is later replaced externally loses its verified digest and is never deleted.
        string replaced = Make(Snapshots.NewRecording(state, "replaced"), -200);
        Snapshots.RegisterRecording(state, replaced);
        File.WriteAllBytes(replaced, [9, 8, 7, 6, 5, 4, 3, 2, 1]);
        File.SetLastWriteTimeUtc(replaced, new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc).AddMinutes(-200));

        for (int i = 0; i < Snapshots.Kept + 1; i++)
        {
            string created = Make(Snapshots.NewRecording(state, $"run-{i:00}"), i);
            Snapshots.RegisterRecording(state, created);
        }

        Assert.Equal(["run-00"], Snapshots.Trim(state).Select(file => file.Name));
        Assert.True(File.Exists(failedPath));
        Assert.True(File.Exists(replaced));
    }

    [Fact]
    public void AFolderOfAPersonsFilesIsNotTakenOver()
    {
        string folder = Path.Combine(state, "profiler", "recordings");
        Directory.CreateDirectory(folder);
        string mine = Make(Path.Combine(folder, "mine.jfr"), 0);

        Assert.Throws<ProfilerFailure>(() => Snapshots.OwnedFolder(state));
        Assert.Null(Snapshots.FindOwned(state));
        Assert.Empty(Snapshots.Trim(state));
        Assert.True(File.Exists(mine));
    }

    [Fact]
    public void AFolderNamedAsWayfarersIsNotWayfarers()
    {
        string folder = Path.Combine(state, "home", "profiler", "recordings");
        Directory.CreateDirectory(folder);
        for (int i = 0; i < Snapshots.Kept + 3; i++)
        {
            Make(Path.Combine(folder, $"mine-{i}.jfr"), i);
        }
        Assert.Empty(Snapshots.Trim(folder));
        Assert.Empty(Snapshots.Trim(Path.Combine(state, "home")));
        Assert.Equal(Snapshots.Kept + 3, Directory.GetFiles(folder).Length);
        Assert.Null(Snapshots.FindOwned(Path.Combine(state, "nowhere")));
        Assert.False(Directory.Exists(Path.Combine(state, "nowhere")));
    }

    [Theory]
    [InlineData("profiler")]
    [InlineData("profiler/recordings")]
    public void ALinkedFolderIsRefused(string linked)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs a right on Windows.");
        string root = Path.Combine(state, "project");
        string elsewhere = Path.Combine(state, "elsewhere");
        // The place linked to is one Wayfarer made, for another project.
        string theirs = Snapshots.NewRecording(elsewhere, "theirs");
        Make(theirs, 0);
        Snapshots.RegisterRecording(elsewhere, theirs);
        string link = Path.Combine(root, linked);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        Directory.CreateSymbolicLink(link, Path.Combine(elsewhere, linked));

        Assert.Throws<ProfilerFailure>(() => Snapshots.OwnedFolder(root));
        Assert.Null(Snapshots.FindOwned(root));
        Assert.Empty(Snapshots.Trim(root));
        Assert.True(File.Exists(theirs));
    }

    [Fact]
    public void ARecordingPutInAsALinkIsNotDeleted()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs a right on Windows.");
        string outside = Make(Path.Combine(state, "outside.jfr"), -500);
        string linked = Snapshots.NewRecording(state, "linked");
        File.CreateSymbolicLink(linked, outside);
        Assert.Throws<ProfilerFailure>(() => Snapshots.RegisterRecording(state, linked));
        for (int i = 0; i < Snapshots.Kept; i++)
        {
            string created = Make(Snapshots.NewRecording(state, $"run-{i:00}"), i);
            Snapshots.RegisterRecording(state, created);
        }
        Assert.Empty(Snapshots.Trim(state));
        Assert.True(File.Exists(outside));
    }

    [Theory]
    [InlineData("../out")]
    [InlineData("a/b")]
    [InlineData("..")]
    [InlineData("a\nb")]
    public void ARecordingsNameStaysInItsFolder(string name) => Assert.Throws<ArgumentException>(() => Snapshots.NewRecording(state, name));

    [Fact]
    public void ANameAFileHasIsNotGivenToARecording()
    {
        Make(Path.Combine(Snapshots.OwnedFolder(state), "mine.jfr"), 0);
        Assert.Throws<ProfilerFailure>(() => Snapshots.NewRecording(state, "mine"));
    }

    private static string Make(string path, int minutes)
    {
        File.WriteAllBytes(path, new byte[8]);
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc).AddMinutes(minutes));
        return path;
    }
}
