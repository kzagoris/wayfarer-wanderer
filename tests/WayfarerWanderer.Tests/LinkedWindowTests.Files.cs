using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What the window says and asks of a file in a linked build: by the model of that build, whether or not the opened folder has one of its own.</summary>
public sealed partial class LinkedWindowTests
{
    private string Put(string text, params string[] parts)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(In(parts))!);
        File.WriteAllText(In(parts), text);
        return In(parts);
    }

    /// <summary>A source file its build has is not said to be in none, and one that it has not is.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ASourceOfALinkIsInItsBuild(bool own) => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own, "desktop", "server");
        TestLanguageSession.Install(Window, root);
        foreach (string folder in new[] { "desktop", "server" })
        {
            Window.OpenSource(Main(folder));
            Assert.Equal((folder, "Java"), (folder, Window.LanguageShown));
            Window.OpenSource(Put("class Out { }", folder, "core", "notes", "Out.java"));
            Assert.Equal((folder, "Java · Not in the build"), (folder, Window.LanguageShown));
            Assert.Contains("is in no source folder of the build", Window.LanguageTip, StringComparison.Ordinal);
        }
    });

    /// <summary>Find in Files offers the modules of every build, those of one name by their labels; with no link those of the folder by their plain names.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public Task FindInFilesOffersTheModulesOfEveryBuild(bool own) => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own, "desktop", "server");
        string[] folders = own ? [".", "desktop", "server"] : ["desktop", "server"];
        Assert.Equal(folders.Select(folder => (folder == "." ? $"core ({Path.GetFileName(root)})" : $"core ({folder})", In(folder, "core"))).Order(),
            Window.Modules().Where(module => module.Name.StartsWith("core", StringComparison.Ordinal)).Select(module => (module.Name, module.Folder)).Order());
        foreach (string folder in new[] { "desktop", "server" })
            Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links.Single(link => PathNames.Same(link.Build!.Root, In(folder))), Cancel));
        Assert.Equal(own ? ["core"] : [], Window.Modules().Select(module => module.Name));
    });

    /// <summary>A GUI form in an IntelliJ project linked beside a Gradle build is said to be compiled by its own build, and is drawn with its own module.</summary>
    [AvaloniaFact]
    public Task AFormIsOfItsOwnBuild() => ClosedAfterAsync(async () =>
    {
        await OpenIdeaAsync();
        Assert.Null(Window.FormBuildNotice(In("server", "core", "src", "main", "java", "example", "A.form")));
        Assert.Contains("Gradle", Window.FormBuildNotice(In("core", "src", "main", "java", "example", "A.form")), StringComparison.Ordinal);
        List<PreviewTarget> drawn = [];
        Window.FormPreviews.Connect = target =>
        {
            drawn.Add(target);
            return (null, "Not drawn here");
        };
        foreach (string folder in new[] { "server", "." })
        {
            drawn.Clear();
            Window.OpenSource(Put(FormDocumentModelTests.Main, folder, "core", "src", "main", "java", "example", "Main.form"));
            await Wait.UntilAsync(() => drawn.Count > 0, "the form to be drawn");
            Assert.Equal(Session.Linked.BuildOfFile(In(folder, "core")).Build!.Snapshot.Modules[0].Key, drawn[^1].Module?.Key);
        }
    });

    /// <summary>In a folder with no build of its own the usual folders stand in for a build only where no build has the file.</summary>
    [AvaloniaFact]
    public Task AFormsPackageIsWhatItsBuildSays() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(false, "server");
        Assert.Equal("example", Window.GuiFormPackage(In("server", "core", "src", "main", "java", "example")));
        Assert.Null(Window.GuiFormPackage(In("server", "core", "extra", "src", "main", "java", "demo")));
        Assert.Null(Window.FxmlViewFolders(In("server", "core", "extra", "src", "main", "java", "demo")));
        Assert.Equal("demo", Window.FxmlViewFolders(In("loose", "src", "main", "java", "demo"))?.Package);
        Assert.Equal("demo", Window.GuiFormPackage(In("loose", "src", "main", "java", "demo")));
    });

    /// <summary>The opened folder's build read again leaves the marks of a link where they are.</summary>
    [AvaloniaFact]
    public Task TheOwnBuildReadAgainKeepsTheMarksOfALink() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(true, "server");
        await MarkedAsync("server/core");
        await Window.TryImportAgainAsync();
        Assert.NotNull(Tree.ModuleAt(In("server", "core")));
        Assert.NotNull(Tree.ModuleAt(In("core")));
    });
}
