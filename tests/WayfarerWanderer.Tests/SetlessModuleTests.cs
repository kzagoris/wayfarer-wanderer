using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What is made of a module that has no source sets, as the import gives one: a build file that is wrong, a POM that only lists modules, a Gradle root that builds nothing.
/// Its files are of it and of no set, whatever lies in its folder; beside each stands a module that was read, of which the same question has an answer.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class SetlessModuleTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("maven", "service/pom.xml", "<project", "library")]
    [InlineData("gradle", "service/build.gradle", "thereIsNoSuchThing()", "app")]
    public async Task ItsFilesAreOfItAndOfNoSet(string fixture, string wrong, string text, string whole)
    {
        string root = WorkspaceImportTests.Copy(fixture);
        File.WriteAllText(Path.Combine(root, wrong), text);
        string[] beside = [root, Path.Combine(root, "service")];
        foreach (string folder in beside)
        {
            foreach ((string path, string code) in new[] { ("src/main/java/demo/Asked.java", "package demo; class Asked { }"), ("src/main/kotlin/demo/Also.kt", "package demo\nclass Also"),
                ("src/test/java/demo/AskedTest.java", "package demo; class AskedTest { @org.junit.jupiter.api.Test void asks() { } }"), ("src/main/resources/demo/view.fxml", "<x/>") })
            {
                string file = Path.Combine(folder, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, code);
            }
        }
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, Cancel);
            JvmModule[] bare = [.. beside.Select(folder => snapshot.Modules.Single(module => PathNames.Same(PathNames.Canonical(module.Root), PathNames.Canonical(folder))))];
            JvmModule read = snapshot.Modules.Single(module => Path.GetFileName(Path.TrimEndingDirectorySeparator(module.Root)) == whole);
            Assert.Equal([false, true], bare.Select(module => module.Failed));
            Assert.All(bare, module => Assert.Empty(module.SourceSets));
            Assert.NotEmpty(read.SourceSets);

            foreach (bool answered in new[] { false, true })
            {
                if (answered) Assert.NotNull(await snapshot.PrepareQueriesAsync(Cancel));
                foreach (JvmModule module in bare)
                {
                    foreach (string file in Directory.EnumerateFiles(Path.Combine(module.Root, "src"), "*", SearchOption.AllDirectories).Append(Path.Combine(module.Root, "src", "Gone.java")))
                    {
                        JvmFileOwners owners = JvmFileOwners.Of(snapshot, file);
                        Assert.Empty(owners.All);
                        Assert.Equal((module.Key, null, false), (owners.Module!.Key, owners.Set, owners.IsLeftOut));
                        Assert.Null(owners.RootOf((_, _) => true));
                        Assert.Empty(owners.Lookup(_ => true));
                        Assert.Contains(module.Failed ? "could not be read" : "is in no source folder of module", owners.WhyNotRun, StringComparison.Ordinal);
                    }
                }
                Assert.Equal(read.Key, JvmFileOwners.Of(snapshot, Path.Combine(read.SourceSets[0].Roots[0].Path, "Asked.java")).First!.Module.Key);
            }

            string[] scanned = [.. SourceScan.Files(snapshot, null, Cancel).Select(file => file.Path)];
            ExplorerMarks marks = ExplorerMarks.Of(snapshot, Cancel);
            LanguageClassBridge.Part[] parts = LanguageClassBridge.Parts(snapshot);
            // Where the build has nothing else, so does the bridge.
            WorkspaceSnapshot alone = snapshot with { Modules = bare };
            Assert.True(LanguageClassBridge.Applies(snapshot));
            Assert.False(LanguageClassBridge.Applies(alone));
            Assert.Empty(LanguageClassBridge.Parts(alone));
            Assert.Null(LanguageClassBridge.CompileRequest(alone, []));
            Assert.Contains(read.Key, parts.Select(part => part.Module.Key));
            Assert.Contains(scanned, file => PathNames.Within(file, PathNames.Canonical(read.Root)));
            Assert.Contains(marks.Folders.Keys, folder => PathNames.IsUnder(folder, PathNames.Canonical(Path.Combine(read.Root, "src"))));
            Assert.NotNull(FxmlPreviewer.Command(read, "previewer.jar").Start);
            Assert.NotEmpty(FormPreviewer.ResourceRoots(snapshot, read));
            Assert.NotEmpty(FxmlPreviewer.ResourceRoots(read));
            foreach (JvmModule module in bare)
            {
                string folder = PathNames.Canonical(module.Root), sources = Path.Combine(folder, "src");
                Assert.DoesNotContain(module.Key, parts.Select(part => part.Module.Key));
                Assert.DoesNotContain(scanned, file => PathNames.Within(file, sources));
                Assert.Contains(folder, marks.Folders.Keys);
                Assert.DoesNotContain(marks.Folders.Keys, marked => PathNames.Within(marked, sources));
                Assert.False(EditorWindow.HasTests(module));
                Assert.Empty(module.SourceRoots);
                Assert.Empty(module.Classpath.Compile.Concat(module.Classpath.Runtime));
                Assert.Null(module.SourceSet("test"));
                Assert.False(KotlinWorkspaceModels.HasKotlin(module));
                JvmTarget target = JvmTarget.To(snapshot, module);
                Assert.Equal((null, null), (target.Set, target.Output));
                Assert.Empty(target.Outputs.Concat(target.Runtime).Concat(target.Classpath));
                (System.Diagnostics.ProcessStartInfo? start, string? whyNot) = FxmlPreviewer.Command(module, "previewer.jar");
                Assert.Null(start);
                Assert.Contains("has no classpath yet", whyNot, StringComparison.Ordinal);
                Assert.Empty(FormPreviewer.ResourceRoots(snapshot, module));
                Assert.Empty(FxmlPreviewer.ResourceRoots(module));
            }
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }
}
