using System.Text.Json;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The files language servers name by address, a Windows drive's colon plain as JDT LS writes it
/// (<c>file:///C:/x</c>) or escaped as kotlin-lsp does (<c>file:///c%3A/x</c>), in each answer that names files.</summary>
public sealed class ServerAddressTests
{
    public static bool OnWindows => OperatingSystem.IsWindows();

    private const string WindowsOnly = "Only a Windows path has a drive.";

    private const string At = """{ "start": { "line": 0, "character": 6 }, "end": { "line": 0, "character": 10 } }""";

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Theory(SkipUnless = nameof(OnWindows), Skip = WindowsOnly)]
    [InlineData("file:///C:/a%20b/Main.kt", @"C:\a b\Main.kt")]
    [InlineData("file:///c%3A/a%20b/Main.kt", @"C:\a b\Main.kt")]
    [InlineData("file:///C%3a/a%20b/Main.kt", @"C:\a b\Main.kt")]
    [InlineData("file://server/share/Main.kt", @"\\server\share\Main.kt")]
    public void AWindowsPathIsReadWithItsDriveEscapedOrNot(string address, string path) => Assert.Equal(path, ServerAddress.PathOf(address));

    [Theory]
    [InlineData("jdt://contents/java.base/java.lang/String.class")]
    [InlineData("jar:///c%3A/m2/kotlin-stdlib-sources.jar!/kotlin/String.kt")]
    [InlineData("jrt:///c%3A/jdk!/java.base/java/lang/Object.class")]
    [InlineData("Main.kt?")]
    [InlineData("")]
    [InlineData(null)]
    public void AnyOtherAddressNamesNoFile(string? address) => Assert.Null(ServerAddress.PathOf(address));

    [Fact(SkipUnless = nameof(OnWindows), Skip = WindowsOnly)]
    public void EveryAnswerThatNamesFilesTakesAnEscapedDrive()
    {
        string root = PathNames.Canonical(TestFolders.Create("wayfarer-server-address-"));
        try
        {
            string main = Path.Combine(root, "Main.kt");
            File.WriteAllText(main, "class Main\n");
            string plain = new Uri(main).AbsoluteUri;
            string uri = $"file:///{char.ToLowerInvariant(main[0])}%3A{plain["file:///C:".Length..]}";
            string changes = $$"""{ "changes": { "{{uri}}": [{ "range": {{At}}, "newText": "Home" }] } }""";
            TextSnapshot text = TextSnapshot.From(File.ReadAllText(main));

            Assert.Equal(main, Assert.Single(JvmNavigation.ParseLocations(Json($$"""[{ "uri": "{{uri}}", "range": {{At}} }]"""))).LocalPath);
            Assert.Equal(main, JvmLanguageSession.FirstDeclaration(Json($$"""{ "uri": "{{uri}}", "range": {{At}} }"""))?.Path);
            Assert.Equal(main, JvmDiagnostic.ParseNotification(Json($$"""{ "uri": "{{uri}}", "diagnostics": [] }"""))?.Path);
            Assert.Equal(main, Assert.Single(EditorWindow.WorkspaceSymbols(Json($$"""[{ "name": "Main", "kind": 5, "location": { "uri": "{{uri}}", "range": {{At}} } }]"""), root)).Path);
            Assert.Equal(main, Assert.Single(JvmSemanticEdits.Documents(Json(changes), root, _ => null)).Key);
            Assert.Equal("Home", Assert.Single(QuickFixes.Edits(Json(changes), main, text)!).Text);
            Assert.True(WorkspaceEditPlanner.TryPlan(Json(changes), root, _ => text, _ => null, _ => null, out _, out string? why), why);
            // An address outside the workspace stays refused.
            Assert.Throws<InvalidDataException>(() => JvmSemanticEdits.Documents(Json(changes), Path.Combine(root, "inner"), _ => null));
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }
}
