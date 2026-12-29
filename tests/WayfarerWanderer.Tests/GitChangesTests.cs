using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Passenger.Core;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.Tests;

/// <summary>Passenger v0.5.1's Git flows in Wayfarer's window: uncommitted changes in a checkout's, a cherry-pick's or a
/// merge's way asked about (bring, stash and unstash on return, discard), Cherry-Pick greyed on a commit the branch has,
/// Amend greyed during a merge, the Push dialog (what it sends, no remote, force push under a lease), Commit and Push
/// with no remote committing nothing, the branch popup listing a remote's branches, and tags made, moved, pushed and deleted on a remote.</summary>
public sealed class GitChangesTests : IDisposable
{
    [AvaloniaFact]
    public void EnterCancelsEvenWithTheDestructiveButtonFocused()
    {
        ConfirmDialog question = new("Discard Changes", "Discard changes?", "Discard");
        question.Show();
        try
        {
            Button discard = question.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == "Discard");
            Assert.True(discard.Focus());
            question.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Assert.False(question.Answered);
        }
        finally
        {
            if (question.IsVisible) question.Close();
        }
    }

    private readonly string root = TestFolders.Create("wayfarer-git-");
    private readonly List<string> others = [];

    public GitChangesTests()
    {
        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "Test");
        Git("config", "user.email", "test@example.invalid");
        Git("config", "core.autocrlf", "false");
        Git("config", "commit.gpgsign", "false");
        Write("pom.xml", "<project />\n");
        Write("Main.java", Lines("a", "b", "c", "d", "e", "f", "g", "h", "i", "j"));
        Git("add", ".");
        Git("commit", "-q", "-m", "first");
        // Git reaches no remote from a folder not trusted.
        WorkspaceTrust.Trust(root);
    }

    public void Dispose()
    {
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        foreach (string folder in (string[])[root, .. others])
        {
            try
            {
                TestFolders.Delete(folder);
            }
            catch (IOException)
            {
                // A watcher still letting go: the temporary folder is the system's to clear.
            }
        }
    }

    /// <summary>A change to a file the branch checked out leaves alone: the question offers Bring, Stash and Discard…, and
    /// Stash puts it away under words naming where the checkout went, unstashed as main is checked out again.</summary>
    [AvaloniaFact]
    public async Task CheckoutWithChangesStashesThemAndUnstashesOnReturn()
    {
        Git("branch", "feature");
        string main = Write("Main.java", Lines("a", "b", "c", "d", "e", "f", "g", "h", "i", "J!"));
        Git("add", "Main.java");
        EditorWindow window = await OpenAsync();
        try
        {
            window.SettingsKept.Update(s => s with { ChangesAtCheckout = CheckoutChanges.Ask });
            await Wait.UntilAsync(() => window.Vcs.Changes.Count == 1);
            IReadOnlyList<BranchInfo> all = (await window.Vcs.BranchTreeAsync()).Branches;
            Task<VcsOutcome?> checkout = window.CheckoutAsync(all.Single(b => b.Name == "feature"), all);
            await Wait.UntilAsync(() => window.ChangesQuestion is not null);
            ChoiceDialog question = window.ChangesQuestion!;
            Assert.Equal([EditorWindow.BringChanges, EditorWindow.StashChanges, EditorWindow.DiscardUncommitted, "Cancel"], question.Answers.Select(b => b.Content as string));
            Assert.All(question.Answers, b => Assert.True(b.IsEnabled));
            question.Answer(EditorWindow.StashChanges);
            VcsOutcome? outcome = await checkout;
            Assert.True(outcome?.Succeeded, outcome?.Message);
            Assert.Equal("feature", Git("branch", "--show-current").Trim());
            Assert.Equal(Lines("a", "b", "c", "d", "e", "f", "g", "h", "i", "j"), File.ReadAllText(main));
            Assert.Contains("Changes left as feature was checked out", Git("stash", "list"));

            all = (await window.Vcs.BranchTreeAsync()).Branches;
            outcome = await window.CheckoutAsync(all.Single(b => b.Name == "main"), all);
            Assert.True(outcome?.Succeeded, outcome?.Message);
            Assert.Contains("unstashed", outcome!.Message);
            Assert.Equal(Lines("a", "b", "c", "d", "e", "f", "g", "h", "i", "J!"), File.ReadAllText(main));
            Assert.Equal(string.Empty, Git("stash", "list").Trim());
            // What was staged is staged again.
            Assert.Equal("Main.java", Git("diff", "--cached", "--name-only").Trim());
        }
        finally
        {
            window.SettingsKept.Update(s => new AppSettings());
            window.Close();
        }
    }

    /// <summary>A change to a file the branch checked out changes too: Bring is greyed naming the file, Stash takes Enter,
    /// and Discard… asks again before the change is rolled back and the branch checked out.</summary>
    [AvaloniaFact]
    public async Task CheckoutGitCannotBringGreysBringAndDiscardsOnceAgreed()
    {
        Git("checkout", "-q", "-b", "feature");
        string main = Write("Main.java", Lines("A", "b", "c", "d", "e", "f", "g", "h", "i", "j"));
        Git("commit", "-q", "-am", "feature's");
        Git("checkout", "-q", "main");
        Write("Main.java", Lines("a", "b", "c", "d", "e", "f", "g", "h", "i", "J!"));
        EditorWindow window = await OpenAsync();
        try
        {
            window.SettingsKept.Update(s => s with { ChangesAtCheckout = CheckoutChanges.Bring });
            await Wait.UntilAsync(() => window.Vcs.Changes.Count == 1);
            IReadOnlyList<BranchInfo> all = (await window.Vcs.BranchTreeAsync()).Branches;
            Task<VcsOutcome?> checkout = window.CheckoutAsync(all.Single(b => b.Name == "feature"), all);
            await Wait.UntilAsync(() => window.ChangesQuestion is not null);
            ChoiceDialog question = window.ChangesQuestion!;
            Button bring = question.Answers[0];
            Assert.False(bring.IsEnabled);
            Assert.Contains("Main.java", ToolTip.GetTip(bring) as string);
            Assert.True(question.Answers[1].IsDefault);
            question.Answer(EditorWindow.DiscardUncommitted);
            await Wait.UntilAsync(() => window.DiscardQuestion is not null);
            window.DiscardQuestion!.Close(true);
            VcsOutcome? outcome = await checkout;
            Assert.True(outcome?.Succeeded, outcome?.Message);
            Assert.Equal("feature", Git("branch", "--show-current").Trim());
            Assert.Equal(Lines("A", "b", "c", "d", "e", "f", "g", "h", "i", "j"), File.ReadAllText(main));
            Assert.Equal(string.Empty, Git("stash", "list").Trim());
        }
        finally
        {
            window.SettingsKept.Update(s => new AppSettings());
            window.Close();
        }
    }

    /// <summary>Cherry-Pick is refused on a commit main has, and greyed in the log; a side branch's commit with a change in
    /// its way asks Stash or Discard… (no Bring), Stash making the commit and unstashing the change after it.</summary>
    [AvaloniaFact]
    public async Task CherryPickIsGreyedOnMainsCommitsAndStashesChangesInItsWay()
    {
        string first = Git("rev-parse", "HEAD").Trim();
        Git("checkout", "-q", "-b", "side");
        string main = Write("Main.java", Lines("A", "b", "c", "d", "e", "f", "g", "h", "i", "j"));
        Git("commit", "-q", "-am", "side's");
        string side = Git("rev-parse", "HEAD").Trim();
        Git("checkout", "-q", "main");
        Write("Main.java", Lines("a", "b", "c", "d", "e", "f", "g", "h", "i", "J!"));
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Changes.Count == 1);
            window.ToolDock.Show(ToolWindowIds.Git);
            App.Shell.ToolWindows.GitLogView log = window.GitWindow.Log;
            await Wait.UntilAsync(() => log.Rows.Count == 2);
            Assert.True(log.OnHead(first));
            Assert.False(log.OnHead(side));

            CommitInfo own = log.Rows.Select(r => r.Commit).Single(c => c.Hash == first);
            VcsOutcome? refused = await window.CherryPickAsync(own);
            Assert.False(refused?.Succeeded);
            Assert.Equal($"main has {own.Short} already", refused!.Message);

            CommitInfo theirs = log.Rows.Select(r => r.Commit).Single(c => c.Hash == side);
            Task<VcsOutcome?> picking = window.CherryPickAsync(theirs);
            await Wait.UntilAsync(() => window.ChangesQuestion is not null);
            ChoiceDialog question = window.ChangesQuestion!;
            Assert.Equal([EditorWindow.StashChanges, EditorWindow.DiscardUncommitted, "Cancel"], question.Answers.Select(b => b.Content as string));
            question.Answer(EditorWindow.StashChanges);
            VcsOutcome? picked = await picking;
            Assert.True(picked?.Succeeded, picked?.Message);
            Assert.Contains("your changes were unstashed", picked!.Message);
            Assert.Equal(Lines("A", "b", "c", "d", "e", "f", "g", "h", "i", "J!"), File.ReadAllText(main));
            Assert.Equal("side's", Git("log", "-1", "--format=%s").Trim());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AmendIsGreyedDuringAMerge()
    {
        Git("checkout", "-q", "-b", "feature");
        Write("Main.java", Lines("A", "b", "c", "d", "e", "f", "g", "h", "i", "j"));
        Git("commit", "-q", "-am", "feature's");
        Git("checkout", "-q", "main");
        Write("Main.java", Lines("a", "b", "c", "d", "e", "f", "g", "h", "i", "J!"));
        Git("commit", "-q", "-am", "main's");
        Git("merge", "--no-commit", "--no-ff", "feature");
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Merge.Operation == MergeOperation.Merge);
            window.ToolDock.Show(ToolWindowIds.Commit);
            await Wait.UntilAsync(() => !window.CommitView.CanAmend);
            Assert.False(window.CommitView.CanAmend);
            Assert.Contains("git amends no commit until it is committed or aborted", window.Vcs.WhyNotAmend);
            Assert.Equal(window.Vcs.WhyNotAmend, window.Vcs.WhyNotCommit(true, "message", amend: true));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A merge another program lets go of (git merge --quit writes no index and moves no ref) is no longer shown as
    /// under way: the end of what git keeps of it is heard by itself.</summary>
    [AvaloniaFact]
    public async Task AMergeAnotherProgramLetsGoOfIsNoLongerShownAsUnderWay()
    {
        Git("checkout", "-q", "-b", "feature");
        Write("Main.java", Lines("A", "b", "c", "d", "e", "f", "g", "h", "i", "j"));
        Git("commit", "-q", "-am", "feature's");
        Git("checkout", "-q", "main");
        Git("merge", "--no-commit", "--no-ff", "feature");
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Merge.Operation == MergeOperation.Merge);
            await Wait.ForAsync(TimeSpan.FromSeconds(1), "what the merge itself wrote has been heard and read, so only its end is left to hear");
            Assert.Equal(MergeOperation.Merge, window.Vcs.Merge.Operation);
            Git("merge", "--quit");
            await Wait.UntilAsync(() => window.Vcs.Merge.Operation == MergeOperation.None);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Push… opens on where main tracks, listing the commit it sends and saying so in words and in git's, then
    /// pushes it.</summary>
    [AvaloniaFact]
    public async Task PushDialogShowsWhatItSendsThenPushes()
    {
        string remote = Remote();
        Write("Main.java", Lines("a", "b", "c", "d", "e", "f", "g", "h", "i", "J!"));
        Git("commit", "-q", "-am", "second");
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Repository is not null);
            Task showing = window.ShowPushAsync(null, elsewhere: false);
            await Wait.UntilAsync(() => window.PushWindow is not null);
            PushDialog dialog = window.PushWindow!;
            await Wait.UntilAsync(() => dialog.Sends.Count == 1);
            Assert.Equal("second", dialog.Sends[0].Subject);
            Assert.Equal("Sends 1 commit to origin/main, as last fetched.", dialog.WhatItDoes[0]);
            Assert.Equal("git push origin main", dialog.GitWords);
            Assert.False(dialog.ForceButton.IsEnabled);
            await dialog.StartAsync();
            await showing;
            await Wait.UntilAsync(() => GitIn(remote, "rev-parse", "main").Trim() == Git("rev-parse", "HEAD").Trim());
            Assert.Equal(Git("rev-parse", "HEAD").Trim(), GitIn(remote, "rev-parse", "main").Trim());
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The last commit amended after it was pushed: Force Push is offered, asks first, and replaces the remote's
    /// commit under a lease.</summary>
    [AvaloniaFact]
    public async Task ForcePushReplacesTheRemotesCommitOnceAgreed()
    {
        string remote = Remote();
        Git("commit", "-q", "--amend", "-m", "first, amended");
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Repository is not null);
            Task showing = window.ShowPushAsync(null, elsewhere: false);
            await Wait.UntilAsync(() => window.PushWindow is not null);
            PushDialog dialog = window.PushWindow!;
            await Wait.UntilAsync(() => dialog.WhatItDoes.Count >= 2 && dialog.ForceButton.IsEnabled);
            Assert.StartsWith("origin/main has 1 commit main lacks", dialog.WhatItDoes[1]);
            Task forcing = dialog.StartAsync(force: true);
            await Wait.UntilAsync(() => window.ForcePushQuestion is not null);
            ConfirmDialog force = window.ForcePushQuestion!;
            Assert.True(force.GetLogicalDescendants().OfType<Button>().Single(b => b.IsCancel).IsDefault);
            force.Close(true);
            await forcing;
            await showing;
            await Wait.UntilAsync(() => GitIn(remote, "log", "-1", "--format=%s", "main").Trim() == "first, amended");
            Assert.Equal("first, amended", GitIn(remote, "log", "-1", "--format=%s", "main").Trim());
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Someone pushed to the remote after it was last fetched: the force push is refused under its lease, their
    /// commit stays there, and the dialog opens again with it.</summary>
    [AvaloniaFact]
    public async Task ForcePushIsRefusedWhereSomeonePushedSince()
    {
        string remote = Remote();
        string other = TestFolders.Create("wayfarer-other-");
        others.Add(other);
        GitIn(other, "clone", "-q", remote, ".");
        GitIn(other, "-c", "user.name=Other", "-c", "user.email=other@example.invalid", "-c", "commit.gpgsign=false", "commit", "-q", "--allow-empty", "-m", "theirs");
        GitIn(other, "push", "-q", "origin", "main");
        string theirs = GitIn(remote, "rev-parse", "main").Trim();
        Git("commit", "-q", "--amend", "-m", "first, amended");
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Repository is not null);
            Task showing = window.ShowPushAsync(null, elsewhere: false);
            await Wait.UntilAsync(() => window.PushWindow is not null);
            PushDialog dialog = window.PushWindow!;
            await Wait.UntilAsync(() => dialog.ForceButton.IsEnabled);
            Task forcing = dialog.StartAsync(force: true);
            await Wait.UntilAsync(() => window.ForcePushQuestion is not null);
            ConfirmDialog force = window.ForcePushQuestion!;
            Assert.True(force.GetLogicalDescendants().OfType<Button>().Single(b => b.IsCancel).IsDefault);
            force.Close(true);
            await forcing;
            // Fetched by now: the dialog again, with what came since and the way on.
            await Wait.UntilAsync(() => window.PushWindow is { } again && again != dialog);
            Assert.Contains("you don't have: update first", window.StatusText);
            Assert.Contains(window.PushWindow!.Replaces, c => c.Subject == "theirs");
            window.PushWindow!.Close(null);
            await showing;
            Assert.Equal(theirs, GitIn(remote, "rev-parse", "main").Trim());
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A branch whose pushes go to another remote than the one it tracks (branch.main.pushRemote): Push… opens there,
    /// as git's own push would go.</summary>
    [AvaloniaFact]
    public async Task PushOpensWhereGitsPushGoes()
    {
        Remote();
        string fork = TestFolders.Create("wayfarer-fork-");
        others.Add(fork);
        GitIn(fork, "init", "-q", "--bare", "-b", "main");
        Git("remote", "add", "fork", fork);
        Git("fetch", "-q", "fork");
        Git("config", "branch.main.pushRemote", "fork");
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Repository is not null);
            Task showing = window.ShowPushAsync(null, elsewhere: false);
            await Wait.UntilAsync(() => window.PushWindow is not null);
            PushDialog dialog = window.PushWindow!;
            await Wait.UntilAsync(() => dialog.GitWords.Length > 0);
            Assert.Equal("git push fork main", dialog.GitWords);
            dialog.Close();
            await showing;
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A branch name git refuses is said before the question of the changes in the way, which is never asked, and
    /// nothing is stashed or discarded.</summary>
    [AvaloniaFact]
    public async Task NewBranchWithABadNameIsRefusedBeforeTheChangesQuestion()
    {
        string main = Write("Main.java", Lines("a", "b", "c", "d", "e", "f", "g", "h", "i", "J!"));
        EditorWindow window = await OpenAsync();
        try
        {
            window.SettingsKept.Update(s => s with { ChangesAtCheckout = CheckoutChanges.Ask });
            await Wait.UntilAsync(() => window.Vcs.Changes.Count == 1);
            CommitInfo head = (await window.Vcs.LogAsync(["HEAD"]))[0];
            VcsOutcome? outcome = await window.NewBranchAtAsync("bad..name", head);
            Assert.False(outcome?.Succeeded);
            Assert.Null(window.ChangesQuestion);
            Assert.Equal(Lines("a", "b", "c", "d", "e", "f", "g", "h", "i", "J!"), File.ReadAllText(main));
            Assert.Equal(string.Empty, Git("stash", "list").Trim());
            Assert.Equal("main", Git("branch", "--show-current").Trim());
        }
        finally
        {
            window.SettingsKept.Update(s => new AppSettings());
            window.Close();
        }
    }

    /// <summary>What git says of a remote shows its URLs with their passwords and query values (a token) masked, a plain
    /// ssh user kept.</summary>
    [Fact]
    public void UrlsInWhatGitSaysAreMasked()
    {
        Assert.Equal("https://me:••••@example.invalid/x.git?token=••••&b=••••",
            VcsController.UrlShown("https://me:hunter2@example.invalid/x.git?token=abc123&b=2"));
        Assert.Equal("fatal: could not read from 'https://me:••••@example.invalid/x.git?token=••••'; try git@example.invalid:x.git",
            VcsController.UrlsShownIn("fatal: could not read from 'https://me:hunter2@example.invalid/x.git?token=abc123'; try git@example.invalid:x.git"));
    }

    /// <summary>With no remote, the Push dialog says so from the first, Push greyed, and Commit and Push commits nothing.</summary>
    [AvaloniaFact]
    public async Task WithNoRemotePushSaysSoAndCommitAndPushCommitsNothing()
    {
        string head = Git("rev-parse", "HEAD").Trim();
        Write("Main.java", Lines("a", "b", "c", "d", "e", "f", "g", "h", "i", "J!"));
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Changes.Count == 1);
            Task showing = window.ShowPushAsync(null, elsewhere: false);
            await Wait.UntilAsync(() => window.PushWindow is not null);
            PushDialog dialog = window.PushWindow!;
            Assert.StartsWith("The repository has no remote", dialog.Problem);
            Assert.False(dialog.PushButton.IsEnabled);
            Assert.False(dialog.TrackBox.IsEnabled);
            dialog.Close();
            await showing;

            CommitResult made = await window.Vcs.CommitAsync(window.Vcs.Changes, "change", amend: false, push: true);
            Assert.False(made.Commit.Succeeded);
            Assert.Equal("No remote to push main to: the repository has none", made.Commit.Message);
            Assert.Equal(head, Git("rev-parse", "HEAD").Trim());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheBranchPopupListsEachRemotesBranches()
    {
        Remote();
        Git("branch", "review");
        Git("push", "-q", "origin", "review");
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Repository is not null);
            List<(BranchInfo Branch, int Read)> asked = [];
            IReadOnlyList<Control> items = await GitBranchWidget.PopupAsync(window.Vcs, id => new MenuItem { Header = id }, () => { }, () => { },
                (branch, all) =>
                {
                    asked.Add((branch, all.Count));
                    return [new MenuItem { Header = "Checkout" }];
                }, new App.Shell.ToolWindows.GitBranchesState());
            int heading = items.ToList().FindIndex(i => i is MenuItem { Header: "Remote" });
            Assert.True(heading > 0);
            MenuItem origin = items.Skip(heading + 1).OfType<MenuItem>().Single();
            Assert.Equal("origin", origin.Header);
            origin.IsSubMenuOpen = true;
            await Wait.UntilAsync(() => origin.ItemsSource is IReadOnlyList<Control> { Count: 2 });
            Assert.Equal(["main", "review"], ((IReadOnlyList<Control>)origin.ItemsSource!).OfType<MenuItem>().Select(i => i.Header as string).Order());
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void ARemotesUrlShowsItsPasswordOrTokenMasked()
    {
        Assert.Equal("https://me:••••@example.com/team/project.git", VcsController.UrlShown("https://me:s3cret@example.com/team/project.git"));
        Assert.Equal("https://••••@example.com/p.git", VcsController.UrlShown("https://ghp_0123456789abcdefghijklmn@example.com/p.git"));
        Assert.Equal("https://me@example.com/p.git", VcsController.UrlShown("https://me@example.com/p.git"));
        Assert.Equal("git@example.com:team/p.git", VcsController.UrlShown("git@example.com:team/p.git"));
    }

    /// <summary>Manage Remotes…: Add Remote says what it does, adds the remote and fetches its branches; Edit Remote renames
    /// it, main tracking it under its new name; Remove Remote asks first, then removes it.</summary>
    [AvaloniaFact]
    public async Task ManageRemotesAddsRenamesAndRemovesARemote()
    {
        string bare = TestFolders.Create("wayfarer-remote-");
        others.Add(bare);
        GitIn(bare, "init", "-q", "--bare", "-b", "main");
        Git("push", "-q", bare, "main");
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Repository is not null);
            RemotesDialog remotes = window.ShowRemotes();
            await Wait.UntilAsync(() => remotes.IsVisible);
            Assert.Empty(remotes.Rows);
            Assert.False(remotes.EditButton.IsEnabled);
            Task adding = window.EditRemoteAsync(null);
            await Wait.UntilAsync(() => window.RemoteWindow is not null);
            RemoteDialog add = window.RemoteWindow!;
            Assert.Equal("origin", add.NameBox.Text);
            add.UrlBox.Text = bare;
            await Wait.UntilAsync(() => add.SaveButton.IsEnabled);
            Assert.Equal($"Adds the remote origin, which this repository fetches from and pushes to at {bare}.", add.WhatItDoes[0]);
            Assert.Equal($"git remote add origin {bare}\ngit fetch origin", add.GitWords);
            add.Save();
            await adding;
            Assert.Equal(bare, Git("remote", "get-url", "origin").Trim());
            Assert.Contains("origin/main", Git("branch", "-r"));
            await remotes.ReadAsync();
            Assert.Equal(["origin"], remotes.Rows.Select(r => r.Name));

            Git("branch", "-q", "--set-upstream-to=origin/main", "main");
            Task editing = window.EditRemoteAsync(remotes.Rows[0]);
            await Wait.UntilAsync(() => window.RemoteWindow is not null);
            RemoteDialog edit = window.RemoteWindow!;
            Assert.False(edit.SaveButton.IsEnabled);
            edit.NameBox.Text = "upstream";
            await Wait.UntilAsync(() => edit.SaveButton.IsEnabled);
            Assert.Equal("Renames origin to upstream: its 1 branch here becomes upstream/…, and main tracks its branch under the new name.", edit.WhatItDoes[0]);
            edit.Save();
            await editing;
            Assert.Equal("upstream", Git("config", "branch.main.remote").Trim());

            await remotes.ReadAsync();
            Task removing = window.AskRemoveRemoteAsync(remotes.Rows[0]);
            await Wait.UntilAsync(() => window.RemoveRemoteQuestion is not null);
            window.RemoveRemoteQuestion!.Close(true);
            await removing;
            Assert.Equal(string.Empty, Git("remote").Trim());
            remotes.Close();
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>New Tag… at HEAD: an annotated tag, said before it is made in words and in git's, made and pushed to the
    /// remote chosen in the dialog.</summary>
    [AvaloniaFact]
    public async Task NewTagMakesAnAnnotatedTagAndPushesIt()
    {
        string remote = Remote();
        string head = Git("rev-parse", "--short=8", "HEAD").Trim();
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Repository is not null);
            Task showing = window.ShowNewTagAsync("HEAD");
            await Wait.UntilAsync(() => window.TagWindow is not null);
            TagDialog dialog = window.TagWindow!;
            Assert.False(dialog.Annotated);
            dialog.NameBox.Text = "v1.0";
            dialog.Annotated = true;
            dialog.MessageBox.Text = "The first release";
            dialog.PushBox.SelectedIndex = 1;
            await Wait.UntilAsync(() => dialog.CreateButton.IsEnabled);
            Assert.Equal([$"Makes an annotated tag v1.0 at {head} (first).", "Keeps the message, you as its tagger and the time with it.",
                "Pushes it to origin, where whoever fetches from origin gets it."], dialog.WhatItDoes);
            Assert.Equal($"git tag -a -m \"…\" v1.0 {head}\ngit push origin v1.0", dialog.GitWords);
            await dialog.StartAsync();
            await showing;
            Assert.Equal("tag", Git("cat-file", "-t", "v1.0").Trim());
            Assert.Equal("The first release", Git("tag", "-l", "--format=%(contents:subject)", "v1.0").Trim());
            Assert.Contains("v1.0", GitIn(remote, "tag"));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The dialog refuses a name git would and a revision that names nothing, saying why.</summary>
    [AvaloniaFact]
    public async Task NewTagSaysWhyItCannotBeMade()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Repository is not null);
            Task showing = window.ShowNewTagAsync("HEAD");
            await Wait.UntilAsync(() => window.TagWindow is not null);
            TagDialog dialog = window.TagWindow!;
            Assert.False(dialog.PushBox.IsEnabled);
            dialog.NameBox.Text = "v1";
            dialog.AtBox.Text = "nowhere";
            await dialog.StartAsync();
            Assert.Equal("nowhere names no commit here", dialog.Problem);
            Assert.False(dialog.CreateButton.IsEnabled);
            dialog.AtBox.Text = "HEAD";
            dialog.Annotated = true;
            await Wait.UntilAsync(() => dialog.Problem == "An annotated tag needs a message");
            Assert.Equal("An annotated tag needs a message", dialog.Problem);
            dialog.Close();
            await showing;
            Assert.Equal(string.Empty, Git("tag").Trim());
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A tag moved to a later commit, pushed in place of the remote's own once the person agrees, then deleted on
    /// the remote once they agree again; a tag's menu offers these, a branch's New Tag at it.</summary>
    [AvaloniaFact]
    public async Task MoveTagPushItInPlaceOfTheRemotesAndDeleteItThere()
    {
        string remote = Remote();
        Git("tag", "v1");
        Git("push", "-q", "origin", "v1");
        string first = Git("rev-parse", "--short=8", "HEAD").Trim();
        Git("commit", "-q", "--allow-empty", "-m", "second");
        string second = Git("rev-parse", "--short=8", "HEAD").Trim();
        EditorWindow window = await OpenAsync();
        try
        {
            await Wait.UntilAsync(() => window.Vcs.Repository is not null);
            IReadOnlyList<BranchInfo> all = (await window.Vcs.BranchTreeAsync()).Branches;
            BranchInfo tag = all.Single(b => b.Kind == RefKind.Tag && b.Name == "v1");
            App.Shell.ToolWindows.BranchesPanel panel = new(window.Vcs);
            string?[] tagMenu = [.. panel.Menu(tag, all).OfType<MenuItem>().Select(i => i.Header as string)];
            Assert.Contains("Move Tag…", tagMenu);
            Assert.Contains("Push…", tagMenu);
            Assert.Contains("Delete on Remote…", tagMenu);
            Assert.Contains("New Tag at 'main'…", panel.Menu(all.Single(b => b.Kind == RefKind.Local && b.Name == "main"), all).OfType<MenuItem>().Select(i => i.Header as string));

            Task moving = window.ShowNewTagAsync("HEAD", "v1");
            await Wait.UntilAsync(() => window.TagWindow is not null);
            TagDialog dialog = window.TagWindow!;
            await Wait.UntilAsync(() => dialog.CreateButton.IsEnabled);
            Assert.Equal($"Moves v1 from {first} (first) to {second} (second).", dialog.WhatItDoes[0]);
            Assert.Equal("Move Tag", dialog.CreateButton.Content);
            Assert.Equal($"git tag -f v1 {second}", dialog.GitWords);
            await dialog.StartAsync();
            await moving;
            Assert.Equal(Git("rev-parse", "HEAD").Trim(), Git("rev-parse", "v1").Trim());

            Task pushing = window.PushTagAsync(tag);
            await Wait.UntilAsync(() => window.TagQuestion is not null);
            Assert.Equal("Replace origin's Tag v1", window.TagQuestion!.Title);
            window.TagQuestion!.Close(true);
            await pushing;
            Assert.Equal(Git("rev-parse", "HEAD").Trim(), GitIn(remote, "rev-parse", "v1^{commit}").Trim());

            Task deleting = window.DeleteRemoteTagAsync(tag);
            await Wait.UntilAsync(() => window.TagQuestion is not null);
            window.TagQuestion!.Close(true);
            await deleting;
            Assert.Equal(string.Empty, GitIn(remote, "tag").Trim());
            Assert.Equal("v1", Git("tag").Trim());
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A bare repository added as origin, main pushed there and tracking it: its folder.</summary>
    private string Remote()
    {
        string bare = TestFolders.Create("wayfarer-remote-");
        others.Add(bare);
        GitIn(bare, "init", "-q", "--bare", "-b", "main");
        Git("remote", "add", "origin", bare);
        Git("push", "-q", "-u", "origin", "main");
        return bare;
    }

    private static string Lines(params string[] lines) => string.Concat(lines.Select(l => l + "\n"));

    private async Task<EditorWindow> OpenAsync()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        return window;
    }

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string Git(params string[] args) => GitIn(root, args);

    private static string GitIn(string folder, params string[] args)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using Process git = Process.Start(start)!;
        string output = git.StandardOutput.ReadToEnd();
        git.StandardError.ReadToEnd();
        git.WaitForExit();
        return output;
    }
}
