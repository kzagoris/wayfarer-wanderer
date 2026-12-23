using System.Text.Json;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Which of its models a Kotlin server is taken to answer by, by notifications and answers made by hand that come late, out of order or not at all.</summary>
public sealed class KotlinServerModelTests
{
    private static readonly string Folder = Path.GetFullPath("kotlin-model");
    private static readonly string File = Path.GetFullPath("Main.kt");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>A server by hand: each reload it is asked for waits here until it is answered.</summary>
    private sealed class Server
    {
        private readonly List<TaskCompletionSource> asked = [];

        public Server(TimeSpan? longest = null) => Model = new(Folder, cancel =>
        {
            TaskCompletionSource answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
            cancel.Register(() => answer.TrySetCanceled(cancel));
            lock (asked) asked.Add(answer);
            return answer.Task;
        }, longest);

        public KotlinServerModel Model { get; }

        private static readonly TimeSpan Longest = TimeSpan.FromSeconds(20);

        // As the model's own, but none is waited for without end.
        public Task<KotlinApplied> StartAsync() => Model.StartAsync(1).WaitAsync(Longest, Cancel);

        public Task<KotlinApplied> ApplyAsync(long revision, CancellationToken cancel) => Model.ApplyAsync(revision, cancel).WaitAsync(Longest, Cancel);

        public Task<(bool IsCurrent, T? Answer)> AskAsync<T>(string path, Func<CancellationToken, Task<T>> ask, CancellationToken cancel) => Model.AskAsync(path, ask, cancel).WaitAsync(Longest, Cancel);

        public int Asked { get { lock (asked) return asked.Count; } }

        /// <summary>Waits for so many reloads to have been asked for, and no more.</summary>
        public async Task AskedAsync(int times)
        {
            await Wait.UntilAsync(() => Asked >= times, $"reload {times}");
            Assert.Equal(times, Asked);
        }

        public void Answers(int reload) { lock (asked) asked[reload - 1].TrySetResult(); }

        public void Fails(int reload, string why) => Fails(reload, new InvalidOperationException(why));

        public void Fails(int reload, Exception why) { lock (asked) asked[reload - 1].TrySetException(why); }

        public void Says(string method, object said) => Model.Take(JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", method, @params = said }));

        public void Begins() => Says("intellij/importLog", new { message = "Importing with Json", started = true });

        public void Ends(string status = "SUCCESS", string tool = "json", string? message = null, string? folder = null) => Says("intellij/workspaceImportState",
            new { phase = "FINISHED", folders = new[] { new { folderUri = new Uri(folder ?? Folder).AbsoluteUri + "/", tool, status, message } } });

        /// <summary>A server that was started with revision 1 and has it.</summary>
        public static async Task<Server> StartedAsync(TimeSpan? longest = null)
        {
            Server server = new(longest);
            Task<KotlinApplied> first = server.StartAsync();
            server.Begins();
            server.Ends();
            Assert.Equal(KotlinApplied.InForce, await first);
            Assert.Equal((true, 1L, 0), (server.Model.IsCurrent, server.Model.InForce, server.Asked));
            return server;
        }
    }

    [Fact]
    public async Task AModelIsInForceOnceItsImportEndedAndItsRequestIsAnswered()
    {
        Server server = new();
        Task<KotlinApplied> first = server.StartAsync();
        // The end of an import that was not seen to begin, and of another folder's.
        server.Ends();
        server.Begins();
        server.Ends(folder: Path.GetFullPath("other"));
        Assert.Equal(KotlinApplied.Refused, await first);
        Assert.Contains("something else", server.Model.Problem, StringComparison.Ordinal);

        // The answer and the import's end, in either order.
        Task<KotlinApplied> second = server.ApplyAsync(2, Cancel);
        await server.AskedAsync(1);
        Assert.Null(server.Model.Problem);
        server.Answers(1);
        server.Begins();
        Assert.False(server.Model.IsCurrent);
        server.Ends();
        Assert.Equal(KotlinApplied.InForce, await second);
        Task<KotlinApplied> third = server.ApplyAsync(3, Cancel);
        await server.AskedAsync(2);
        server.Says("intellij/workspaceImportState", new { phase = "CANCELLED", folders = Array.Empty<object>() });
        server.Begins();
        server.Ends();
        Assert.Equal((false, false), (third.IsCompleted, server.Model.IsCurrent));
        server.Answers(2);
        Assert.Equal((KotlinApplied.InForce, 3L, true), (await third, server.Model.InForce, server.Model.IsCurrent));
        // An older one is asked for too late.
        Assert.Equal((KotlinApplied.Superseded, 2), (await server.ApplyAsync(2, Cancel), server.Asked));
        Assert.True(server.Model.IsCurrent);
    }

    /// <summary>Two asked for one after the other are read one after the other: whatever is said late of the first is no word of the second.</summary>
    [Fact]
    public async Task WhatIsSaidLateOfOneModelIsNotOfTheNext()
    {
        Server server = await Server.StartedAsync();
        Task<KotlinApplied> second = server.ApplyAsync(2, Cancel), third = server.ApplyAsync(3, Cancel);
        await server.AskedAsync(1);
        Assert.Equal((3L, false), (server.Model.Asked, server.Model.IsCurrent));
        // All of the second comes now, its beginning and end before its answer.
        server.Begins();
        server.Ends();
        Assert.False(second.IsCompleted);
        server.Answers(1);
        Assert.Equal(KotlinApplied.Superseded, await second);
        await server.AskedAsync(2);
        Assert.Equal((false, false, 0L), (third.IsCompleted, server.Model.IsCurrent, server.Model.InForce));
        // A second end of it, and an answer to the third, are not the third's import.
        server.Ends();
        server.Answers(2);
        server.Ends();
        Assert.False(third.IsCompleted);
        server.Begins();
        server.Ends();
        Assert.Equal((KotlinApplied.InForce, 3L), (await third, server.Model.InForce));
    }

    [Fact]
    public async Task TheOneThatWaitsGivesItsPlaceToTheNext()
    {
        Server server = await Server.StartedAsync();
        Task<KotlinApplied> second = server.ApplyAsync(2, Cancel), third = server.ApplyAsync(3, Cancel), fourth = server.ApplyAsync(4, Cancel);
        Assert.Equal(KotlinApplied.Superseded, await third);
        Assert.Equal((false, 1), (second.IsCompleted, server.Asked));
        server.Begins();
        // The first of them cannot be read: that is no problem of the last one's.
        server.Ends("FAILED", message: "Error parsing workspace.json");
        server.Answers(1);
        Assert.Equal((KotlinApplied.Superseded, null), (await second, server.Model.Problem));
        await server.AskedAsync(2);
        server.Answers(2);
        server.Begins();
        server.Ends();
        Assert.Equal((KotlinApplied.InForce, 4L), (await fourth, server.Model.InForce));
    }

    /// <summary>One given up is read all the same: the next is asked for once that has ended.</summary>
    [Fact]
    public async Task OneThatIsGivenUpIsWaitedForAllTheSame()
    {
        Server server = await Server.StartedAsync();
        using CancellationTokenSource stop = new(), other = new();
        Task<KotlinApplied> second = server.ApplyAsync(2, stop.Token);
        await server.AskedAsync(1);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        Task<KotlinApplied> third = server.ApplyAsync(3, other.Token), fourth = server.ApplyAsync(4, Cancel);
        Assert.Equal((KotlinApplied.Superseded, 1), (await third, server.Asked));
        server.Begins();
        server.Ends();
        await server.AskedAsync(2);
        Assert.False(server.Model.IsCurrent);
        // One that waits and is given up is never asked for, and what the server has is not known until another is.
        Task<KotlinApplied> fifth = server.ApplyAsync(5, other.Token);
        await other.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fifth);
        server.Answers(2);
        server.Begins();
        server.Ends();
        Assert.Equal((KotlinApplied.Superseded, false, 0L, 2), (await fourth, server.Model.IsCurrent, server.Model.InForce, server.Asked));
        Task<KotlinApplied> sixth = server.ApplyAsync(5, Cancel);
        await server.AskedAsync(3);
        server.Answers(3);
        server.Begins();
        server.Ends();
        Assert.Equal((KotlinApplied.InForce, 5L), (await sixth, server.Model.InForce));
    }

    [Fact]
    public async Task WhatTheServerCannotTakeIsAProblemInWordsWithoutASecret()
    {
        Server server = await Server.StartedAsync();
        async Task<string?> RefusedAsync(long revision, Action<int> says)
        {
            Task<KotlinApplied> asked = server.ApplyAsync(revision, Cancel);
            await server.AskedAsync((int)revision - 1);
            says((int)revision - 1);
            Assert.Equal((KotlinApplied.Refused, 0L, false), (await asked, server.Model.InForce, server.Model.IsCurrent));
            return server.Model.Problem;
        }
        Assert.Equal("The Kotlin language server could not read the project's model.", await RefusedAsync(2, at => { server.Begins(); server.Ends("FAILED", message: "Error at https://me:hunter2@host/x of it"); server.Answers(at); }));
        Assert.Contains("something else", await RefusedAsync(3, at => { server.Begins(); server.Ends(tool: "gradle"); server.Answers(at); }), StringComparison.Ordinal);
        Assert.Equal("The Kotlin language server found no model to read.", await RefusedAsync(4, at => { server.Ends("BLOCKED", message: "noProjectAtConfiguredPath"); server.Answers(at); }));
        Assert.Equal("The Kotlin language server did not take the project's model.", await RefusedAsync(5, at => server.Fails(at, "no such method")));
        Task<KotlinApplied> good = server.ApplyAsync(6, Cancel);
        await server.AskedAsync(5);
        server.Begins();
        server.Ends();
        server.Answers(5);
        Assert.Equal((KotlinApplied.InForce, null), (await good, server.Model.Problem));
        // It imports again with nobody asking, and loses it.
        server.Begins();
        server.Ends("FAILED", message: "gone");
        Assert.Equal((false, "The Kotlin language server could not read the project's model."), (server.Model.IsCurrent, server.Model.Problem));
    }

    /// <summary>Let go while it is asked for a model, it is not waited for any more; one that is not let go goes on being asked.</summary>
    [Fact]
    public async Task WhatIsStillAskedForIsGivenUpWithTheServer()
    {
        List<CancellationToken> asked = [];
        KotlinServerModel Asked() => new(Folder, async cancel =>
        {
            lock (asked) asked.Add(cancel);
            await new TaskCompletionSource().Task.WaitAsync(cancel);
        });
        KotlinServerModel gone = Asked(), stays = Asked();
        Task<KotlinApplied> first = gone.ApplyAsync(1, Cancel), second = stays.ApplyAsync(1, Cancel);
        await Wait.UntilAsync(() => { lock (asked) return asked.Count == 2; }, "both to be asked");
        gone.Close();
        Assert.Equal(KotlinApplied.Superseded, await first);
        Assert.Equal([true, false], asked.Select(one => one.IsCancellationRequested));
        Assert.False(second.IsCompleted);
        stays.Close();
    }

    /// <summary>From when its file is about to be another until it is asked for that, nothing it says tells which of the two it has.</summary>
    [Fact]
    public async Task WhatItReadsAsItsFileChangesTellsNothing()
    {
        Server server = await Server.StartedAsync();
        // The same file read again by itself.
        server.Begins();
        server.Ends();
        Assert.True(server.Model.IsCurrent);
        TaskCompletionSource<string> late = new();
        Task<(bool, string?)> asked = server.AskAsync(File, given => late.Task.WaitAsync(given), Cancel);
        server.Begins();
        server.Model.Changing();
        Assert.Equal((false, null), await asked);
        Assert.Equal((false, false), (server.Model.IsCurrent, server.Model.Shows(File, null)));
        server.Ends();
        server.Begins();
        server.Ends();
        server.Begins();
        Assert.False(server.Model.IsCurrent);
        Task<KotlinApplied> second = server.ApplyAsync(2, Cancel);
        await server.AskedAsync(1);
        server.Answers(1);
        // The end of the one that began before.
        server.Ends();
        Assert.False(second.IsCompleted);
        server.Begins();
        server.Ends();
        Assert.Equal((KotlinApplied.InForce, 2L), (await second, server.Model.InForce));
    }

    [Fact]
    public async Task AServerThatWasLetGoIsNotStarted()
    {
        Server server = new();
        server.Model.Close();
        Assert.Equal(KotlinApplied.Superseded, await server.StartAsync());
    }

    /// <summary>A server that never says how an import ended is given no other: a late word of that one would be taken for the next's.</summary>
    [Fact]
    public async Task AServerThatDoesNotSayIsAskedForNothingMore()
    {
        Server server = await Server.StartedAsync(TimeSpan.FromMilliseconds(200));
        Task<KotlinApplied> second = server.ApplyAsync(2, Cancel), third = server.ApplyAsync(3, Cancel);
        await server.AskedAsync(1);
        server.Answers(1);
        const string Silent = "The Kotlin language server did not say what became of the project's model. It has to be started again.";
        Assert.Equal((KotlinApplied.Refused, KotlinApplied.Refused, Silent), (await second, await third, server.Model.Problem));
        server.Begins();
        server.Ends();
        Assert.Equal((KotlinApplied.Refused, 1, Silent, false), (await server.ApplyAsync(4, Cancel), server.Asked, server.Model.Problem, server.Model.IsCurrent));
    }

    /// <summary>What became of a model is told by how its import ended, also where the request failed once that had begun.</summary>
    [Fact]
    public async Task ARequestThatFailedAsItsImportGoesOnTellsNothing()
    {
        Server server = await Server.StartedAsync();
        foreach ((int reload, string status, KotlinApplied how) in new[] { (1, "SUCCESS", KotlinApplied.InForce), (2, "FAILED", KotlinApplied.Refused) })
        {
            Task<KotlinApplied> next = server.ApplyAsync(reload + 1, Cancel);
            await server.AskedAsync(reload);
            server.Begins();
            server.Fails(reload, "internal error");
            await Assert.ThrowsAsync<TimeoutException>(() => next.WaitAsync(TimeSpan.FromMilliseconds(200), Cancel));
            server.Ends(status);
            Assert.Equal(how, await next);
        }
    }

    /// <summary>A request that had no answer in time, whose import begins later: the next is asked for once that has ended, or its beginning and end would be taken for the
    /// next one's, and the problems by the first be shown as those by the second.</summary>
    [Fact]
    public async Task ARequestWithNoAnswerInTimeIsWaitedFor()
    {
        Server server = await Server.StartedAsync();
        Task<KotlinApplied> second = server.ApplyAsync(2, Cancel);
        await server.AskedAsync(1);
        server.Fails(1, new TimeoutException("late"));
        Task<KotlinApplied> third = server.ApplyAsync(3, Cancel);
        await Assert.ThrowsAsync<TimeoutException>(() => second.WaitAsync(TimeSpan.FromMilliseconds(200), Cancel));
        Assert.Equal(1, server.Asked);
        server.Begins();
        server.Ends();
        Assert.Equal(KotlinApplied.Superseded, await second);
        await server.AskedAsync(2);
        Assert.False(server.Model.Shows(File, null));
        server.Answers(2);
        server.Begins();
        server.Ends();
        Assert.Equal((KotlinApplied.InForce, true), (await third, server.Model.Shows(File, null)));
    }

    /// <summary>What a server says of a file is shown where it is of the text the file has and of the model last asked for, as far as what it says can tell.</summary>
    [Fact]
    public async Task WhatIsOfAnotherModelOrAnotherTextIsNotShown()
    {
        Server server = new();
        Task<KotlinApplied> first = server.StartAsync();
        server.Model.Edited(File, 1);
        Assert.False(server.Model.Shows(File, 1));
        server.Begins();
        server.Ends();
        await first;
        Assert.Equal((true, false, false), (server.Model.Shows(File, 1), server.Model.Shows(File, null), server.Model.Shows(File, 2)));
        // A file the server was given no text of has no version.
        Assert.Equal((true, false), (server.Model.Shows(Path.GetFullPath("Other.kt"), null), server.Model.Shows(Path.GetFullPath("Other.kt"), 1)));
        server.Model.Edited(File, 2);
        Assert.Equal((false, true), (server.Model.Shows(File, 1), server.Model.Shows(File, 2)));

        Task<KotlinApplied> second = server.ApplyAsync(2, Cancel);
        Assert.False(server.Model.Shows(File, 2));
        await server.AskedAsync(1);
        server.Answers(1);
        server.Begins();
        // Between the import's beginning and its end the old model still answers.
        Assert.False(server.Model.Shows(File, 2));
        server.Ends();
        await second;
        // Said late, of the text before, it is told from what is new.
        Assert.False(server.Model.Shows(File, 1));
        // One of the model before that comes after the end of the import, of the same text, has nothing that tells it from one of the new. So it is not sure
        // (JvmLanguageClient asks the server then), as one of a text given since is.
        Assert.Equal((true, false), (server.Model.Shows(File, 2), server.Model.IsSure(File)));
        server.Model.Edited(File, 3);
        Assert.Equal((true, true), (server.Model.Shows(File, 3), server.Model.IsSure(File)));
        // Closed, it has no version.
        server.Model.Closed(File);
        Assert.Equal((false, true), (server.Model.Shows(File, 3), server.Model.Shows(File, null)));
        server.Model.Edited(File, 2);
        server.Model.Close();
        Assert.False(server.Model.Shows(File, 2));
    }

    [Fact]
    public async Task AQuestionIsGivenUpAsTheModelOrTheTextIsAnother()
    {
        Server server = await Server.StartedAsync();
        server.Model.Edited(File, 1);
        Task<(bool, string?)> AskAsync(TaskCompletionSource<string> answer, CancellationToken cancel) => server.AskAsync(File, given => answer.Task.WaitAsync(given), cancel);
        TaskCompletionSource<string> good = new(), text = new(), model = new(), stubborn = new(), mine = new();
        Task<(bool, string?)> asked = AskAsync(good, Cancel);
        good.SetResult("said");
        Assert.Equal((true, "said"), await asked);
        // Another text while it was asked.
        asked = AskAsync(text, Cancel);
        server.Model.Edited(File, 2);
        text.SetResult("of the first text");
        Assert.Equal((false, null), await asked);
        // Another model: the request is cancelled, and the answer of one that cannot be is dropped.
        asked = AskAsync(model, Cancel);
        Task<(bool, string?)> late = server.AskAsync(File, _ => stubborn.Task, Cancel);
        Task<KotlinApplied> second = server.ApplyAsync(2, Cancel);
        Assert.Equal((false, null), await asked);
        // Nothing is asked while there is no model to answer by.
        Assert.Equal((false, null), await server.AskAsync<string>(File, _ => throw new InvalidOperationException("asked"), Cancel));
        await server.AskedAsync(1);
        server.Answers(1);
        server.Begins();
        server.Ends();
        await second;
        stubborn.SetResult("of the first model");
        Assert.Equal((false, null), await late);
        // The caller's own giving up is the caller's.
        using CancellationTokenSource stop = new();
        asked = AskAsync(mine, stop.Token);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
    }

    [Fact]
    public async Task AServerThatIsLetGoEndsWhatWaitsForIt()
    {
        Server server = await Server.StartedAsync();
        Task<KotlinApplied> second = server.ApplyAsync(2, Cancel), third = server.ApplyAsync(3, Cancel);
        server.Model.Close();
        Assert.Equal((KotlinApplied.Superseded, KotlinApplied.Superseded, KotlinApplied.Superseded), (await second, await third, await server.ApplyAsync(4, Cancel)));
        Assert.Equal((false, 0L), (server.Model.IsCurrent, server.Model.InForce));
    }
}
