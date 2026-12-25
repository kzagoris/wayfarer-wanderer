using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

// The Kotlin server's file of several owners (KotlinWorkspaceExport), of what their sessions hold.
public sealed partial class LinkedWorkspaceTests
{
    /// <summary>The answer for a folder, its <c>core</c> compiled of Kotlin with one library of the folder's.</summary>
    internal static WorkspaceCandidate KotlinAnswer(Asked asked, string library, bool hasGroovy = false, string file = "pom.xml")
    {
        WorkspaceSnapshot made = Answer(asked, file: file).Snapshot;
        JvmModule core = made.Modules[0];
        JvmSourceSet main = core.SourceSets[0] with { CompileClasspath = [new(Path.Combine(made.Root, library + ".jar"), $"g:{library}:1", null)], Languages = hasGroovy ? [new("groovy", [Path.Combine(core.Root, "groovy")], null)] : [] };
        return new(made with { Modules = [core with { SourceSets = [main], Compilations = [UnlinkedKotlinModelTests.Compile(main, new() { PluginVersion = "2.4.20", JvmTarget = "17" })] }] });
    }

    private static string[] Names(KotlinWorkspaceExport export, string of) =>
        [.. JsonDocument.Parse(File.ReadAllText(export.File)).RootElement.GetProperty(of).EnumerateArray().Select(one => one.GetProperty("name").GetString()!)];

    /// <summary>What a link's library is called: by its file too, whatever the others have.</summary>
    private string Its(string build, string library) =>
        $"g:{library}:1~{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.Combine(LinkAdmission.Folder(In(build)), library + ".jar"))))[..8]}";

    private static IEnumerable<string> Words(JsonElement of) => of.ValueKind switch
    {
        JsonValueKind.Object => of.EnumerateObject().SelectMany(one => Words(one.Value)),
        JsonValueKind.Array => of.EnumerateArray().SelectMany(Words),
        JsonValueKind.String => [of.GetString()!],
        _ => [],
    };

    private async Task<LinkedImports> KotlinAsync(bool hasGroovy = false)
    {
        LinkedImports imports = Imports();
        Task<WorkspaceSnapshot?> opening = imports.OpenAsync(Cancel);
        Asked asked = await NextAsync(root);
        asked.Answer(KotlinAnswer(asked, "own", hasGroovy));
        Assert.NotNull(await opening.WaitAsync(Soon, Cancel));
        await LinkAsync(imports, In("a"), one => KotlinAnswer(one, "a", hasGroovy));
        await LinkAsync(imports, In("b"), one => KotlinAnswer(one, "b", hasGroovy));
        return imports;
    }

    [Fact]
    public async Task TheKotlinFileIsOneOfAllOwnersAndNamesNothingOutsideThem()
    {
        LinkedImports imports = await KotlinAsync();
        using KotlinWorkspaceExport export = new(root, Path.Combine(state, "exports"));
        KotlinWritten written = await export.WriteAsync(imports.Hold()!, cancel: Cancel);
        Assert.True(written.Written, written.Why);
        Assert.Equal(["core.main", "core.main@a", "core.main@b"], Names(export, "modules"));
        Assert.Equal(["g:own:1", Its("a", "a"), Its("b", "b")], Names(export, "libraries"));
        Assert.Equal([export.File], Directory.GetFiles(export.Folder));
        string[] places = [.. Words(JsonDocument.Parse(await File.ReadAllTextAsync(export.File, Cancel)).RootElement).Where(Path.IsPathFullyQualified)];
        Assert.InRange(places.Length, 3, 100);
        Assert.All(places, place => Assert.True(PathNames.Within(Path.GetFullPath(place), LinkAdmission.Folder(root)), place));

        // Another folder's is none of this one's.
        using KotlinWorkspaceExport other = new(In("a"), Path.Combine(state, "exports"));
        KotlinWritten refused = await other.WriteAsync(imports.Hold()!, cancel: Cancel);
        Assert.Equal((false, "The model is another project's."), (refused.Written, refused.Why));

        // With no build of its own any more the folder has its links' alone, called as they were, in the same file.
        File.Delete(In("pom.xml"));
        Assert.Null(await imports.ImportAsync(Cancel));
        Assert.True(imports.IsContainer && KotlinModelRoute.Of(imports).IsGiven);
        Assert.True((await export.WriteAsync(imports.Hold()!, cancel: Cancel)).Written);
        Assert.Equal(["core.main@a", "core.main@b"], Names(export, "modules"));
        Assert.Equal([Its("a", "a"), Its("b", "b")], Names(export, "libraries"));
    }

    /// <summary>Whether an owner goes or has another model as the file is about to be put there, the last good one stands; the next hold's takes its place.</summary>
    [Theory]
    [InlineData("unlinked")]
    [InlineData("accepted")]
    [InlineData("health")]
    public async Task AKotlinFileIsPutThereOnlyWhileEveryOwnerStands(string what)
    {
        LinkedImports imports = await KotlinAsync();
        using KotlinWorkspaceExport export = new(root, Path.Combine(state, "exports"));
        Assert.True((await export.WriteAsync(imports.Hold()!, cancel: Cancel)).Written);
        string good = export.Print()!;
        TaskCompletionSource replacing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim done = new();
        export.Replacing = _ => { replacing.TrySetResult(); done.Wait(Soon, Cancel); };
        Task<KotlinWritten> writing = export.WriteAsync(imports.Hold()!, cancel: Cancel);
        await replacing.Task.WaitAsync(Soon, Cancel);
        if (what == "unlinked") Assert.Null(await imports.UnlinkAsync(Kept(imports, In("a")), Cancel).WaitAsync(Soon, Cancel));
        else await ReloadAsync(imports, In("a"), asked => { if (what == "accepted") asked.Answer(KotlinAnswer(asked, "newer")); else asked.Fail(new InvalidDataException("no")); });
        done.Set();
        KotlinWritten written = await writing.WaitAsync(Soon, Cancel);
        Assert.Equal(what == "health" ? (true, null) : (false, "A newer model of the project took its place."), (written.Written, written.Why));
        Assert.Equal(good, export.Print());
        Assert.Equal([export.File], Directory.GetFiles(export.Folder).Where(file => written.Written == false || file == export.File));
        export.Replacing = null;
        Assert.True((await export.WriteAsync(imports.Hold()!, cancel: Cancel)).Written);
        Assert.Equal(what switch { "unlinked" => ["g:own:1", Its("b", "b")], "accepted" => ["g:own:1", Its("a", "newer"), Its("b", "b")], _ => ["g:own:1", Its("a", "a"), Its("b", "b")] }, Names(export, "libraries"));
        Assert.Equal(what == "unlinked" ? ["core.main", "core.main@b"] : ["core.main", "core.main@a", "core.main@b"], Names(export, "modules"));
    }

    /// <summary>The classes compiled of a build's Java reach that build's module alone, though another has one of the same name.</summary>
    [Fact]
    public async Task TheFoldersOfCompiledClassesReachTheirOwnBuildsModule()
    {
        LinkedImports imports = await KotlinAsync(hasGroovy: true);
        using KotlinWorkspaceExport export = new(root, Path.Combine(state, "exports"));
        foreach (string build in new[] { "a", "b" })
        {
            string classes = Directory.CreateDirectory(In(build, "bridged-" + build)).FullName;
            JvmSourceSetKey of = imports.View.Slices.Single(slice => PathNames.Same(slice.Root, LinkAdmission.Folder(In(build)))).Snapshot!.Modules[0].SourceSets[0].Key;
            Assert.True((await export.WriteAsync(imports.Hold()!, new Dictionary<JvmSourceSetKey, string> { [of] = classes }, cancel: Cancel)).Written);
            using JsonDocument file = JsonDocument.Parse(await File.ReadAllTextAsync(export.File, Cancel));
            string[] libraries = [.. file.RootElement.GetProperty("libraries").EnumerateArray().Where(one => one.GetRawText().Contains("bridged-" + build, StringComparison.Ordinal)).Select(one => one.GetProperty("name").GetString()!)];
            Assert.Equal(["core.main@" + build], file.RootElement.GetProperty("modules").EnumerateArray().Where(module => Words(module).Any(word => word.Contains("bridged-" + build, StringComparison.Ordinal) || libraries.Contains(word)))
                .Select(module => module.GetProperty("name").GetString()!));
        }
    }

    /// <summary>With no link the workspace's hold writes what the opened session's own does.</summary>
    [Fact]
    public async Task WithNoLinkTheKotlinFileIsTheOpenedSessions()
    {
        LinkedImports imports = Imports();
        Task<WorkspaceSnapshot?> opening = imports.OpenAsync(Cancel);
        Asked asked = await NextAsync(root);
        asked.Answer(KotlinAnswer(asked, "own"));
        Assert.NotNull(await opening.WaitAsync(Soon, Cancel));
        using KotlinWorkspaceExport export = new(root, Path.Combine(state, "exports"));
        Assert.True((await export.WriteAsync(imports.Own.Hold()!, cancel: Cancel)).Written);
        string own = export.Print()!;
        Assert.Equal(["core.main"], Names(export, "modules"));
        Assert.True((await export.WriteAsync(imports.Hold()!, cancel: Cancel)).Written);
        Assert.Equal(own, export.Print());
        Assert.True(KotlinModelRoute.Of(imports).IsGiven);
    }
}
