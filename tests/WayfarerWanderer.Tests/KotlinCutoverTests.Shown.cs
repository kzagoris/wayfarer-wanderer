using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What the window says of the Kotlin server's model, and what becomes of a start or a reload that cannot be finished.</summary>
public sealed partial class KotlinCutoverTests
{
    private static KotlinGap Gap(string module, KotlinLeftOut? why, string? of = null, params string[] others) =>
        new(TestKeys.Module(module), of, "words of its own") { LeavesOut = why, Others = [.. others.Select(TestKeys.Module)] };

    [Fact]
    public void WhatIsLeftOutIsNamedByModuleAndBounded()
    {
        Assert.Null(KotlinLeftOutWords.Of([]));
        // A small one names no module.
        Assert.Null(KotlinLeftOutWords.Of([Gap("whole", null)]));
        string path = TestKeys.Module("a").Path;
        string words = KotlinLeftOutWords.Of([Gap("whole", null), Gap("a", KotlinLeftOut.NativeAlone, "iosMain"), Gap("a", KotlinLeftOut.NotRead), Gap("b", KotlinLeftOut.NoVariant, null, "c")])!;
        Assert.Equal($"The Kotlin language server does not have all of the Kotlin of {path} (iosMain is for Kotlin/Native alone), {TestKeys.Module("b").Path} (no Android variant is selected), {TestKeys.Module("c").Path} (no Android variant is selected).", words);
        string many = KotlinLeftOutWords.Of([.. Enumerable.Range(0, 300).Select(at => Gap(new string('m', 200) + at, at % 2 == 0 ? KotlinLeftOut.NoKnownTarget : KotlinLeftOut.NotRead, "main"))])!;
        Assert.EndsWith(", and 297 more.", many, StringComparison.Ordinal);
        Assert.InRange(many.Length, 1, 700);
    }

    private static WorkspaceSnapshot Unread(WorkspaceSnapshot made) =>
        made with { Modules = [.. made.Modules, Beside(made, new JvmPlatforms([], [], []) { Problems = ["the target jvm could not be read"] })] };

    /// <summary>A module more, which has nothing but these.</summary>
    private static JvmModule Beside(WorkspaceSnapshot made, JvmPlatforms platforms) =>
        made.Modules[0] with { Id = "other", Name = "other", Key = TestKeys.Module("other"), Root = Path.Combine(made.Root, "other"), SourceSets = [], Compilations = [], Platforms = platforms };

    /// <summary>Said once, not again at a reload that leaves out the same, kept in the tip meanwhile, and gone with the model that leaves out nothing.</summary>
    [AvaloniaFact]
    public async Task WhatTheModelLeavesOutIsSaidOnce()
    {
        await using Setting on = new();
        on.Models.Answers.As = Unread;
        await on.OpenAsync("one");
        await on.AskAsync();
        const string words = "The Kotlin language server does not have all of the Kotlin of ";
        await Wait.UntilAsync(() => on.Window.StatusText?.StartsWith(words, StringComparison.Ordinal) == true, "what is left out", now: () => $"{on.Window.StatusText} {on.Window.LanguageTip}", cancel: Cancel);
        Assert.Contains("(what it is compiled for could not be read)", on.Window.StatusText, StringComparison.Ordinal);
        on.Window.StatusText = "something newer";
        await on.ImportAsync("two");
        await on.HasAsync("two", "the next model");
        await Wait.UntilAsync(() => on.Window.LanguageTip?.Contains(words, StringComparison.Ordinal) == true, "the tip to keep it", now: () => on.Window.LanguageTip ?? "", cancel: Cancel);
        Assert.DoesNotContain(words, on.Window.StatusText ?? "", StringComparison.Ordinal);
        on.Models.Answers.As = made => made;
        await on.ImportAsync("three");
        await on.HasAsync("three", "the whole model");
        await Wait.UntilAsync(() => on.Window.LanguageTip?.Contains(words, StringComparison.Ordinal) == false, "nothing to be left out", now: () => on.Window.LanguageTip ?? "", cancel: Cancel);
        // Another folder says nothing of this one.
        on.Models.Answers.As = Unread;
        await on.ImportAsync("four");
        await Wait.UntilAsync(() => on.Window.StatusText?.StartsWith(words, StringComparison.Ordinal) == true, "it to be said again", cancel: Cancel);
        on.Models.Answers.As = made => made;
        string other = TestFolders.Create("wayfarer-cutover-other-");
        await on.Window.OpenWorkspaceAsync(other, Cancel);
        Assert.DoesNotContain(words, $"{on.Window.StatusText} {on.Window.LanguageTip}", StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task AFailedImportIsShownOfTheServerThatKeepsTheModelBefore()
    {
        await using Setting on = new();
        await on.OpenAsync("good");
        await on.AskAsync();
        await Wait.UntilAsync(() => on.State == "Kotlin", "the server to be ready", now: () => on.State ?? "", cancel: Cancel);
        on.Models.Before = () => throw new InvalidDataException("bad build");
        await Record.ExceptionAsync(() => on.ImportAsync("worse"));
        await Wait.UntilAsync(() => on.State == "Kotlin · Out of date", "the older model to be told", now: () => $"{on.State} {on.Window.LanguageTip}", cancel: Cancel);
        Assert.Contains("The project's last import failed", on.Window.LanguageTip, StringComparison.Ordinal);
        Assert.Equal("good", on.Stand.Has);
        on.Models.Before = () => Task.CompletedTask;
        await on.ImportAsync("better");
        await on.HasAsync("better", "the next model");
        await Wait.UntilAsync(() => on.State == "Kotlin", "nothing more to be said", now: () => $"{on.State} {on.Window.LanguageTip}", cancel: Cancel);
    }

    /// <summary>A build file made wrong is read by itself, and what comes of it is shown of the server: it is no error of the IDE's, which would fail this test.</summary>
    [AvaloniaFact]
    public async Task ABuildFileThatIsWrongIsNoErrorOfTheIdes()
    {
        await using Setting on = new();
        await on.OpenAsync("good");
        await on.AskAsync();
        await Wait.UntilAsync(() => on.State == "Kotlin", "the server to be ready", now: () => on.State ?? "", cancel: Cancel);
        int asked = 0;
        on.Models.Before = () =>
        {
            asked++;
            throw new ProjectHostFailed("bad build");
        };
        await File.WriteAllTextAsync(Directory.EnumerateFiles(on.Root).Single(), "wrong", Cancel);
        await Wait.UntilAsync(() => on.State == "Kotlin · Out of date", "the older model to be told", now: () => $"{asked} {on.State} {on.Window.LanguageTip}", cancel: Cancel);
        Assert.Equal((1, "good"), (asked, on.Stand.Has));
    }

    /// <summary>A server that says nothing of a model is replaced once; the new one, as silent, is not.</summary>
    [AvaloniaFact]
    public async Task ASilentServerIsReplacedOnce()
    {
        await using Setting on = new();
        on.Window.KotlinModelOptions = new(TimeSpan.FromMilliseconds(500));
        on.Stand.IsSilentOn = libraries => libraries == "silent";
        await on.OpenAsync("good");
        await on.AskAsync();
        await on.HasAsync("good", "the server to start");
        await on.ImportAsync("silent");
        await Wait.UntilAsync(() => on.Stand.Count == 2 && on.State == "Kotlin · No model", "one new server that has no model either", now: () => $"{on.Stand.Count} {on.State}", cancel: Cancel);
        Assert.True(on.Stand.Server(0).HasExited);
        await Wait.ForAsync(TimeSpan.FromSeconds(1.5), "no third server to start", Cancel);
        Assert.Equal((2, 1), (on.Stand.Count, on.Stand.Options(1).Length));
        await on.ImportAsync("better");
        await on.HasAsync("better", "the next good model");
        await Wait.UntilAsync(() => on.State == "Kotlin", "the server to be ready", now: () => on.State ?? "", cancel: Cancel);
        Assert.InRange(on.Stand.Count, 2, 3);
    }

    /// <summary>Once for each time the project is read: read again to the very model there was, a silent server is replaced once more, and no other after that.</summary>
    [AvaloniaFact]
    public async Task ASilentServerIsReplacedAgainOnceTheSameModelIsRead()
    {
        await using Setting on = new();
        on.Window.KotlinModelOptions = new(TimeSpan.FromMilliseconds(500));
        on.Stand.IsSilentOn = libraries => libraries == "silent";
        await on.OpenAsync("silent");
        await on.AskAsync();
        await Wait.UntilAsync(() => on.Stand.Count == 2 && on.State == "Kotlin · No model", "one new server that has no model either", now: () => $"{on.Stand.Count} {on.State}", cancel: Cancel);
        WorkspaceSnapshot model = on.Window.Session!.Snapshot!;
        await on.ImportAsync("silent");
        Assert.Same(model, on.Window.Session!.Snapshot);
        await Wait.UntilAsync(() => on.Stand.Count == 3 && on.State == "Kotlin · No model", "one more for the project read again", now: () => $"{on.Stand.Count} {on.State}", cancel: Cancel);
        await Wait.ForAsync(TimeSpan.FromSeconds(1.5), "no fourth server to start", Cancel);
        Assert.Equal(3, on.Stand.Count);
    }

    /// <summary>The very first server says nothing of its model: nobody waits for that by then, and it is replaced all the same, once. Then the state says so, and the next good model allows one more.</summary>
    [AvaloniaFact]
    public async Task AServerThatIsSilentFromItsStartIsReplacedOnce()
    {
        await using Setting on = new();
        on.Window.KotlinModelOptions = new(TimeSpan.FromMilliseconds(500));
        on.Stand.IsSilentOn = libraries => libraries.StartsWith("silent", StringComparison.Ordinal);
        await on.OpenAsync("silent");
        await on.AskAsync();
        await Wait.UntilAsync(() => on.Stand.Count == 2 && on.State == "Kotlin · No model", "one new server that has no model either", now: () => $"{on.Stand.Count} {on.State}", cancel: Cancel);
        await Wait.ForAsync(TimeSpan.FromSeconds(1.5), "no third server to start", Cancel);
        Assert.Equal((2, true, "Kotlin · No model"), (on.Stand.Count, on.Stand.Server(0).HasExited, on.State));
        Assert.Contains("did not say what became of the project's model", on.Window.LanguageTip, StringComparison.Ordinal);
        await on.ImportAsync("good");
        await on.HasAsync("good", "the next good model");
        await Wait.UntilAsync(() => on.State == "Kotlin", "the server to be ready", now: () => on.State ?? "", cancel: Cancel);
        Assert.Equal(3, on.Stand.Count);
        await on.ImportAsync("silent2");
        await Wait.UntilAsync(() => on.Stand.Count == 4 && on.State == "Kotlin · No model", "one more", now: () => $"{on.Stand.Count} {on.State}", cancel: Cancel);
        await Wait.ForAsync(TimeSpan.FromSeconds(1.5), "no fifth server to start", Cancel);
        Assert.Equal(4, on.Stand.Count);
    }

    /// <summary>The project is read again as a start is failing by the one before, and the window has heard of that by then: the newer one is tried, and no other after it.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AModelThatComesAsAStartFailsIsTried(bool isGood)
    {
        await using Setting on = new();
        string models = TestFolders.Create("wayfarer-cutover-models-");
        on.Window.KotlinModelOptions = new(Parent: models);
        await on.OpenAsync("bad");
        WorkspaceSnapshot first = on.Window.Session!.Snapshot!;
        // A fast write can complete inline and put Connecting on the UI thread, which the reimport needs.
        // Hold the write until the initial request has yielded, then pause the connector while the UI imports.
        TaskCompletionSource write = new(TaskCreationOptions.RunContinuationsAsynchronously);
        on.Window.LanguageSession.KotlinModel.Writing = () => write.Task;
        TaskCompletionSource connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim resume = new();
        // The file goes as the server's process is there and is about to be told of it.
        on.Stand.Connecting = at =>
        {
            if (at > 0 && isGood) return;
            foreach (string file in Directory.GetFiles(models, "workspace.json", SearchOption.AllDirectories)) File.Delete(file);
            if (at > 0) return;
            connected.SetResult();
            Assert.True(resume.Wait(TimeSpan.FromSeconds(20), Cancel));
        };
        Task<JvmLanguageClient> starting = on.AskAsync();
        write.SetResult();
        try
        {
            await connected.Task.WaitAsync(TimeSpan.FromSeconds(20), Cancel);
            await on.ImportAsync("better");
            Assert.NotNull(on.Window.Session.Snapshot);
            Assert.NotSame(first, on.Window.Session.Snapshot);
            Assert.False(on.Window.Session.IsImporting);
        }
        finally { resume.Set(); }
        KotlinAnswerNotCurrentException none = await Assert.ThrowsAsync<KotlinAnswerNotCurrentException>(() => starting);
        Assert.Same(first, none.Of);
        await Wait.UntilAsync(() => on.Stand.Count == 2, "the newer one to be tried", cancel: Cancel);
        if (isGood) await on.HasAsync("better", "the server to start by itself");
        await Wait.ForAsync(TimeSpan.FromSeconds(1), "no other to be tried", Cancel);
        await Wait.UntilAsync(() => on.State == (isGood ? "Kotlin" : "Kotlin · No model"), "how it stands", now: () => on.State ?? "", cancel: Cancel);
        Assert.Equal(2, on.Stand.Count);
    }

    [AvaloniaFact]
    public async Task AModelThatCannotBeWrittenStartsNoServerAndTheNextDoes()
    {
        await using Setting on = new();
        string parent = Path.Combine(TestFolders.Create("wayfarer-cutover-models-"), "taken");
        await File.WriteAllTextAsync(parent, "a file where the folder is to be", Cancel);
        on.Window.KotlinModelOptions = new(Parent: parent);
        await on.OpenAsync("good");
        Assert.StartsWith("The Kotlin server's workspace could not be written: ", (await Assert.ThrowsAsync<KotlinAnswerNotCurrentException>(on.AskAsync)).Message, StringComparison.Ordinal);
        await Wait.UntilAsync(() => on.State == "Kotlin · No model", "the reason to be shown", now: () => on.State ?? "", cancel: Cancel);
        Assert.Contains("could not be written", on.Window.LanguageTip, StringComparison.Ordinal);
        Assert.Equal(0, on.Stand.Count);
        File.Delete(parent);
        await on.ImportAsync("better");
        await on.HasAsync("better", "the server to start by itself");
        Assert.Equal((1, 1), (on.Stand.Count, on.Stand.Options(0).Length));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStartThatWaitsForTheImportEndsWithTheFolder(bool leaves)
    {
        await using Setting on = new();
        await on.OpenAsync("old");
        TaskCompletionSource read = new();
        on.Models.Before = () => read.Task;
        UnawaitedWork.Observe(on.ImportAsync("new"));
        await Wait.UntilAsync(() => on.Window.Session!.IsImporting, "the import", cancel: Cancel);
        Task<JvmLanguageClient> asked = on.AskAsync();
        await Wait.UntilAsync(() => on.State == "Kotlin · Starting…", "the start to be shown", now: () => on.State ?? "", cancel: Cancel);
        if (leaves)
        {
            await on.Window.OpenWorkspaceAsync(TestFolders.Create("wayfarer-cutover-other-"), Cancel);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
        }
        read.SetResult();
        if (!leaves) await asked;
        Assert.Equal(leaves ? 0 : 1, on.Stand.Count);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TrustTakenBackDuringAReloadEndsIt(bool isTakenBack)
    {
        await using Setting on = new();
        await on.OpenAsync("good");
        await on.AskAsync();
        await on.HasAsync("good", "the server to start");
        string folder = KotlinStandIn.FolderIn(on.Stand.Options(0)[0])!;
        TaskCompletionSource held = new();
        on.Stand.Reloading = () => held.Task;
        await on.ImportAsync("better");
        await Wait.UntilAsync(() => on.Stand.Options(0).Length == 2, "the reload to be asked for", cancel: Cancel);
        UnawaitedWork.Observe(on.ImportAsync("newest"));
        await Wait.UntilAsync(() => on.Window.Session is { IsImporting: false }, "the import to end", cancel: Cancel);
        if (isTakenBack) WorkspaceTrust.TakeBack(on.Root);
        held.SetResult();
        if (isTakenBack) await Wait.UntilAsync(() => !File.Exists(Path.Combine(folder, "workspace.json")) && on.Window.LanguageSession.KotlinState is not { IsWorking: true }, "the file to go", now: () => $"{on.Window.LanguageSession.KotlinState} {on.Stand.Options(0).Length} {File.Exists(Path.Combine(folder, "workspace.json"))}", cancel: Cancel);
        else await on.HasAsync("newest", "the newest model");
        Assert.Equal(isTakenBack ? 2 : 3, on.Stand.Options(0).Length);
        Assert.Equal((1, !isTakenBack), (on.Stand.Count, File.Exists(Path.Combine(folder, "workspace.json"))));
    }
}
