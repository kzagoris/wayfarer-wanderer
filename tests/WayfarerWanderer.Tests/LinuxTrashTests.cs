using System.Globalization;
using System.Runtime.Versioning;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.App.Shell.History;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.Tests;

/// <summary>Linux's Trash as its file managers keep it, each drive its own, as Delete, Undo and Redo reach it: an item goes
/// to its own drive's and comes back as it was, and one whose drive takes none is carried to the home Trash whole
/// (upstream #3120). The other drive is <see cref="OtherDrive"/>; the home Trash is a folder of the test's own, never
/// the person's. The names, records and passing-over are pure and asked on every system; the moves are on Linux
/// against /dev/shm and skipped elsewhere.</summary>
[SupportedOSPlatform("linux")]
[Collection(TrashCollection.Name)]
public sealed class LinuxTrashTests
{
    [Fact]
    public void OwnTrashNameSharedTrashAndKeptNamesAreWrittenAsTheSpecificationWritesThem()
    {
        Assert.Equal(".Trash", FreedesktopTrash.SharedTrash);
        Assert.Equal(".Trash-1000", FreedesktopTrash.OwnName(1000));
        Assert.Equal(".Trash-0", FreedesktopTrash.OwnName(0));
        Assert.Equal("note.txt", FreedesktopTrash.KeptName("note.txt", 1));
        Assert.Equal("note.txt.2", FreedesktopTrash.KeptName("note.txt", 2));
        Assert.Equal("Räume und Bücher.12", FreedesktopTrash.KeptName("Räume und Bücher", 12));
    }

    [Fact]
    public void TopOfAMountIsTheDeepestMountOverAFolder()
    {
        string[] mounts = ["/", "/dev/shm", "/mnt/data", "/mnt/data/sub"];
        Assert.Equal("/dev/shm", FreedesktopTrash.TopOf("/dev/shm", mounts));
        Assert.Equal("/dev/shm", FreedesktopTrash.TopOf("/dev/shm/project/src", mounts));
        Assert.Equal("/", FreedesktopTrash.TopOf("/dev/shm2/project", mounts));
        Assert.Equal("/mnt/data/sub", FreedesktopTrash.TopOf("/mnt/data/sub/work", mounts));
        Assert.Equal("/mnt/data", FreedesktopTrash.TopOf("/mnt/data/work", mounts));
        Assert.Equal("/", FreedesktopTrash.TopOf("/mnt/database/work", mounts));
        Assert.Equal("/", FreedesktopTrash.TopOf("/home/person/project", mounts));
        Assert.Equal("/", FreedesktopTrash.TopOf("/", mounts));
    }

    [Fact]
    public void OnlyTheTrashNamesAtAMountsTopAreADrivesTrash()
    {
        string[] mounts = ["/", "/dev/shm", "/mnt/data"];
        const string own = ".Trash-1000";
        Assert.True(FreedesktopTrash.IsDriveTrash("/dev/shm/.Trash-1000", own, mounts.Contains));
        Assert.True(FreedesktopTrash.IsDriveTrash("/dev/shm/.Trash", own, mounts.Contains));
        Assert.True(FreedesktopTrash.IsDriveTrash("/dev/shm/.Trash-1000/", own, mounts.Contains));
        Assert.True(FreedesktopTrash.IsDriveTrash("/mnt/data/.Trash-1000", own, mounts.Contains));
        Assert.True(FreedesktopTrash.IsDriveTrash("/.Trash-1000", own, mounts.Contains));
        Assert.True(FreedesktopTrash.IsDriveTrash("/.Trash", own, mounts.Contains));

        // Deeper in a project, a person's own name for a folder, another user's Trash and a longer name still show.
        Assert.False(FreedesktopTrash.IsDriveTrash("/dev/shm/project/.Trash-1000", own, mounts.Contains));
        Assert.False(FreedesktopTrash.IsDriveTrash("/dev/shm/project/inner/.Trash", own, mounts.Contains));
        Assert.False(FreedesktopTrash.IsDriveTrash("/dev/shm/.Trash-notes", own, mounts.Contains));
        Assert.False(FreedesktopTrash.IsDriveTrash("/dev/shm/.Trash-1001", own, mounts.Contains));
        Assert.False(FreedesktopTrash.IsDriveTrash("/dev/shm/.Trash-1000x", own, mounts.Contains));
        Assert.False(FreedesktopTrash.IsDriveTrash("/dev/shm/.trash-1000", own, mounts.Contains));
        Assert.False(FreedesktopTrash.IsDriveTrash("/dev/shm2/.Trash-1000", own, mounts.Contains));
        Assert.False(FreedesktopTrash.IsDriveTrash("/dev/shm", own, mounts.Contains));
        Assert.False(FreedesktopTrash.IsDriveTrash("/dev/shm/.Trash-1000/files", own, mounts.Contains));
        Assert.False(FreedesktopTrash.IsDriveTrash("/other/.Trash-1000", own, mounts.Contains));
    }

    [Fact]
    public void WhatLiesInADrivesTrashAtAMountsTopIsInItAndWhatLiesDeeperIsNot()
    {
        string[] mounts = ["/", "/dev/shm", "/mnt/data"];
        const string own = ".Trash-1000";
        Assert.True(FreedesktopTrash.InDriveTrash("/dev/shm/.Trash-1000", own, mounts.Contains));
        Assert.True(FreedesktopTrash.InDriveTrash("/dev/shm/.Trash-1000/files/note.txt", own, mounts.Contains));
        Assert.True(FreedesktopTrash.InDriveTrash("/dev/shm/.Trash/1000/info/note.txt.trashinfo", own, mounts.Contains));
        Assert.True(FreedesktopTrash.InDriveTrash("/mnt/data/.Trash-1000/files/Räume", own, mounts.Contains));
        Assert.True(FreedesktopTrash.InDriveTrash("/.Trash-1000/files/note.txt", own, mounts.Contains));

        Assert.False(FreedesktopTrash.InDriveTrash("/dev/shm/project/.Trash-1000/deep.txt", own, mounts.Contains));
        Assert.False(FreedesktopTrash.InDriveTrash("/dev/shm/.Trash-notes/notes.txt", own, mounts.Contains));
        Assert.False(FreedesktopTrash.InDriveTrash("/dev/shm/.Trash-1001/files/note.txt", own, mounts.Contains));
        Assert.False(FreedesktopTrash.InDriveTrash("/dev/shm/project/note.txt", own, mounts.Contains));
        Assert.False(FreedesktopTrash.InDriveTrash("/dev/shm", own, mounts.Contains));
        Assert.False(FreedesktopTrash.InDriveTrash("/dev/shm2/.Trash-1000/files/note.txt", own, mounts.Contains));
    }

    [Fact]
    public void AnAdministratorsTrashIsTakenOnlyAsRootsOrThePersonsFolderNoLinkWithItsStickyBit()
    {
        const UnixFileMode Everyones = (UnixFileMode)0x1FF;
        const UnixFileMode Sticky = Everyones | UnixFileMode.StickyBit;
        Assert.True(FreedesktopTrash.SharedTaken(isLink: false, Sticky, owner: 0, person: 1000));
        Assert.True(FreedesktopTrash.SharedTaken(isLink: false, Sticky, owner: 1000, person: 1000));
        Assert.False(FreedesktopTrash.SharedTaken(isLink: false, Sticky, owner: 1001, person: 1000));
        Assert.False(FreedesktopTrash.SharedTaken(isLink: false, Sticky, owner: 1001, person: 0));
        Assert.False(FreedesktopTrash.SharedTaken(isLink: false, Sticky, owner: null, person: 1000));
        Assert.False(FreedesktopTrash.SharedTaken(isLink: true, Sticky, owner: 0, person: 1000));
        Assert.False(FreedesktopTrash.SharedTaken(isLink: false, Everyones, owner: 0, person: 1000));
        Assert.False(FreedesktopTrash.SharedTaken(isLink: false, Everyones, owner: 1000, person: 1000));
    }

    [Fact]
    public void ARecordSaysWhereAnItemWasWithEachNameEscapedAndWhenItWent()
    {
        DateTime when = new(2026, 12, 15, 13, 14, 15);
        Assert.Equal("[Trash Info]\nPath=wayfarer-files/R%C3%A4ume%20und%20B%C3%BCcher\nDeletionDate=2026-12-15T13:14:15\n",
            FreedesktopTrash.RecordText("wayfarer-files/Räume und Bücher", when));
        Assert.Equal("[Trash Info]\nPath=/home/person/St%C3%BCck%2050%25.txt\nDeletionDate=2026-12-15T13:14:15\n",
            FreedesktopTrash.RecordText("/home/person/Stück 50%.txt", when));
        Assert.Equal("[Trash Info]\nPath=plain.txt\nDeletionDate=2026-01-02T03:04:05\n",
            FreedesktopTrash.RecordText("plain.txt", new DateTime(2026, 1, 2, 3, 4, 5)));
    }

    [Fact]
    public void OnlyAFolderOfATrashsNameHasTheMountsReadForIt()
    {
        List<string> asked = [];
        bool Top(string folder)
        {
            asked.Add(folder);
            return false;
        }
        Assert.False(FreedesktopTrash.IsDriveTrash("/mnt/data/project/src", ".Trash-1000", Top));
        Assert.False(FreedesktopTrash.InDriveTrash("/mnt/data/project/src/main/java/demo/Main.java", ".Trash-1000", Top));
        Assert.Empty(asked);
        Assert.False(FreedesktopTrash.InDriveTrash("/mnt/data/project/.Trash-1000/files/note.txt", ".Trash-1000", Top));
        Assert.Equal(["/mnt/data/project"], asked);
    }

    [Fact]
    public void NoDriveTrashIsPassedOverOffLinux()
    {
        if (OperatingSystem.IsLinux())
        {
            return;
        }
        Assert.Null(FreedesktopTrash.OwnTrash);
        Assert.False(FreedesktopTrash.IsDriveTrash("/dev/shm/.Trash-1000"));
        Assert.False(FreedesktopTrash.InDriveTrash("/dev/shm/.Trash-1000/files/note.txt"));
    }

    [Fact]
    public void AFolderAndAFileOnAnotherDriveGoToItsOwnTrashByARecordAnyFileManagerReadsAndComeBackAsTheyWere()
    {
        using Drive drive = new();
        string books = Books(drive.Folder);
        string note = Path.Combine(drive.Folder, "Stück 50%.txt");
        File.WriteAllText(note, "half\n");
        List<string> before = Listed(drive.Folder);

        Trashed first = Gone(books);
        Trashed noted = Gone(note);
        Assert.Empty(Directory.EnumerateFileSystemEntries(drive.Folder));
        string below = Path.GetFileName(drive.Folder);
        Assert.True(first.At == Path.Combine(OtherDrive.Trash, "files", Path.GetFileName(books))
                && first.Record == Path.Combine(OtherDrive.Trash, "info", Path.GetFileName(books) + ".trashinfo"),
            $"The folder went to {first.At}, its record to {first.Record}, not to its own drive's Trash");
        Assert.Matches($"^\\[Trash Info\\]\nPath={below}/R%C3%A4ume%20und%20B%C3%BCcher\nDeletionDate={Moment}\n$", File.ReadAllText(first.Record!));
        Assert.Contains($"\nPath={below}/St%C3%BCck%2050%25.txt\n", File.ReadAllText(noted.Record!), StringComparison.Ordinal);

        // Another of the same name takes a name of its own there, and each comes back as itself.
        Directory.CreateDirectory(books);
        File.WriteAllText(Path.Combine(books, "second.txt"), "second\n");
        Trashed second = Gone(books);
        Assert.True(second.At != first.At && Trash.Holds(first) && Trash.Holds(second), $"Two folders of one name went to {first.At} and {second.At}");
        Assert.Equal(Path.GetFileName(books) + ".2", Path.GetFileName(second.At));
        Back(second);
        Assert.Equal(["second.txt"], Directory.EnumerateFileSystemEntries(books).Select(Path.GetFileName));
        Directory.Delete(books, recursive: true);
        Back(first);
        Back(noted);
        Assert.Equal(before, Listed(drive.Folder));
        Assert.False(Path.Exists(drive.Home), "An item whose own drive has a Trash touched the home one");
    }

    [Fact]
    public void AnAdministratorsTrashIsTakenOnlyWithItsStickyBitNoLinkAndNotAnotherUsers()
    {
        using Drive drive = new();
        string shared = Path.Combine(OtherDrive.Top, ".Trash");
        Assert.SkipWhen(Path.Exists(shared) || new FileInfo(shared).LinkTarget is not null, $"{shared} is there already, an administrator's");
        const UnixFileMode Everyones = (UnixFileMode)0x1FF;
        string note = Path.Combine(drive.Folder, "note.txt");
        try
        {
            Directory.CreateDirectory(shared);
            File.SetUnixFileMode(shared, Everyones | UnixFileMode.StickyBit);
            string own = Path.Combine(shared, Libc.EffectiveUserId().ToString(CultureInfo.InvariantCulture));
            WentTo(own, "an administrator's .Trash with its sticky bit");
            using (FoldersUp.HeldByAnother(shared))
            {
                WentTo(OtherDrive.Trash, "another user's .Trash, its sticky bit set, who could put a folder of theirs in place of the person's");
            }
            File.SetUnixFileMode(shared, Everyones);
            WentTo(OtherDrive.Trash, "a .Trash with no sticky bit, where another user could delete or put back what is the person's");
            Directory.Delete(shared, recursive: true);
            Directory.CreateSymbolicLink(shared, drive.Folder);
            WentTo(OtherDrive.Trash, "a .Trash that is a link, which leads where its maker chose");
        }
        finally
        {
            TestFolders.Delete(shared);
        }

        void WentTo(string trash, string beside)
        {
            File.WriteAllText(note, "note\n");
            Trashed went = Gone(note);
            Assert.True(PathNames.IsUnder(went.At, trash), $"Beside {beside}, a file went to {went.At}, not under {trash}");
            Back(went);
        }
    }

    [Fact]
    public void AnItemWhoseDriveTakesNoTrashIsCarriedToTheHomeOneAndBackWhole()
    {
        using Drive drive = new();
        string books = Books(drive.Folder);
        string run = Path.Combine(drive.Folder, "run.sh");
        File.WriteAllText(run, "#!/bin/sh\n");
        File.SetUnixFileMode(run, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string link = Path.Combine(drive.Folder, "books");
        Directory.CreateSymbolicLink(link, Path.GetFileName(books));
        List<string> before = Listed(drive.Folder);
        Directory.CreateDirectory(OtherDrive.Trash);
        using IDisposable another = FoldersUp.HeldByAnother(OtherDrive.Trash);

        Trashed[] went = [Gone(link), Gone(books), Gone(run)];
        Assert.True(went.All(w => PathNames.IsUnder(w.At, Path.Combine(drive.Home, "files"))),
            $"With the drive's Trash another user's, items went to {string.Join(", ", went.Select(w => w.At))}, not the home Trash");
        Assert.Empty(Directory.EnumerateFileSystemEntries(drive.Folder));
        Assert.Contains($"\nPath={drive.Folder}/run.sh\n", File.ReadAllText(went[2].Record!), StringComparison.Ordinal);
        foreach (Trashed item in went)
        {
            Back(item);
        }
        Assert.Equal(before, Listed(drive.Folder));
    }

    [Fact]
    public void AnItemNoTrashTakesStaysWhereItWasAsItWas()
    {
        using Drive drive = new();
        Assert.SkipWhen(Libc.EffectiveUserId() == 0, "Root may write in every folder, so none can refuse it");
        string books = Books(drive.Folder);
        string note = Path.Combine(drive.Folder, "note.txt");
        File.WriteAllText(note, "note\n");
        List<string> before = Listed(drive.Folder);
        Directory.CreateDirectory(OtherDrive.Trash);
        using IDisposable another = FoldersUp.HeldByAnother(OtherDrive.Trash);
        string files = Directory.CreateDirectory(Path.Combine(drive.Home, "files")).FullName;
        File.SetUnixFileMode(files, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            foreach (string item in (string[])[books, note])
            {
                Exception refused = Assert.ThrowsAny<Exception>(() => Trash.Move(item));
                Assert.True(refused is IOException or UnauthorizedAccessException, $"The refusal was not one the window says: {refused}");
            }
        }
        finally
        {
            File.SetUnixFileMode(files, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Assert.Equal(before, Listed(drive.Folder));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(drive.Home, "info")));
    }

    [AvaloniaFact]
    public async Task OnLinuxADrivesTrashAtItsTopIsPassedOverByTheIndexTheExplorerAndTheHistory()
    {
        using Drive drive = new();
        string own = FreedesktopTrash.OwnTrash ?? throw new InvalidOperationException("Linux keeps its own Trash name");
        string atTop = Path.Combine(OtherDrive.Top, own);
        bool madeTrash = !Path.Exists(atTop);
        string inTrash = Path.Combine(atTop, $"wayfarer-{Guid.NewGuid():N}.txt");
        string link = Path.Combine(OtherDrive.Top, $"wayfarer-link-{Guid.NewGuid():N}");
        string state = TestFolders.Create("wayfarer-trash-state-");
        LocalHistory? history = null;
        try
        {
            if (madeTrash)
            {
                Directory.CreateDirectory(atTop);
            }
            File.WriteAllText(inTrash, "gone\n");
            File.WriteAllText(Path.Combine(drive.Folder, "keep.txt"), "keep\n");
            Directory.CreateDirectory(Path.Combine(drive.Folder, own));
            File.WriteAllText(Path.Combine(drive.Folder, own, "deep.txt"), "deep\n");
            Directory.CreateDirectory(Path.Combine(drive.Folder, ".Trash-notes"));
            File.WriteAllText(Path.Combine(drive.Folder, ".Trash-notes", "notes.txt"), "notes\n");
            Directory.CreateSymbolicLink(link, OtherDrive.Top);

            // The Explorer at the drive's top lists no Trash; in a project on the drive, both folders still show.
            ExplorerTree atTopTree = new();
            atTopTree.Load(OtherDrive.Top, null);
            Assert.DoesNotContain(atTopTree.Rows, r => r.Name == own || r.Name == FreedesktopTrash.SharedTrash);
            ExplorerTree projectTree = new();
            projectTree.Load(drive.Folder, null);
            Assert.Contains(projectTree.Rows, r => r.Name == own);
            Assert.Contains(projectTree.Rows, r => r.Name == ".Trash-notes");

            // The file index at the top, and through a link that stands for the top, holds no file of the Trash;
            // in a project the deeper folders' files are indexed.
            foreach (string root in (string[])[OtherDrive.Top, link])
            {
                FileIndex index = FileIndex.Of(root);
                Assert.DoesNotContain(index.Files, f => f.StartsWith(own + "/", StringComparison.Ordinal)
                    || f.StartsWith(FreedesktopTrash.SharedTrash + "/", StringComparison.Ordinal));
                Assert.Contains(Path.Combine(Path.GetFileName(drive.Folder), "keep.txt"), index.Files);
            }
            Assert.DoesNotContain(ExplorerView.Index(OtherDrive.Top, _ => false), f => f.StartsWith(own + "/", StringComparison.Ordinal));
            Assert.Contains(Path.Combine(own, "deep.txt"), ExplorerView.Index(drive.Folder, _ => false));
            FileIndex project = FileIndex.Of(drive.Folder);
            Assert.Contains(Path.Combine(own, "deep.txt"), project.Files);
            Assert.Contains(Path.Combine(".Trash-notes", "notes.txt"), project.Files);
            Assert.True(FreedesktopTrash.IsDriveTrash(Path.Combine(link, own)), "A link to a mount's top names its Trash there");
            Assert.True(FreedesktopTrash.InDriveTrash(Path.Combine(link, own, "files", "note.txt")),
                "A link to a mount's top names what lies in its Trash");

            history = LocalHistory.Open(OtherDrive.Top, state, new HistoryKeeping());
            Assert.False(history.Keeps(Path.Combine(atTop, "files", "note.txt")), "The history keeps a file of the drive's Trash");
            Assert.False(history.Keeps(Path.Combine(OtherDrive.Top, FreedesktopTrash.SharedTrash, "1000", "note.txt")));
            Assert.True(history.Keeps(Path.Combine(OtherDrive.Top, ".Trash-notes", "notes.txt")), "The history passes over .Trash-notes at a top");
            Assert.True(history.Keeps(Path.Combine(drive.Folder, own, "deep.txt")), "The history passes over a deeper .Trash-1000 in a project");
        }
        finally
        {
            if (history is not null)
            {
                history.Release();
                await Wait.UntilAsync(() => !history.IsRecording);
            }
            TestFolders.Delete(state);
            File.Delete(inTrash);
            if (new FileInfo(link).LinkTarget is not null)
            {
                File.Delete(link);
            }
            if (madeTrash && Directory.Exists(atTop) && !Directory.EnumerateFileSystemEntries(atTop).Any())
            {
                Directory.Delete(atTop);
            }
        }
    }

    /// <summary>A folder of a name with spaces and letters beyond ASCII, holding a private folder, an empty one, a hidden file
    /// and links to a file, a folder and nothing.</summary>
    private static string Books(string inFolder)
    {
        string books = Path.Combine(inFolder, "Räume und Bücher");
        Directory.CreateDirectory(Path.Combine(books, "leer"));
        Directory.CreateDirectory(Path.Combine(books, "private"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(Path.Combine(books, "private", "Größe.txt"), "42\n");
        File.WriteAllText(Path.Combine(books, ".hidden"), "hidden\n");
        File.CreateSymbolicLink(Path.Combine(books, "size"), "private/Größe.txt");
        Directory.CreateSymbolicLink(Path.Combine(books, "empty"), "leer");
        File.CreateSymbolicLink(Path.Combine(books, "nothing"), "not there");
        Directory.SetLastWriteTimeUtc(Path.Combine(books, "leer"), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        return books;
    }

    private static Trashed Gone(string path)
    {
        Trashed went = Trash.Move(path) ?? throw new InvalidOperationException($"The Trash kept {Path.GetFileName(path)} nowhere Wayfarer could find");
        Assert.True(Trash.Holds(went) && File.Exists(went.Record), $"The Trash does not hold {path} where it was said to go, {went.At}, with its record {went.Record}");
        return went;
    }

    private static void Back(Trashed went)
    {
        Trash.PutBack(went);
        Assert.False(Trash.Holds(went) || File.Exists(went.Record), $"{went.From} put back is still in the Trash, or its record is");
    }

    /// <summary>What a folder holds, each entry with its permissions, where a link leads, or a file's text.</summary>
    private static List<string> Listed(string folder) => [.. Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions { AttributesToSkip = 0, RecurseSubdirectories = true })
        .Select(path => new FileInfo(path).LinkTarget is { } led ? $"{path} -> {led}"
            : $"{path} {File.GetUnixFileMode(path)} {(File.Exists(path) ? File.ReadAllText(path) : $"{Directory.GetLastWriteTimeUtc(path):O}")}")
        .Order(StringComparer.Ordinal)];

    /// <summary>A moment as a record writes it, in the machine's own time.</summary>
    private const string Moment = @"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}";

    /// <summary>One test's second drive and home Trash: the drive's folder on /dev/shm and a home Trash of the test's own
    /// under the run's folder, gone with the test. Skips the test where there is no such drive.</summary>
    private sealed class Drive : IDisposable
    {
        public Drive()
        {
            OtherDrive.Needed();
            Folder = OtherDrive.Create("trash-");
            HomeParent = TestFolders.Create("wayfarer-trash-home-");
            Home = Path.Combine(HomeParent, "Trash");
            Trash.Folder = null;
            FreedesktopTrash.Home = Home;
        }

        public string Folder { get; }

        public string Home { get; }

        private string HomeParent { get; }

        public void Dispose()
        {
            FreedesktopTrash.Home = null;
            Trash.Folder = null;
            OtherDrive.Forget(Folder);
            TestFolders.Delete(HomeParent);
        }
    }
}

/// <summary>The tests that put a Trash of their own in <see cref="Trash.Folder"/> or <see cref="FreedesktopTrash.Home"/>, which
/// are the process's, run one after another: one ending beside another would send its files to the person's own
/// Trash.</summary>
[CollectionDefinition(Name)]
public sealed class TrashCollection
{
    public const string Name = "Trash";
}

/// <summary>A second drive on Linux that needs no root: /dev/shm, a file system in memory of its own mount, whose top any user
/// may write in.</summary>
internal static class OtherDrive
{
    public const string Top = "/dev/shm";

    /// <summary>The Trash of its own the drive keeps for the test's user.</summary>
    public static string Trash => Path.Combine(Top, $".Trash-{Libc.EffectiveUserId()}");

    /// <summary>Skips the test where there is no such drive.</summary>
    public static void Needed()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux keeps a Trash on each drive that Wayfarer finds by itself");
        Assert.SkipUnless(Environment.GetLogicalDrives().Contains(Top) && AtomicFile.Unwritable(Top) is null,
            $"{Top} is no mount of its own a user may write in here, so there is no second drive");
    }

    public static bool Holds(string path) => PathNames.IsUnder(path, Top);

    /// <summary>A new, empty folder on the drive, which <see cref="Forget"/> removes.</summary>
    public static string Create(string name) => Directory.CreateDirectory(Path.Combine(Top, $"wayfarer-{name}{Guid.NewGuid():N}")).FullName;

    /// <summary>Removes a folder made on the drive with what went from it to the drive's Trash (its records, and the
    /// items they name, alone), and the Trash's own folders once they hold nothing; nothing for a folder elsewhere.</summary>
    public static void Forget(string folder)
    {
        if (!Holds(folder))
        {
            return;
        }
        TestFolders.Delete(folder);
        string info = Path.Combine(Trash, "info");
        string files = Path.Combine(Trash, "files");
        if (Directory.Exists(info))
        {
            foreach (string record in Directory.EnumerateFiles(info, "*.trashinfo")
                         .Where(r => File.ReadAllText(r).Contains($"\nPath={Path.GetFileName(folder)}/", StringComparison.Ordinal)).ToList())
            {
                string kept = Path.GetFileName(record)[..^".trashinfo".Length];
                TestFolders.Delete(Path.Combine(files, kept));
                File.Delete(Path.Combine(files, kept));
                File.Delete(record);
            }
        }
        RemoveIfEmpty(files);
        RemoveIfEmpty(info);
        RemoveIfEmpty(Trash);
    }

    private static void RemoveIfEmpty(string folder)
    {
        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
        }
    }
}
