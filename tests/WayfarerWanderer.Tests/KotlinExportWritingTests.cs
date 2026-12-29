using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>How the Kotlin server's workspace is written, of models made by hand that a real session accepts: where, when and when not. No build tool and no server
/// runs, so it is in the fast suite. Each test trusts a folder of its own alone, and has the exports of its own in a folder of its own.</summary>
public sealed class KotlinExportWritingTests
{
    private const string Newer = "A newer model of the project took its place.", Left = "Another project was opened since, or the project's trust was taken back.";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>An importer that answers with a module that uses the libraries it was told.</summary>
    internal sealed class Models : IWorkspaceImporter
    {
        public string[] Libraries { get; set; } = [];

        public Func<WorkspaceSnapshot, WorkspaceSnapshot> As { get; set; } = snapshot => snapshot;

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            JvmToolchain jdk = new(null, 21, null);
            JvmSourceSet main = new("app:main", "main", false, [], [], [.. Libraries.Select(name => new JvmClasspathEntry(Path.Combine(workspaceRoot, name + ".jar"), $"g:{name}:1", null))], []) { Key = TestKeys.Set("app:main") };
            JvmCompilation compile = new(new(TestKeys.Module("app"), "compileKotlin"), "kotlin", "jvm", false, [main.Key]) { Kotlin = new() { PluginVersion = "2.4.20", JvmTarget = "17" } };
            JvmModule app = new("app", "app", workspaceRoot, jdk, jdk, jdk, [], []) { Key = TestKeys.Module("app"), SourceSets = [main], Compilations = [compile] };
            return Task.FromResult(new WorkspaceCandidate(As(new(generation, workspaceRoot, JvmBuildSystem.Gradle, Path.Combine(workspaceRoot, "settings.gradle"), jdk, [app]))));
        }
    }

    /// <summary>A trusted project with its session, and a folder for exports beside it.</summary>
    internal sealed record Project(string Root, string Exports, Models Models, WorkspaceImportSession Session)
    {
        public async Task<WorkspaceImportSession.ModelHold> ImportAsync(params string[] libraries)
        {
            Models.Libraries = libraries;
            Assert.NotNull(await Session.RefreshAsync(Root, Cancel));
            return Session.Hold()!;
        }
    }

    /// <param name="check">The test.</param>
    /// <param name="isAlone">Whether the project is all there is in the folder around it, where otherwise other tests of the run make and delete theirs.</param>
    internal static async Task InAsync(Func<Project, Task> check, bool isAlone = false)
    {
        string root = isAlone ? Directory.CreateDirectory(Path.Combine(TestFolders.Create("wayfarer-around-"), "wayfarer kotlin ü")).FullName : TestFolders.Create("wayfarer kotlin ü "), exports = TestFolders.Create("wayfarer-exports-");
        Models models = new();
        using WorkspaceImportSession session = new(models);
        WorkspaceTrust.Trust(root);
        try { await check(new(root, exports, models, session)); }
        finally { WorkspaceTrust.TakeBack(root); }
    }

    private static string[] Libraries(KotlinWorkspaceExport export) => [.. JsonDocument.Parse(File.ReadAllText(export.File)).RootElement.GetProperty("libraries").EnumerateArray().Select(library => library.GetProperty("name").GetString()!)];

    /// <summary>Whatever ends a write short, the last good file stands and nothing is beside it.</summary>
    [Fact]
    public Task AWriteThatEndsShortLeavesTheLastGoodFile() => InAsync(async project =>
    {
        using KotlinWorkspaceExport export = new(project.Root, project.Exports);
        KotlinWritten first = await export.WriteAsync(await project.ImportAsync("good"), cancel: Cancel);
        Assert.Equal((true, 1L, null), (first.Written, first.Revision, first.Why));
        void Stands()
        {
            Assert.Equal(["g:good:1"], Libraries(export));
            Assert.Equal([export.File], Directory.GetFiles(export.Folder));
        }
        using CancellationTokenSource before = new(), during = new(), after = new();
        before.Cancel();
        WorkspaceImportSession.ModelHold bad = await project.ImportAsync([.. Enumerable.Range(0, 5000).Select(at => $"bad{at}")]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => export.WriteAsync(bad, cancel: before.Token));
        Stands();
        export.Filling = _ => { Assert.Equal(2, Directory.GetFiles(export.Folder).Length); during.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => export.WriteAsync(bad, cancel: during.Token));
        Stands();
        export.Filling = null;
        export.Replacing = _ => { Assert.Equal(2, Directory.GetFiles(export.Folder).Length); after.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => export.WriteAsync(bad, cancel: after.Token));
        Stands();
        export.Replacing = null;
        // A project with no Kotlin leaves it as well: whoever asked is told that there is nothing to tell the server.
        project.Models.As = snapshot => snapshot with { Modules = [] };
        KotlinWritten none = await export.WriteAsync(await project.ImportAsync(), cancel: Cancel);
        Assert.Equal((false, "The project has no Kotlin, so the Kotlin server is given nothing."), (none.Written, none.Why));
        Stands();
    });

    [Fact]
    public Task AFileThatWouldBeTooLargeIsRefusedInWords() => InAsync(async project =>
    {
        using KotlinWorkspaceExport export = new(project.Root, project.Exports, most: 1024 * 1024);
        Assert.True((await export.WriteAsync(await project.ImportAsync("good"), cancel: Cancel)).Written);
        KotlinWritten refused = await export.WriteAsync(await project.ImportAsync([.. Enumerable.Range(0, 9000).Select(at => $"library-of-a-long-name-{at}")]), cancel: Cancel);
        Assert.Equal((false, 1L, "The project's workspace is larger than the 1 MB the Kotlin server is given."), (refused.Written, refused.Revision, refused.Why));
        Assert.Equal(["g:good:1"], Libraries(export));
        Assert.Equal([export.File], Directory.GetFiles(export.Folder));
    });

    /// <summary>What a build says may be anything: what names no place is left out, a name with half a letter is written, and what cannot be made at all is refused in words.</summary>
    [Fact]
    public Task AModelThatIsNotWellFormedIsWrittenWithoutItOrRefused() => InAsync(async project =>
    {
        using KotlinWorkspaceExport export = new(project.Root, project.Exports);
        KotlinWritten odd = await export.WriteAsync(await project.ImportAsync("good", "a\0b", "half \ud800"), cancel: Cancel);
        Assert.True(odd.Written, odd.Why);
        Assert.Equal(["g:good:1", "g:half \ufffd:1"], Libraries(export));
        Assert.Contains(odd.Projection!.Gaps, gap => gap.Why == "1 of the files on its classpath names no place on a disk");
        // A folder that no path can be made of, asked for by what reads the disk before the workspace is made.
        project.Models.As = snapshot => snapshot with { Modules = [snapshot.Modules[0] with { SourceSets = [snapshot.Modules[0].SourceSets[0] with { Compiler = new() { GeneratedSources = "\0" } }] }] };
        KotlinWritten refused = await export.WriteAsync(await project.ImportAsync("bad"), cancel: Cancel);
        Assert.False(refused.Written);
        Assert.StartsWith("The project's model could not be made into the Kotlin server's: ", refused.Why, StringComparison.Ordinal);
        Assert.Equal(["g:good:1", "g:half \ufffd:1"], Libraries(export));
    });

    /// <summary>An application of Android's of which no variant is read, as an import says it.</summary>
    private static WorkspaceSnapshot Unselected(WorkspaceSnapshot snapshot, JvmAndroid android) => snapshot with
    {
        Modules = [snapshot.Modules[0] with { SourceSets = [], Compilations = [], Platforms = new([new("android", "androidJvm")], [], []) { Android = android, Problems = [android.Unselected!] } }],
    };

    private static JvmAndroid Gone { get; } = new(["debug", "release"]) { Asked = "gradleProperty", IsAbsent = true, Unselected = "no variant is called gone: there are debug, release", Unknown = "it was not asked for" };

    private const string OutOfDate = "The model it was last given, if any, stands and is out of date.";

    /// <summary>What says nothing of whether there is a variant takes no good workspace from the server: neither variants that were not read, nor a request that is no name, nor
    /// a module that failed beside, nor a model kept from an earlier import. The file stands and is said to be old.</summary>
    [Theory]
    [InlineData("variants that were not read")]
    [InlineData("a request that is no name")]
    [InlineData("a module that failed beside")]
    [InlineData("all that failed")]
    [InlineData("an earlier import's")]
    public Task AnEmptyWorkspaceThatMayNotBeSoReplacesNothing(string what) => InAsync(async project =>
    {
        using KotlinWorkspaceExport export = new(project.Root, project.Exports);
        Assert.True((await export.WriteAsync(await project.ImportAsync("good"), cancel: Cancel)).Written);
        string before = File.ReadAllText(export.File);
        JvmModule Failed(WorkspaceSnapshot snapshot) => snapshot.Modules[0] with { Id = "other", Name = "other", Key = TestKeys.Module("other"), SourceSets = [], Compilations = [], Problem = "its script is wrong" };
        project.Models.As = snapshot => what switch
        {
            "variants that were not read" => Unselected(snapshot, Gone with { Asked = null, IsAbsent = false, Unselected = "its variants could not be asked for (IllegalStateException)" }),
            "a request that is no name" => Unselected(snapshot, Gone with { Asked = "request", IsAbsent = false, Unselected = "androidVariant in .wayfarer/project.json is empty" }),
            "a module that failed beside" => Unselected(snapshot, Gone) with { Modules = [.. Unselected(snapshot, Gone).Modules, Failed(snapshot)] },
            "all that failed" => snapshot with { Modules = [Failed(snapshot)] },
            _ => Unselected(snapshot, Gone) with { Modules = [Unselected(snapshot, Gone).Modules[0] with { Platforms = Unselected(snapshot, Gone).Modules[0].Platforms! with { IsRetained = true } }] },
        };
        KotlinWritten none = await export.WriteAsync(await project.ImportAsync(), cancel: Cancel);
        Assert.Equal((false, 1L), (none.Written, none.Revision));
        Assert.EndsWith(OutOfDate, none.Why, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(export.File));
        Assert.Equal([export.File], Directory.GetFiles(export.Folder));
        // The same modules, where it is known: the empty one is right.
        project.Models.As = snapshot => Unselected(snapshot, Gone);
        KotlinWritten right = await export.WriteAsync(await project.ImportAsync(), cancel: Cancel);
        Assert.True(right.Written, right.Why);
        Assert.Contains(Gone.Unselected!, right.Why, StringComparison.Ordinal);
        Assert.Empty(Libraries(export));
    });

    /// <summary>A model older than the build files says nothing of the variants there are now, whether it was so as the write began or came to be until the file was to be
    /// replaced. A good one is written all the same: it is what the server had.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AnEmptyWorkspaceOfAStaleModelReplacesNothing(bool isLate) => InAsync(async project =>
    {
        using KotlinWorkspaceExport export = new(project.Root, project.Exports);
        Assert.True((await export.WriteAsync(await project.ImportAsync("good"), cancel: Cancel)).Written);
        project.Models.As = snapshot => Unselected(snapshot, Gone);
        WorkspaceImportSession.ModelHold hold = await project.ImportAsync();
        project.Models.As = _ => throw new InvalidOperationException("the build does not read");
        void Fails() => Assert.Throws<InvalidOperationException>(() => project.Session.RefreshAsync(project.Root, Cancel).GetAwaiter().GetResult());
        int replacing = 0;
        export.Replacing = _ => { replacing++; Fails(); };
        if (!isLate) Fails();
        KotlinWritten none = await export.WriteAsync(isLate ? hold : project.Session.Hold()!, cancel: Cancel);
        Assert.Equal((false, 1L, isLate ? 1 : 0), (none.Written, none.Revision, replacing));
        Assert.StartsWith("The project's build files changed since its model was read", none.Why, StringComparison.Ordinal);
        Assert.EndsWith(OutOfDate, none.Why, StringComparison.Ordinal);
        Assert.Equal(["g:good:1"], Libraries(export));
        Assert.Equal([export.File], Directory.GetFiles(export.Folder));
        export.Replacing = null;
        project.Models.As = snapshot => snapshot;
        hold = await project.ImportAsync("older");
        project.Models.As = _ => throw new InvalidOperationException("the build does not read");
        Fails();
        Assert.True((await export.WriteAsync(project.Session.Hold()!, cancel: Cancel)).Written);
        Assert.Equal(["g:older:1"], Libraries(export));
    });

    /// <summary>A write gives way to whatever was asked for after it, whether that was written, is being written or failed.</summary>
    [Fact]
    public Task AWriteGivesWayToWhatWasAskedForSince() => InAsync(async project =>
    {
        using KotlinWorkspaceExport export = new(project.Root, project.Exports);
        WorkspaceImportSession.ModelHold hold = await project.ImportAsync("one");
        using ManualResetEventSlim reached = new(), go = new();
        void Waits(long revision) => export.Replacing = asked =>
        {
            if (asked != revision) return;
            reached.Set();
            Assert.True(go.Wait(TimeSpan.FromSeconds(30), Cancel));
        };
        Waits(1);
        Task<KotlinWritten> older = export.WriteAsync(hold, cancel: Cancel);
        await Wait.UntilAsync(() => reached.IsSet, "the older write to be about to replace the file");
        KotlinWritten second = await export.WriteAsync(hold, cancel: Cancel);
        go.Set();
        Assert.Equal(((true, 2L), (false, 2L, Newer)), ((second.Written, second.Revision), ((await older).Written, (await older).Revision, (await older).Why)));
        // The later one is given up before it wrote anything: the one before it is no less late.
        reached.Reset();
        go.Reset();
        Waits(3);
        older = export.WriteAsync(hold, cancel: Cancel);
        await Wait.UntilAsync(() => reached.IsSet, "the older write to be about to replace the file");
        using CancellationTokenSource stop = new();
        export.Filling = asked => { if (asked == 4) stop.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => export.WriteAsync(hold, cancel: stop.Token));
        go.Set();
        Assert.Equal((false, 2L, Newer), ((await older).Written, (await older).Revision, (await older).Why));
        Assert.Equal([export.File], Directory.GetFiles(export.Folder));
    });

    /// <summary>An import that finds the same model as its file is written takes nothing from it: the file is written, and is the newest.</summary>
    [Fact]
    public Task AnImportThatFindsTheSameModelLeavesTheFileToBeWritten() => InAsync(async project =>
    {
        using KotlinWorkspaceExport export = new(project.Root, project.Exports);
        WorkspaceImportSession.ModelHold hold = await project.ImportAsync("late");
        long taken = project.Session.Taken;
        export.Replacing = _ => project.Session.RefreshAsync(project.Root, Cancel).GetAwaiter().GetResult();
        KotlinWritten late = await export.WriteAsync(hold, cancel: Cancel);
        Assert.Equal((true, 1L, null), (late.Written, late.Revision, late.Why));
        Assert.Equal((taken + 1, true), (project.Session.Taken, project.Session.Hold()!.IsSame(hold)));
        Assert.Equal(["g:late:1"], Libraries(export));
    });

    /// <summary>What becomes of the session while a file is written is asked at the last moment before it takes the other's place, whatever it is by then again.</summary>
    [Theory]
    [InlineData("another import accepted", Newer)]
    [InlineData("untrusted", "The project is not trusted.")]
    [InlineData("untrusted and trusted again", Left)]
    [InlineData("switched", Left)]
    [InlineData("switched and back", Left)]
    [InlineData("the session closed", "The project was closed.")]
    [InlineData("the export closed", "The project was closed.")]
    public Task WhatTheSessionLetGoOfReplacesNothing(string what, string why) => InAsync(async project =>
    {
        string other = TestFolders.Create("wayfarer-other-");
        WorkspaceTrust.Trust(other);
        using KotlinWorkspaceExport export = new(project.Root, project.Exports);
        Assert.True((await export.WriteAsync(await project.ImportAsync("good"), cancel: Cancel)).Written);
        WorkspaceImportSession.ModelHold hold = await project.ImportAsync("late");
        void Happens()
        {
            switch (what)
            {
                case "another import accepted":
                    // To another model: one that finds the same leaves the hold (AnImportThatFindsTheSameModelLeavesTheFileToBeWritten).
                    project.Models.As = snapshot => snapshot with { AndroidVariant = "other" };
                    project.Session.RefreshAsync(project.Root, Cancel).GetAwaiter().GetResult();
                    break;
                case "untrusted": WorkspaceTrust.TakeBack(project.Root); break;
                case "untrusted and trusted again":
                    WorkspaceTrust.TakeBack(project.Root);
                    WorkspaceTrust.Trust(project.Root);
                    break;
                case "switched": project.Session.RefreshAsync(other, Cancel).GetAwaiter().GetResult(); break;
                case "switched and back":
                    project.Session.RefreshAsync(other, Cancel).GetAwaiter().GetResult();
                    project.Session.RefreshAsync(project.Root, Cancel).GetAwaiter().GetResult();
                    break;
                case "the session closed": project.Session.Dispose(); break;
                default: export.Dispose(); break;
            }
        }
        try
        {
            export.Replacing = _ => Happens();
            KotlinWritten late = await export.WriteAsync(hold, cancel: Cancel);
            Assert.Equal((false, 1L, why), (late.Written, late.Revision, late.Why));
            export.Replacing = null;
            // Nor before it is begun, with what it was given; and what the session has now is what counts.
            Assert.Equal((false, why), (await export.WriteAsync(hold, cancel: Cancel)) is var again ? (again.Written, again.Why) : default);
            if (what == "the export closed") Assert.False(Directory.Exists(export.Folder));
            else
            {
                Assert.Equal(["g:good:1"], Libraries(export));
                Assert.Equal([export.File], Directory.GetFiles(export.Folder));
            }
            WorkspaceImportSession.ModelHold? now = project.Session.Hold();
            switch (what)
            {
                // The model is of before the trust was taken: it takes a new import.
                case "untrusted" or "untrusted and trusted again" or "the session closed": Assert.Null(now); break;
                case "switched": Assert.Equal("The model is another project's.", (await export.WriteAsync(now!, cancel: Cancel)).Why); break;
                case "the export closed": break;
                default:
                    Assert.True((await export.WriteAsync(now!, cancel: Cancel)).Written);
                    Assert.Equal(["g:late:1"], Libraries(export));
                    break;
            }
        }
        finally { WorkspaceTrust.TakeBack(other); }
    });

    /// <summary>An import that is only begun takes nothing from the model there is.</summary>
    [Fact]
    public Task AModelIsTheSessionsUntilAnotherIsAccepted() => InAsync(async project =>
    {
        using KotlinWorkspaceExport export = new(project.Root, project.Exports);
        WorkspaceImportSession.ModelHold hold = await project.ImportAsync("good");
        project.Models.As = _ => throw new InvalidOperationException("the build is wrong");
        await Assert.ThrowsAsync<InvalidOperationException>(() => project.Session.RefreshAsync(project.Root, Cancel));
        Assert.True((await export.WriteAsync(hold, cancel: Cancel)).Written);
    });

    /// <summary>The export's folder is neither in the project nor around it, reached by a link neither, and nothing is made where it may not be.</summary>
    [Fact]
    public Task NothingIsWrittenInTheProjectOrAroundIt() => InAsync(project =>
    {
        string around = Path.GetDirectoryName(project.Root)!, links = TestFolders.Create("wayfarer-link-"), link = Path.Combine(links, "to");
        Assert.Equal([project.Root], Directory.GetFileSystemEntries(around));
        foreach (string place in new[] { project.Root, Path.Combine(project.Root, "state"), Path.Combine(project.Root, "a", "b"), around, Path.GetPathRoot(project.Root)! })
            Assert.Equal(KotlinExportFolder.InProject, Assert.Throws<InvalidOperationException>(() => new KotlinWorkspaceExport(project.Root, place)).Message);
        Assert.Empty(Directory.GetFileSystemEntries(project.Root));
        Assert.Equal([project.Root], Directory.GetFileSystemEntries(around));
        MakeLink(link, project.Root);
        Assert.Equal(KotlinExportFolder.InProject, Assert.Throws<InvalidOperationException>(() => new KotlinWorkspaceExport(project.Root, link)).Message);
        Assert.Equal(KotlinExportFolder.InProject, Assert.Throws<InvalidOperationException>(() => new KotlinWorkspaceExport(project.Root, Path.Combine(link, "state"))).Message);
        Assert.Empty(Directory.GetFileSystemEntries(project.Root));
        // The project by a link, and the exports in the folder that it is.
        Assert.Equal(KotlinExportFolder.InProject, Assert.Throws<InvalidOperationException>(() => new KotlinWorkspaceExport(link, Path.Combine(project.Root, "state"))).Message);
        // A place for exports that is a link is another's to say where it leads.
        string elsewhere = Path.Combine(links, "elsewhere");
        MakeLink(elsewhere, project.Exports);
        Assert.Equal("The folder for the Kotlin server's workspaces is a link, which another may have made.", Assert.Throws<IOException>(() => new KotlinWorkspaceExport(project.Root, elsewhere)).Message);
        Assert.Empty(Directory.GetFileSystemEntries(project.Exports));
        Assert.Equal([project.Root], Directory.GetFileSystemEntries(around));
        return Task.CompletedTask;
    }, isAlone: true);

    internal static void MakeLink(string link, string to)
    {
        try { Directory.CreateSymbolicLink(link, to); }
        catch (IOException)
        {
            // A junction needs no right on Windows.
            if (OperatingSystem.IsWindows())
            {
                using Process made = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, to]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
                made.WaitForExit(TimeSpan.FromSeconds(10));
            }
            Assert.SkipUnless(Directory.Exists(link), "This system lets no one without the right make a link.");
        }
    }

    /// <summary>An export removes the folder it made, what others put there left standing, and nothing of a folder that took its place.</summary>
    [Fact]
    public Task AnExportRemovesWhatItMadeAndNothingElse() => InAsync(async project =>
    {
        KotlinWorkspaceExport plain = new(project.Root, project.Exports);
        Assert.True((await plain.WriteAsync(await project.ImportAsync("good"), cancel: Cancel)).Written);
        string own = Path.GetDirectoryName(plain.Folder)!;
        Assert.Equal(project.Exports, Path.GetDirectoryName(own));
        Assert.StartsWith(Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "-", Path.GetFileName(own), StringComparison.Ordinal);
        plain.Dispose();
        plain.Dispose();
        Assert.Empty(Directory.GetFileSystemEntries(project.Exports));

        KotlinWorkspaceExport visited = new(project.Root, project.Exports);
        Assert.True((await visited.WriteAsync(project.Session.Hold()!, cancel: Cancel)).Written);
        string guest = Path.Combine(visited.Folder, "guest.txt");
        File.WriteAllText(guest, "mine");
        visited.Dispose();
        Assert.Equal("mine", File.ReadAllText(guest));
        Assert.Equal([guest], Directory.GetFiles(visited.Folder));

        // The model's own folder is moved away and another put there: it is not written to, and what is in it stays.
        KotlinWorkspaceExport moved = new(project.Root, project.Exports);
        string away = Path.Combine(TestFolders.Create("wayfarer-away-"), "model"), foreign = TestFolders.Create("wayfarer-foreign-");
        File.WriteAllText(Path.Combine(foreign, KotlinWorkspaceExport.FileName), "theirs");
        Directory.Move(moved.Folder, away);
        MakeLink(moved.Folder, foreign);
        Assert.Equal("The folder for the Kotlin server's workspace is not the one that was made for it.", (await moved.WriteAsync(project.Session.Hold()!, cancel: Cancel)).Why);
        moved.Dispose();
        Assert.Equal("theirs", File.ReadAllText(Path.Combine(foreign, KotlinWorkspaceExport.FileName)));
        Directory.Delete(moved.Folder);
    });

    /// <summary>The model's folder is another's by the time a copy of the good file is made: it is not put there. Left alone, it is.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task WhatIsPutBackIsNotPutInAnothersFolder(bool isMoved) => InAsync(async project =>
    {
        using KotlinWorkspaceExport export = new(project.Root, project.Exports);
        Assert.True((await export.WriteAsync(await project.ImportAsync("good"), cancel: Cancel)).Written);
        string print = export.Print()!, foreign = TestFolders.Create("wayfarer-foreign-"), away = Path.Combine(TestFolders.Create("wayfarer-away-"), "model");
        Assert.Null(export.Keep(print));
        File.WriteAllText(export.File, "altered");
        export.Copied = () =>
        {
            if (!isMoved) return;
            Directory.Move(export.Folder, away);
            MakeLink(export.Folder, foreign);
            // The copy is where the next step looks for it: only the last look at the folder keeps it from there.
            foreach (string copy in Directory.GetFiles(away, "*.tmp")) File.Copy(copy, Path.Combine(foreign, Path.GetFileName(copy)));
        };
        string? why = export.PutBack(print);
        Assert.Equal(isMoved ? "The folder for the Kotlin server's workspace is not the one that was made for it." : null, why);
        Assert.Equal(isMoved, !File.Exists(Path.Combine(isMoved ? foreign : export.Folder, KotlinWorkspaceExport.FileName)));
        if (isMoved) Directory.Delete(export.Folder);
        else Assert.Equal(["good"], Libraries(export).Select(name => name.Split(':')[1]));
    });

    /// <summary>What the exports of sessions that died left goes as the next is made: not a living one's, whatever process has the number in its name, and nothing
    /// that is no export's, whatever it is called.</summary>
    [Fact]
    public Task OnlyWhatADeadSessionLeftIsSwept() => InAsync(async project =>
    {
        using KotlinWorkspaceExport living = new(project.Root, project.Exports);
        Assert.True((await living.WriteAsync(await project.ImportAsync("good"), cancel: Cancel)).Written);
        string At(params string[] parts) => Path.Combine([project.Exports, .. parts]);
        string Put(string name, string? owner, params string[] files)
        {
            Directory.CreateDirectory(At(name, "model"));
            if (owner is not null) File.WriteAllText(At(name, "owner"), $"Wayfarer's workspace for the Kotlin server: {owner}\n");
            foreach (string file in files) File.WriteAllText(At(name, "model", file), "x");
            return At(name);
        }
        string Name(int at) => $"999999{at}-{new string((char)('a' + at), 32)}";
        string unfinished = new string('0', 32) + ".tmp";
        // This process's own number too: the one before it that had it has died, and what it held is held no more.
        string[] dead = [Put(Name(0), Name(0), KotlinWorkspaceExport.FileName, unfinished), Put($"{Environment.ProcessId}-{new string('e', 32)}", $"{Environment.ProcessId}-{new string('e', 32)}", KotlinWorkspaceExport.FileName)];
        string[] others = [Put(Name(1), null, KotlinWorkspaceExport.FileName), Put(Name(2), Name(3), KotlinWorkspaceExport.FileName), Put("9999999-mine", "9999999-mine", KotlinWorkspaceExport.FileName), Put("notes", null, "notes.txt"), Put("9999999", null, "notes.txt")];
        string visited = Put(Name(4), Name(4), KotlinWorkspaceExport.FileName, "guest.txt");
        using KotlinWorkspaceExport next = new(project.Root, project.Exports);
        Assert.All(dead, folder => Assert.False(Directory.Exists(folder), folder));
        Assert.All(others, folder => Assert.Single(Directory.GetFiles(Path.Combine(folder, "model"))));
        Assert.Equal(["guest.txt"], Directory.GetFiles(Path.Combine(visited, "model")).Select(Path.GetFileName));
        Assert.Equal(["g:good:1"], Libraries(living));
        Assert.NotEqual(living.Folder, next.Folder);
    });

    [Theory]
    [InlineData("271.3588.0", null)]
    [InlineData("272.1.0", null)]
    [InlineData("271.2085.0", "The Kotlin language server 271.2085.0 is too old to take a project's model from Wayfarer. It needs 271.3588 or later.")]
    [InlineData("nightly", "The Kotlin language server does not say its version, so it is not known to take a project's model from Wayfarer.")]
    [InlineData(null, "The Kotlin language server does not say its version, so it is not known to take a project's model from Wayfarer.")]
    public void AServerNotKnownToReadTheFormatIsRefused(string? version, string? refusal) => Assert.Equal(refusal, KotlinWorkspaceFormat.Refusal(version));

    /// <summary>What either server is told as it starts and as a build changes, whole and by value, as it was before there was any of this.</summary>
    [Fact]
    public Task TheIdeGivesTheServersWhatItDid() => InAsync(async project =>
    {
        string sources = Path.Combine(project.Root, "src"), output = Path.Combine(project.Root, "classes");
        Directory.CreateDirectory(sources);
        project.Models.As = made => made with { Modules = [made.Modules[0] with { SourceSets = [made.Modules[0].SourceSets[0] with { Roots = [new(sources, JvmSourceKind.MainJava)], Outputs = [output], Compiler = new() { Release = 17 } }] }] };
        WorkspaceSnapshot snapshot = (await project.ImportAsync("good")).Snapshot;
        string uri = new Uri(project.Root).AbsoluteUri, name = Path.GetFileName(project.Root), cache = TestFolders.Create("wayfarer-formatter-");
        static JsonNode Of(object said) => JsonSerializer.SerializeToNode(said)!;
        void Is(string expected, JsonNode said) => Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), said), $"It is told:\n{said.ToJsonString()}\nand not:\n{JsonNode.Parse(expected)!.ToJsonString()}");

        JsonNode capabilities = JsonNode.Parse("""
            {"workspace":{"configuration":true,"workspaceFolders":true,"applyEdit":true,"workspaceEdit":{"documentChanges":true,"resourceOperations":["create","rename","delete"]},"inlayHint":{"refreshSupport":true}},
            "textDocument":{"completion":{"completionItem":{"snippetSupport":true,"documentationFormat":["markdown","plaintext"],"resolveSupport":{"properties":["documentation"]}}},"publishDiagnostics":{"relatedInformation":true,"versionSupport":true},"hover":{"dynamicRegistration":false,"contentFormat":["markdown","plaintext"]},
            "documentSymbol":{"hierarchicalDocumentSymbolSupport":true},"references":{"dynamicRegistration":false},"documentHighlight":{"dynamicRegistration":false},"selectionRange":{"dynamicRegistration":false},
            "implementation":{"dynamicRegistration":false,"linkSupport":true},"typeDefinition":{"dynamicRegistration":false,"linkSupport":true},"foldingRange":{"dynamicRegistration":false},"typeHierarchy":{"dynamicRegistration":false},
            "callHierarchy":{"dynamicRegistration":false},"formatting":{"dynamicRegistration":false},"rangeFormatting":{"dynamicRegistration":false},"codeAction":{"dynamicRegistration":false,"isPreferredSupport":true,"dataSupport":true,
            "resolveSupport":{"properties":["edit"]},"codeActionLiteralSupport":{"codeActionKind":{"valueSet":["quickfix","refactor","refactor.extract","refactor.extract.function","refactor.extract.variable","refactor.extract.constant","refactor.inline",
            "refactor.rewrite","source","source.organizeImports"]}}},"inlayHint":{"dynamicRegistration":false,"resolveSupport":{"properties":["tooltip","label.tooltip","label.location"]}}}}
            """)!;
        string Start(string options) => $$"""{"processId":{{Environment.ProcessId}},"rootUri":"{{uri}}","rootPath":{{JsonSerializer.Serialize(project.Root)}},"workspaceFolders":[{"uri":"{{uri}}","name":{{JsonSerializer.Serialize(name)}}}],"initializationOptions":{{options}},"capabilities":{{capabilities.ToJsonString()}}}""";
        object[] folders = [new { uri, name }];
        // The Kotlin server of a Gradle project is given the folder of its model, and there are no options of it without that; of one that IntelliJ builds it is told what it was.
        string model0 = Path.Combine(project.Exports, "model"), given = $$$"""{"bundles":["a"],"projects":[{"type":"json","path":"{{{new Uri(model0).AbsoluteUri}}}"}]}""";
        Is(Start(given), Of(JvmLanguageClient.InitializeParameters(project.Root, folders, new JvmLanguageConfiguration(snapshot, "kotlin").Init(["a"], model0))));
        Assert.Throws<InvalidOperationException>(() => new JvmLanguageConfiguration(snapshot, "kotlin").Init(["a"]));
        WorkspaceSnapshot idea = snapshot with { BuildSystem = JvmBuildSystem.Idea };
        Is(Start("""{"bundles":["a"]}"""), Of(JvmLanguageClient.InitializeParameters(project.Root, folders, new JvmLanguageConfiguration(idea, "kotlin").Init(["a"]))));
        JsonNode java = Of(JvmLanguageClient.InitializeParameters(project.Root, folders, new JvmLanguageConfiguration(snapshot, "java", cache).Init(["a"])));
        JsonObject formatter = java["initializationOptions"]!["settings"]!["java"]!["format"]!["settings"]!.AsObject();
        Assert.StartsWith(new Uri(cache).AbsoluteUri, formatter["url"]!.GetValue<string>(), StringComparison.Ordinal);
        formatter["url"] = "formatter";
        Is(Start("""
            {"bundles":["a"],"settings":{"java":{"import":{"gradle":{"enabled":false},"maven":{"enabled":false}},"inlayHints":{"parameterNames":{"enabled":"literals"},"variableTypes":{"enabled":true},"parameterTypes":{"enabled":true}},
            "signatureHelp":{"enabled":true},"references":{"includeDecompiledSources":false},"format":{"enabled":true,"settings":{"url":"formatter","profile":"Wayfarer IntelliJ IDEA"}}}},
            "extendedClientCapabilities":{"skipProjectConfiguration":true,"classFileContentsSupport":true}}
            """), java);

        // A build that changed: the Kotlin server of IntelliJ's project is told to import again, that of Gradle's to read its model again, and Java's is given its projects anew.
        WorkspaceSnapshot next = (await project.ImportAsync("better")).Snapshot;
        InMemoryLanguageTransport kotlins = new(), javas = new();
        await using (JvmLanguageClient client = JvmLanguageClient.Attach(kotlins, "kotlin", project.Root, idea)) await client.ReloadModelAsync(next with { BuildSystem = JvmBuildSystem.Idea }, Cancel);
        Is("""{"jsonrpc":"2.0","id":1,"method":"intellij/reloadWorkspace","params":{"initializationOptions":{"bundles":[]}}}""", Of(kotlins.Sent[0]));
        KotlinStandIn stand = new();
        await using (JvmLanguageSession session = new(project.Root, "", null, (_, _) => throw new InvalidOperationException(), _ => null, _ => null, project.Session) { KotlinServer = stand.Install })
        await using (JvmLanguageClient client = await session.StartKotlinAsync(null, Cancel))
        {
            // The very model it has, with the same on disk, is not told to it; another is.
            Assert.False(await session.ReloadKotlinAsync(client, next, Cancel));
            Assert.Equal(0, stand.Asked("intellij/reloadWorkspace"));
            Assert.False(await session.ReloadKotlinAsync(client, (await project.ImportAsync("best")).Snapshot, Cancel));
            string folder = new Uri(KotlinStandIn.FolderIn(stand.Options(0)[0])!).AbsoluteUri;
            Is($$$$"""{"jsonrpc":"2.0","id":2,"method":"intellij/reloadWorkspace","params":{"initializationOptions":{"bundles":[],"projects":[{"type":"json","path":"{{{{folder}}}}"}]}}}""", Of(stand.Server(0).Sent[2]));
        }
        string state = TestFolders.Create("wayfarer-java-state-");
        await using (JvmLanguageClient client = JvmLanguageClient.Attach(javas, "java", project.Root, snapshot, state: state)) await client.ReloadModelAsync(next, Cancel);
        string file = Path.Combine(state, "wayfarer-model.json");
        Is($$$"""{"jsonrpc":"2.0","id":1,"method":"workspace/executeCommand","params":{"command":"wayfarer.applyWorkspaceModel","arguments":[{{{JsonSerializer.Serialize(file)}}}]}}""", Of(javas.Sent[0]));
        Assert.Equal([file], Directory.GetFiles(state));
        JsonNode model = JsonNode.Parse(await File.ReadAllTextAsync(file, Cancel))!;
        model["session"] = "session";
        Is("""
            {"revision":1,"session":"session","projects":[{"name":"app.main","set":"app:main","module":"app","moduleRoot":"ROOT","test":false,"roots":[{"path":"ROOT/src","includes":[],"excludes":[],"generated":false,"shared":false}],
            "entries":[],"jdk":null,"level":17,"release":true,"preview":false,"parameters":false,"encoding":null,"modular":false,"addExports":[],"addReads":[],"processing":null}]}
            """.Replace("ROOT", PathNames.Slashed(project.Root), StringComparison.Ordinal), JsonNode.Parse(model.ToJsonString().Replace("\\\\", "/", StringComparison.Ordinal))!);
        // Neither has a word of the model's file.
        Assert.DoesNotContain(kotlins.Sent.Concat(javas.Sent), said => said.GetRawText().Contains(KotlinWorkspaceExport.FileName, StringComparison.Ordinal));
    });
}
