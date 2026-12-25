using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

// With builds linked in the open folder: what the window gives the Kotlin server as they come, go and are read again, and what it says it leaves out.
public sealed partial class KotlinCutoverTests
{
    private static async Task LinkAsync(Setting on, string link)
    {
        LinkedImports linked = on.Window.Session!.Linked;
        Assert.Null((await linked.LinkAsync(Path.Combine(on.Root, link), null, Cancel)).Refusal?.Reason);
        await Wait.UntilAsync(() => linked.Builds.Any(build => Path.GetFileName(build.Snapshot.Root) == link), link + " to be read",
            now: () => string.Join("; ", linked.View.Slices.Select(slice => $"{slice.Root} {slice.Health}")), cancel: Cancel);
    }

    /// <summary>Opens a file of the folder's own module, and asks for its server.</summary>
    private static Task<JvmLanguageClient> AskOfCoreAsync(Setting on)
    {
        string file = Path.Combine(on.Root, "core", "src", "Main.kt");
        File.WriteAllText(file, "fun main() {}\n");
        on.Window.OpenSource(file);
        return on.Window.LanguageSession.ClientAsync(file, Cancel);
    }

    private static KeptLink Kept(Setting on, string link) => on.Window.Session!.Linked.Links.Single(kept => Path.GetFileName(kept.Build!.Root) == link);

    private static async Task UnlinkAsync(Setting on, string link) => Assert.Null(await on.Window.Session!.Linked.UnlinkAsync(Kept(on, link), Cancel));

    private static Task TipAsync(Setting on, string words, bool isThere = true) =>
        Wait.UntilAsync(() => on.Window.LanguageTip.Contains(words, StringComparison.Ordinal) == isThere, $"the tip {(isThere ? "" : "not ")}to say: {words}", now: () => $"{on.State} {on.Window.LanguageTip}", cancel: Cancel);

    /// <summary>Each build that comes, is another or goes is given once to the one server; one read again in vain is not; and the tip says whose Kotlin is left out for as long as it is.</summary>
    [AvaloniaFact]
    public async Task TheKotlinServerIsGivenEachChangeOfALinkOnce()
    {
        await using Setting on = new(null);
        LinkedKotlinServerTests.Builds builds = new();
        (on.Window.WorkspaceImporter, on.Window.WorkspaceCache) = (() => builds, Path.Combine(TestFolders.Create("wayfarer-cutover-links-"), WorkspaceModelCache.FileName));
        builds.Put(on.Root, "mine");
        builds.Put(Path.Combine(on.Root, "a"), "a", "settings.gradle");
        builds.Put(Path.Combine(on.Root, "tools"), "tools", ofIntelliJ: true);
        await on.Window.OpenWorkspaceAsync(on.Root, Cancel);
        JvmLanguageClient client = await AskOfCoreAsync(on);
        int given = 0;
        async Task GivenAsync(string has, string what)
        {
            given++;
            await Wait.UntilAsync(() => on.Stand.Options(0).Length >= given, what, now: () => $"{on.Stand.Options(0).Length} {on.Stand.Has} {on.State}", cancel: Cancel);
            await on.HasAsync(has, what);
            Assert.Equal((given, 1, false), (on.Stand.Options(0).Length, on.Stand.Count, client.HasExited));
        }
        await GivenAsync("mine", "the start");
        await LinkAsync(on, "a");
        await GivenAsync("mine,a", "the link that came");
        builds.Failing = LinkAdmission.Folder(Path.Combine(on.Root, "a"));
        await on.Window.Session!.Linked.ReloadAsync(Kept(on, "a"), Cancel);
        await Wait.UntilAsync(() => on.Window.Session.Linked.View.Slices.Any(slice => slice.Health.State != SliceState.Current), "the reload to have failed", cancel: Cancel);
        builds.Failing = null;
        builds.Put(Path.Combine(on.Root, "a"), "newer", "settings.gradle");
        await on.Window.Session.Linked.ReloadAsync(Kept(on, "a"), Cancel);
        await GivenAsync("mine,newer", "the link that is another, and not the reload in vain");
        const string left = "The Kotlin language server does not have all of the Kotlin of the build in tools (IntelliJ builds it itself).";
        Assert.DoesNotContain("tools", on.Window.LanguageTip, StringComparison.Ordinal);
        await LinkAsync(on, "tools");
        await GivenAsync("mine,newer", "the link of IntelliJ's");
        await TipAsync(on, left);
        await UnlinkAsync(on, "a");
        await GivenAsync("mine", "the link that went");
        await TipAsync(on, left);
        await UnlinkAsync(on, "tools");
        await GivenAsync("mine", "the last link that went");
        await TipAsync(on, "tools", isThere: false);
        Assert.Equal("Kotlin", on.State);
    }

    /// <summary>A folder IntelliJ builds, with a Gradle link: the server reads the folder itself and is told nothing of the link, which the tip says for as long as it is there; the link's Java is known.</summary>
    [AvaloniaFact]
    public async Task ALinkInAFolderIntelliJBuildsIsSaidToBeLeftOutOfKotlinAlone()
    {
        await using Setting on = new(null);
        LinkedKotlinServerTests.Builds builds = new();
        (on.Window.WorkspaceImporter, on.Window.WorkspaceCache) = (() => builds, Path.Combine(TestFolders.Create("wayfarer-cutover-links-"), WorkspaceModelCache.FileName));
        builds.Put(on.Root, "mine", ofIntelliJ: true);
        builds.Put(Path.Combine(on.Root, "a"), "a", "settings.gradle");
        await on.Window.OpenWorkspaceAsync(on.Root, Cancel);
        await AskOfCoreAsync(on);
        await on.HasAsync("own", "the server to import by itself");
        await Wait.UntilAsync(() => on.State == "Kotlin", "the server to be ready", now: () => on.State ?? "", cancel: Cancel);
        const string itself = "It reads this project itself: Wayfarer does not have all that IntelliJ's own build tells the Kotlin compiler.", left = "The Kotlin language server does not have the Kotlin of the linked build a";
        await TipAsync(on, itself);
        Assert.DoesNotContain(left, on.Window.LanguageTip, StringComparison.Ordinal);
        await LinkAsync(on, "a");
        await TipAsync(on, left);
        Assert.Contains(itself, on.Window.LanguageTip, StringComparison.Ordinal);
        Assert.Equal(("Kotlin", 1, 1, null), (on.State, on.Stand.Count, on.Stand.Options(0).Length, on.Window.LanguageSession.KotlinState));
        await using (LinkedJavaServerTests.Server java = new(on.Root))
        {
            await java.Client.ReloadModelAsync(on.Window.Session!.Linked.JavaModels!, Cancel);
            Assert.Equal(["core.main", "core.main@a"], java.Names);
        }
        await UnlinkAsync(on, "a");
        await TipAsync(on, left, isThere: false);
        await TipAsync(on, itself);
    }
}
