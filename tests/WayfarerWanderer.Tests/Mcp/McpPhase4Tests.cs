using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Phase 4 language navigation (references, implementations, type/call hierarchy, refactorings),
/// Java-only project tools (library_search, library_add, jdks, project_structure) and JDWP debug_attach.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class McpPhase4Tests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public void JvmNavigationParsesLocationsHierarchyAndCalls()
    {
        using JsonDocument locs = JsonDocument.Parse("""
            [
              { "uri": "file:///tmp/A.java", "range": { "start": { "line": 3, "character": 4 }, "end": { "line": 3, "character": 10 } } },
              { "targetUri": "jdt://contents/java.base/java.lang/String.class", "targetSelectionRange": { "start": { "line": 12, "character": 0 }, "end": { "line": 12, "character": 6 } } }
            ]
            """);
        IReadOnlyList<JvmLocation> parsedLocs = JvmNavigation.ParseLocations(locs.RootElement);
        Assert.Equal(2, parsedLocs.Count);
        Assert.Equal("/tmp/A.java", parsedLocs[0].LocalPath);
        Assert.Equal(3, parsedLocs[0].Line);
        Assert.Equal(4, parsedLocs[0].Column);
        Assert.Null(parsedLocs[1].LocalPath);
        Assert.StartsWith("jdt://", parsedLocs[1].Uri, StringComparison.Ordinal);

        using JsonDocument hier = JsonDocument.Parse("""
            [
              { "name": "Greeter", "kind": 11, "detail": "example", "uri": "file:///tmp/Greeter.java",
                "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 5, "character": 1 } },
                "selectionRange": { "start": { "line": 0, "character": 17 }, "end": { "line": 0, "character": 24 } } }
            ]
            """);
        IReadOnlyList<JvmHierarchyItem> items = JvmNavigation.ParseHierarchyItems(hier.RootElement);
        Assert.Single(items);
        Assert.Equal("Greeter", items[0].Name);
        Assert.Equal("interface", items[0].KindName);
        Assert.Equal("example", items[0].Detail);
        Assert.Equal(17, items[0].Column);

        using JsonDocument calls = JsonDocument.Parse("""
            [
              {
                "from": { "name": "main", "kind": 6, "detail": "Main", "uri": "file:///tmp/Main.java",
                  "selectionRange": { "start": { "line": 2, "character": 16 }, "end": { "line": 2, "character": 20 } } },
                "fromRanges": [
                  { "start": { "line": 4, "character": 8 }, "end": { "line": 4, "character": 15 } },
                  { "start": { "line": 6, "character": 8 }, "end": { "line": 6, "character": 15 } }
                ]
              }
            ]
            """);
        IReadOnlyList<JvmCallItem> incoming = JvmNavigation.ParseCallItems(calls.RootElement, incoming: true);
        Assert.Single(incoming);
        Assert.Equal("main", incoming[0].Item.Name);
        Assert.Equal(2, incoming[0].Ranges.Count);
        Assert.Equal((4, 8), incoming[0].Ranges[0]);
        Assert.Equal((6, 8), incoming[0].Ranges[1]);
    }

    [Fact]
    public void BuildDependencyEditsUpdatesPomAndGradleAndRefusesDuplicates()
    {
        BuildDependencyEdits.Coordinates guava = BuildDependencyEdits.ParseCoordinates("com.google.guava:guava:33.3.1-jre");
        string pomWithDm = """
            <project>
              <dependencyManagement>
                <dependencies>
                  <dependency>
                    <groupId>org.junit</groupId>
                    <artifactId>junit-bom</artifactId>
                    <version>5.11.0</version>
                  </dependency>
                </dependencies>
              </dependencyManagement>
              <dependencies>
                <dependency>
                  <groupId>org.slf4j</groupId>
                  <artifactId>slf4j-api</artifactId>
                  <version>2.0.16</version>
                </dependency>
              </dependencies>
            </project>
            """;
        string updatedPom = BuildDependencyEdits.AddToPom(pomWithDm, guava, "TEST");
        Assert.Contains("<groupId>com.google.guava</groupId>", updatedPom, StringComparison.Ordinal);
        Assert.Contains("<scope>test</scope>", updatedPom, StringComparison.Ordinal);
        // Must land outside <dependencyManagement>.
        Assert.True(updatedPom.IndexOf("com.google.guava", StringComparison.Ordinal) > updatedPom.IndexOf("</dependencyManagement>", StringComparison.Ordinal));
        Assert.Throws<InvalidOperationException>(() => BuildDependencyEdits.AddToPom(updatedPom, guava));

        string pomWithoutDeps = "<project>\n  <artifactId>demo</artifactId>\n</project>\n";
        string createdDeps = BuildDependencyEdits.AddToPom(pomWithoutDeps, guava);
        Assert.Contains("<dependencies>", createdDeps, StringComparison.Ordinal);
        Assert.Contains("<artifactId>guava</artifactId>", createdDeps, StringComparison.Ordinal);

        // Inline <dependencies></dependencies>, self-closing <dependencies/> and transitive=false produce valid XML.
        string inlinePom = "<project><dependencies></dependencies></project>";
        string updatedInlinePom = BuildDependencyEdits.AddToPom(inlinePom, guava, transitive: false);
        Assert.Contains("<exclusions>", updatedInlinePom, StringComparison.Ordinal);
        Assert.Contains("<artifactId>*</artifactId>", updatedInlinePom, StringComparison.Ordinal);
        Assert.True(updatedInlinePom.IndexOf("<dependency>", StringComparison.Ordinal) > updatedInlinePom.IndexOf("<dependencies>", StringComparison.Ordinal));
        Assert.True(updatedInlinePom.IndexOf("</dependency>", StringComparison.Ordinal) < updatedInlinePom.IndexOf("</dependencies>", StringComparison.Ordinal));

        string selfClosingPom = "<project>\n  <dependencies/>\n</project>\n";
        string updatedSelfClosingPom = BuildDependencyEdits.AddToPom(selfClosingPom, guava);
        Assert.DoesNotContain("<dependencies/>", updatedSelfClosingPom, StringComparison.Ordinal);
        Assert.Contains("<artifactId>guava</artifactId>", updatedSelfClosingPom, StringComparison.Ordinal);

        // Gradle: skips buildscript { dependencies { } } and commented blocks; handles inline dependencies { } and transitive=false.
        string ktsWithBuildscript = """
            buildscript {
                dependencies {
                    classpath("com.example:plugin:1.0")
                }
            }
            // dependencies {
            // }
            dependencies {
                implementation("org.slf4j:slf4j-api:2.0.16")
            }
            """;
        string updatedKts = BuildDependencyEdits.AddToGradle(ktsWithBuildscript, kotlinDsl: true, guava, "COMPILE", transitive: false);
        Assert.Contains("implementation(\"com.google.guava:guava:33.3.1-jre\") { isTransitive = false }", updatedKts, StringComparison.Ordinal);
        Assert.True(updatedKts.IndexOf("com.google.guava", StringComparison.Ordinal) > updatedKts.IndexOf("slf4j-api", StringComparison.Ordinal));
        Assert.Throws<InvalidOperationException>(() => BuildDependencyEdits.AddToGradle(updatedKts, kotlinDsl: true, guava));

        string inlineGradle = "plugins { id 'java' }\ndependencies { }\n";
        string updatedInlineGradle = BuildDependencyEdits.AddToGradle(inlineGradle, kotlinDsl: false, guava, "TEST", transitive: false);
        Assert.Contains("testImplementation('com.google.guava:guava:33.3.1-jre') { transitive = false }", updatedInlineGradle, StringComparison.Ordinal);
        Assert.True(updatedInlineGradle.IndexOf("com.google.guava", StringComparison.Ordinal) < updatedInlineGradle.LastIndexOf('}'));

        // Path traversal coordinates are rejected.
        Assert.Throws<ArgumentException>(() => BuildDependencyEdits.ParseCoordinates("../evil:artifact:1.0"));
        Assert.Throws<ArgumentException>(() => BuildDependencyEdits.ParseCoordinates("com.example:../evil:1.0"));
        Assert.Throws<ArgumentException>(() => BuildDependencyEdits.ParseCoordinates("com.example:a/b:1.0"));
    }

    [AvaloniaFact]
    public async Task FindUsagesAndGoToImplementationWorkInUi()
    {
        string folder = TestFolders.Create("wayfarer-ui-usages-");
        string iface = Path.Combine(folder, "Greeter.java");
        string implA = Path.Combine(folder, "FormalGreeter.java");
        string implB = Path.Combine(folder, "CasualGreeter.java");
        File.WriteAllText(iface, "interface Greeter {\n    String greet();\n}\n");
        File.WriteAllText(implA, "class FormalGreeter implements Greeter {\n    public String greet() { return \"Good day\"; }\n}\n");
        File.WriteAllText(implB, "class CasualGreeter implements Greeter {\n    public String greet() { return \"Hi\"; }\n}\n");

        EditorWindow window = await OpenedAsync(folder, iface);
        try
        {
            window.Editor.GoTo(new TextPosition(1, 12));
            TestLanguageSession.Install(window, folder, responder: (method, _, _) => Task.FromResult<JsonElement?>(method switch
            {
                "textDocument/references" => TestLanguageSession.Locations(
                    (iface, 1, 11, 1, 16), (implA, 1, 18, 1, 23), (implB, 1, 18, 1, 23)),
                "textDocument/implementation" => TestLanguageSession.Locations((implA, 1, 18, 1, 23)),
                _ => null,
            }));

            Assert.True(window.Actions.TryExecute(AppActions.FindUsages));
            await McpWindowTests.Pumped(() => window.FindTool.Matches.Count == 3);
            Assert.Equal(3, window.FindTool.Matches.Count);
            Assert.Contains("greet", window.FindTool.Summary, StringComparison.Ordinal);

            // Navigate menu exposes both Find Usages and Go to Implementation.
            MenuItem navigate = window.MainMenuNamed("Navigate");
            string[] navHeaders = [.. navigate.Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? string.Empty)];
            Assert.Contains("Find Usages", navHeaders);
            Assert.Contains("Go to Implementation", navHeaders);

            // Single implementation jumps straight to FormalGreeter.java.
            Assert.True(window.Actions.TryExecute(AppActions.GoToImplementation));
            await McpWindowTests.Pumped(() => PathNames.Same(window.SourcePath ?? string.Empty, implA));
            Assert.Equal(implA, window.SourcePath);
            Assert.Equal(new TextPosition(1, 18), window.Editor.CaretPosition);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task UsagesAndHierarchyAnswerOverMcpAndRespectAgentReach()
    {
        string folder = TestFolders.Create("wayfarer-mcp-nav4-");
        string outside = TestFolders.Create("wayfarer-mcp-outside-");
        string mainFile = Path.Combine(folder, "Main.java");
        string subDir = Path.Combine(folder, "sub");
        Directory.CreateDirectory(subDir);
        string subFile = Path.Combine(subDir, "Helper.java");
        string secretFile = Path.Combine(outside, "Secret.java");
        File.WriteAllText(mainFile, "class Main {\n    void run() { Helper.work(); }\n}\n");
        File.WriteAllText(subFile, "class Helper {\n    static void work() {}\n}\n");
        File.WriteAllText(secretFile, "class Secret { String token = \"TOP_SECRET_VALUE\"; }\n");

        EditorWindow window = await OpenedAsync(folder, mainFile);
        try
        {
            TestLanguageSession.Install(window, folder, responder: (method, request, _) => Task.FromResult<JsonElement?>(method switch
            {
                "textDocument/references" => TestLanguageSession.Locations(
                    (subFile, 1, 16, 1, 20), (mainFile, 1, 22, 1, 26), (secretFile, 0, 6, 0, 12)),
                "textDocument/implementation" => TestLanguageSession.Locations((subFile, 0, 6, 0, 12)),
                "textDocument/prepareTypeHierarchy" => TestLanguageSession.HierarchyItem("Helper", 5, subFile, 0, 6),
                "typeHierarchy/supertypes" => TestLanguageSession.HierarchyItem("BaseHelper", 5, subFile, 0, 6),
                "typeHierarchy/subtypes" => TestLanguageSession.HierarchyItem("FastHelper", 5, subFile, 0, 6),
                "textDocument/prepareCallHierarchy" => TestLanguageSession.HierarchyItem("run", 6, mainFile, 1, 4),
                "callHierarchy/incomingCalls" => TestLanguageSession.Calls("from", "run", 6, mainFile, 1, 15),
                "callHierarchy/outgoingCalls" => TestLanguageSession.Calls("to", "work", 6, subFile, 1, 16),
                _ => null,
            }));

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);

            // Usages lists all files, but omits the line text of Secret.java outside the workspace!
            CallToolResult allUsages = await McpWindowTests.CallAsync(agent, McpTools.Usages, new()
            {
                ["path"] = "sub/Helper.java",
                ["line"] = 2,
                ["column"] = 17,
            });
            JsonElement usagesJson = McpWindowTests.Json(allUsages);
            Assert.Equal(3, usagesJson.GetProperty("count").GetInt32());
            Assert.DoesNotContain("TOP_SECRET_VALUE", McpWindowTests.Text(allUsages), StringComparison.Ordinal);

            // within narrows to sub/ folder.
            CallToolResult scoped = await McpWindowTests.CallAsync(agent, McpTools.Usages, new()
            {
                ["path"] = "sub/Helper.java",
                ["line"] = 2,
                ["column"] = 17,
                ["within"] = "sub",
            });
            JsonElement scopedJson = McpWindowTests.Json(scoped);
            Assert.Equal(1, scopedJson.GetProperty("count").GetInt32());
            Assert.Equal(Path.Combine("sub", "Helper.java"), scopedJson.GetProperty("files")[0].GetProperty("path").GetString());

            // from without a file within is refused.
            await McpWindowTests.Refused(agent, McpTools.Usages, new()
            {
                ["path"] = "sub/Helper.java",
                ["line"] = 2,
                ["column"] = 17,
                ["from"] = 1,
            });

            // Hierarchy works across all 5 directions and refuses unknown ones.
            foreach ((string dir, string expectedName) in new[]
            {
                ("supertypes", "BaseHelper"),
                ("subtypes", "FastHelper"),
                ("callers", "run"),
                ("callees", "work"),
                ("implementations", "Helper"),
            })
            {
                CallToolResult hier = await McpWindowTests.CallAsync(agent, McpTools.Hierarchy, new()
                {
                    ["path"] = "sub/Helper.java",
                    ["line"] = 2,
                    ["column"] = 17,
                    ["direction"] = dir,
                });
                JsonElement entries = McpWindowTests.Json(hier);
                Assert.Equal(expectedName, entries[0].GetProperty("name").GetString());
            }

            await McpWindowTests.Refused(agent, McpTools.Hierarchy, new()
            {
                ["path"] = "sub/Helper.java",
                ["line"] = 2,
                ["column"] = 17,
                ["direction"] = "sideways",
            });
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
            TestFolders.Delete(outside);
        }
    }

    [AvaloniaFact]
    public async Task RefactorDescribesAndAppliesActionsBehindTabAsOneUndo()
    {
        string folder = TestFolders.Create("wayfarer-mcp-refactor4-");
        string personFile = Path.Combine(folder, "Person.java");
        string targetFile = Path.Combine(folder, "Calc.java");
        File.WriteAllText(personFile, "class Person {\n    int keep = 1;\n}\n");
        File.WriteAllText(targetFile, "import java.util.List;\nimport java.util.Map;\nclass Calc {\n    int sum(int a, int b) { return a + b; }\n}\n");

        EditorWindow window = await OpenedAsync(folder, personFile);
        try
        {
            TextPosition personCaret = new(1, 5);
            window.Editor.GoTo(personCaret);
            string targetUri = new Uri(targetFile).AbsoluteUri;
            JsonElement organize = JsonDocument.Parse($$"""
                [
                  {
                    "title": "Organize imports",
                    "kind": "source.organizeImports",
                    "isPreferred": true,
                    "edit": {
                      "changes": {
                        "{{targetUri}}": [
                          { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 2, "character": 0 } }, "newText": "" }
                        ]
                      }
                    }
                  }
                ]
                """).RootElement.Clone();
            JsonElement extract = JsonDocument.Parse($$"""
                [
                  {
                    "title": "Extract to local variable",
                    "kind": "refactor.extract.variable",
                    "edit": {
                      "changes": {
                        "{{targetUri}}": [
                          { "range": { "start": { "line": 1, "character": 27 }, "end": { "line": 1, "character": 41 } }, "newText": "int result = a + b; return result;" }
                        ]
                      }
                    }
                  }
                ]
                """).RootElement.Clone();
            Func<JsonElement, JsonElement?> actions = request =>
            {
                JsonElement context = request.GetProperty("params").GetProperty("context");
                bool organizeImports = context.TryGetProperty("only", out JsonElement only)
                    && only.EnumerateArray().Any(kind => kind.GetString() == "source.organizeImports");
                return organizeImports ? organize : extract;
            };
            InMemoryLanguageTransport transport = TestLanguageSession.Install(window, folder,
                responder: (method, request, _) => Task.FromResult<JsonElement?>(method == "textDocument/codeAction" ? actions(request) : null));

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);

            // describe=true lists offered actions without modifying disk or opening Calc.java.
            CallToolResult described = await McpWindowTests.CallAsync(agent, McpTools.Refactor, new()
            {
                ["kind"] = "optimize_imports",
                ["path"] = "Calc.java",
                ["describe"] = true,
            });
            JsonElement descJson = McpWindowTests.Json(described);
            Assert.Empty(descJson.GetProperty("files").EnumerateArray());
            Assert.Null(window.FindOpenDocument(targetFile));
            Assert.Contains("Organize imports [source.organizeImports]", McpWindowTests.Text(described), StringComparison.Ordinal);
            Assert.Contains("import java.util.List;", File.ReadAllText(targetFile), StringComparison.Ordinal);

            // Apply optimize_imports: opens Calc.java behind Person.java without moving caret, saves, single Undo reverts.
            CallToolResult organized = await McpWindowTests.CallAsync(agent, McpTools.Refactor, new()
            {
                ["kind"] = "optimize_imports",
                ["path"] = "Calc.java",
            });
            JsonElement orgJson = McpWindowTests.Json(organized);
            Assert.Equal("Organize imports", orgJson.GetProperty("action").GetString());
            Assert.Equal("Calc.java", orgJson.GetProperty("files")[0].GetProperty("path").GetString());
            Assert.Equal("changed", orgJson.GetProperty("files")[0].GetProperty("change").GetString());
            Assert.Equal(personFile, window.SourcePath);
            Assert.Equal(personCaret, window.Editor.CaretPosition);
            Assert.DoesNotContain("import java.util.List;", File.ReadAllText(targetFile), StringComparison.Ordinal);
            // Single Undo step restores the removed imports.
            TextDocument calcDoc = window.FindOpenDocument(targetFile)!;
            calcDoc.Undo();
            Assert.Contains("import java.util.List;", calcDoc.Snapshot.ToString(), StringComparison.Ordinal);
            calcDoc.Redo();

            // Apply extract_variable on line 2 (after imports removed).
            CallToolResult extracted = await McpWindowTests.CallAsync(agent, McpTools.Refactor, new()
            {
                ["kind"] = "extract_variable",
                ["path"] = "Calc.java",
                ["line"] = 2,
                ["column"] = 32,
                ["endLine"] = 2,
                ["endColumn"] = 37,
            });
            Assert.Contains("Extract to local variable", McpWindowTests.Text(extracted), StringComparison.Ordinal);
            Assert.Contains("int result = a + b;", File.ReadAllText(targetFile), StringComparison.Ordinal);

            // Preflight refuses multi-file edit when second file is read-only, leaving the first file untouched.
            string readOnlySecond = Path.Combine(folder, "Locked.java");
            File.WriteAllText(readOnlySecond, "class Locked {}\n");
            File.SetAttributes(readOnlySecond, FileAttributes.ReadOnly);
            try
            {
                string lockedUri = new Uri(readOnlySecond).AbsoluteUri;
                string beforeCalc = File.ReadAllText(targetFile);
                actions = _ => JsonDocument.Parse($$"""
                    [
                      {
                        "title": "Inline helper",
                        "kind": "refactor.inline",
                        "edit": {
                          "changes": {
                            "{{targetUri}}": [
                              { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 5 } }, "newText": "final class" }
                            ],
                            "{{lockedUri}}": [
                              { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 5 } }, "newText": "final class" }
                            ]
                          }
                        }
                      }
                    ]
                    """).RootElement.Clone();
                await McpWindowTests.Refused(agent, McpTools.Refactor, new()
                {
                    ["kind"] = "inline",
                    ["path"] = "Calc.java",
                    ["line"] = 1,
                    ["column"] = 1,
                });
                Assert.Equal(beforeCalc, File.ReadAllText(targetFile));
            }
            finally
            {
                File.SetAttributes(readOnlySecond, FileAttributes.Normal);
            }

            // Cancelled command callback never applies an edit after cancellation.
            string beforeCancel = File.ReadAllText(targetFile);
            actions = _ => JsonDocument.Parse("""
                [
                  {
                    "title": "Organize imports",
                    "kind": "source.organizeImports",
                    "command": { "command": "java.action.organizeImports", "arguments": [] }
                  }
                ]
                """).RootElement.Clone();
            using CancellationTokenSource cancelCall = new();
            JsonElement edit = JsonDocument.Parse($$"""
                {
                  "changes": {
                    "{{targetUri}}": [
                      { "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 5 } }, "newText": "BROKEN" }
                    ]
                  }
                }
                """).RootElement.Clone();
            transport.Responder = (method, request, _) => Task.FromResult<JsonElement?>(method == "textDocument/codeAction" ? actions(request) : null);
            // The server works on until the agent's cancellation has come all the way to it, and sends its edit then: one sent
            // before it was heard of is applied as any other.
            transport.Unanswered = method =>
            {
                if (method != "workspace/executeCommand") return false;
                cancelCall.Cancel();
                return true;
            };
            transport.Notification += (method, _) =>
            {
                if (method == "$/cancelRequest")
                {
                    transport.Raise(JsonSerializer.SerializeToElement(new
                    {
                        jsonrpc = "2.0", id = 99, method = "workspace/applyEdit", @params = new { edit },
                    }));
                }
            };
            await Assert.ThrowsAnyAsync<Exception>(() => McpWindowTests.Until(agent.CallToolAsync(McpTools.Refactor, new Dictionary<string, object?>
            {
                ["kind"] = "optimize_imports",
                ["path"] = "Calc.java",
            }, cancellationToken: cancelCall.Token).AsTask()));
            JsonElement? refused = null;
            await Wait.UntilAsync(() => (refused = transport.Sent.Where(m => m.TryGetProperty("id", out JsonElement of) && of.ValueKind == JsonValueKind.Number
                && of.GetInt32() == 99 && m.TryGetProperty("result", out _)).Select(m => (JsonElement?)m).FirstOrDefault()) is not null, "the edit to be answered");
            Assert.False(refused!.Value.GetProperty("result").GetProperty("applied").GetBoolean());
            Assert.Equal(beforeCancel, File.ReadAllText(targetFile));

            // Unknown refactoring kind is refused.
            await McpWindowTests.Refused(agent, McpTools.Refactor, new()
            {
                ["kind"] = "magic_rewrite",
                ["path"] = "Calc.java",
            });
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public async Task LibrarySearchLibraryAddJdksAndProjectStructureWorkOnIdeaAndMaven()
    {
        // 1. IntelliJ project: library_search, library_add, jdks, project_structure read & write.
        string ideaFolder = CreateIdeaProject();
        WorkspaceTrust.Trust(ideaFolder);
        EditorWindow window = await OpenedAsync(ideaFolder, null);
        try
        {
            window.MavenCentralClient = new MavenCentral(new HttpClient(new FakeMavenHandler()));
            string localRepo = TestFolders.Create("wayfarer-m2-");
            window.MavenLocalRepository = localRepo;
            try
            {
                await using McpClient agent = await McpWindowTests.ConnectAsync(window);

                // library_search (artifacts and versions).
                CallToolResult search = await McpWindowTests.CallAsync(agent, McpTools.LibrarySearch, new() { ["query"] = "gson" });
                JsonElement artifacts = McpWindowTests.Json(search);
                Assert.Equal("com.google.code.gson", artifacts[0].GetProperty("group").GetString());
                Assert.Equal("gson", artifacts[0].GetProperty("artifact").GetString());

                CallToolResult versions = await McpWindowTests.CallAsync(agent, McpTools.LibrarySearch, new()
                {
                    ["query"] = "com.google.code.gson:gson",
                    ["versions"] = true,
                });
                JsonElement verArray = McpWindowTests.Json(versions);
                Assert.Equal("2.11.0", verArray[0].GetString());

                // jdks returns installed JDKs.
                CallToolResult jdksResult = await McpWindowTests.CallAsync(agent, McpTools.Jdks, []);
                JsonElement jdksJson = McpWindowTests.Json(jdksResult);
                Assert.True(jdksJson.GetProperty("installed").GetArrayLength() > 0);
                string firstJdkName = jdksJson.GetProperty("installed")[0].GetProperty("name").GetString()!;

                // library_add on Idea project writes .idea/libraries + .iml.
                CallToolResult added = await McpWindowTests.CallAsync(agent, McpTools.LibraryAdd, new()
                {
                    ["coordinates"] = "com.google.code.gson:gson:2.11.0",
                    ["scope"] = "COMPILE",
                    ["sources"] = false,
                });
                JsonElement addedJson = McpWindowTests.Json(added);
                Assert.Equal("Idea", addedJson.GetProperty("buildSystem").GetString());
                Assert.Contains(IdeaProjectWriter.Libraries(ideaFolder), l => l.MavenId == "com.google.code.gson:gson:2.11.0");

                // project_structure read shows modules & libraries.
                CallToolResult readStruct = await McpWindowTests.CallAsync(agent, McpTools.ProjectStructure, []);
                JsonElement structJson = McpWindowTests.Json(readStruct);
                Assert.True(structJson.GetProperty("editable").GetBoolean());
                Assert.Equal("Idea", structJson.GetProperty("buildSystem").GetString());
                Assert.Contains(structJson.GetProperty("libraries").EnumerateArray(), l => l.GetProperty("name").GetString() == "com.google.code.gson:gson:2.11.0");

                // project_structure write: set_project_jdk, set_language_level, set_dependency_scope, mark_folder, remove_library.
                Directory.CreateDirectory(Path.Combine(ideaFolder, "resources"));
                await McpWindowTests.CallAsync(agent, McpTools.ProjectStructure, new()
                {
                    ["action"] = "set_project_jdk",
                    ["jdk"] = firstJdkName,
                    ["languageLevel"] = 17,
                });
                Assert.Contains("JDK_17", File.ReadAllText(Path.Combine(ideaFolder, ".idea", "misc.xml")), StringComparison.Ordinal);

                await McpWindowTests.CallAsync(agent, McpTools.ProjectStructure, new()
                {
                    ["action"] = "mark_folder",
                    ["module"] = "demo",
                    ["path"] = "resources",
                    ["kind"] = "Resources",
                });
                Assert.Contains("java-resource", File.ReadAllText(Path.Combine(ideaFolder, "demo.iml")), StringComparison.Ordinal);

                await McpWindowTests.CallAsync(agent, McpTools.ProjectStructure, new()
                {
                    ["action"] = "set_dependency_scope",
                    ["module"] = "demo",
                    ["library"] = "com.google.code.gson:gson:2.11.0",
                    ["scope"] = "TEST",
                });
                Assert.Contains("scope=\"TEST\"", File.ReadAllText(Path.Combine(ideaFolder, "demo.iml")), StringComparison.Ordinal);

                CallToolResult afterRemove = await McpWindowTests.CallAsync(agent, McpTools.ProjectStructure, new()
                {
                    ["action"] = "remove_library",
                    ["library"] = "com.google.code.gson:gson:2.11.0",
                });
                Assert.Empty(McpWindowTests.Json(afterRemove).GetProperty("libraries").EnumerateArray());
            }
            finally
            {
                TestFolders.Delete(localRepo);
            }
        }
        finally
        {
            window.Close();
            TestFolders.Delete(ideaFolder);
        }

        // 2. Maven project: library_add updates pom.xml as one Undo step; Idea-only project_structure edits are refused;
        // untrusted workspace refuses library_add while allowing library_search.
        string mavenFolder = WorkspaceImportTests.Copy("maven");
        WorkspaceTrust.Trust(mavenFolder);
        EditorWindow mavenWindow = await OpenedAsync(mavenFolder, null);
        try
        {
            mavenWindow.MavenCentralClient = new MavenCentral(new HttpClient(new FakeMavenHandler()));
            await using McpClient agent = await McpWindowTests.ConnectAsync(mavenWindow);
            CallToolResult mavenAdded = await McpWindowTests.CallAsync(agent, McpTools.LibraryAdd, new()
            {
                ["coordinates"] = "com.google.code.gson:gson:2.11.0",
                ["module"] = "app",
            });
            Assert.Equal("Maven", McpWindowTests.Json(mavenAdded).GetProperty("buildSystem").GetString());
            string appPom = Path.Combine(mavenFolder, "app", "pom.xml");
            Assert.Contains("<artifactId>gson</artifactId>", File.ReadAllText(appPom), StringComparison.Ordinal);

            // Idea-only mutation refused on Maven.
            await McpWindowTests.Refused(agent, McpTools.ProjectStructure, new()
            {
                ["action"] = "set_language_level",
                ["languageLevel"] = 17,
            });
        }
        finally
        {
            mavenWindow.Close();
            TestFolders.Delete(mavenFolder);
        }

        // 3. Untrusted workspace: library_search allowed, library_add & debug_attach refused!
        string untrusted = TestFolders.Create("wayfarer-mcp-untrusted4-");
        File.WriteAllText(Path.Combine(untrusted, "Main.java"), "class Main {}\n");
        WorkspaceTrust.TakeBack(untrusted);
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(untrusted));
        EditorWindow untrustedWindow = EditorApplication.CreateWindow(null);
        untrustedWindow.AgentsUnattended = true;
        untrustedWindow.TrustPromptRunner = _ => Task.FromResult(ProjectTrustDecision.SafeMode);
        untrustedWindow.Show();
        try
        {
            await untrustedWindow.OpenWorkspaceInteractiveAsync(untrusted, Cancel);
            untrustedWindow.MavenCentralClient = new MavenCentral(new HttpClient(new FakeMavenHandler()));
            await using McpClient agent = await McpWindowTests.ConnectAsync(untrustedWindow);

            CallToolResult allowedSearch = await McpWindowTests.CallAsync(agent, McpTools.LibrarySearch, new() { ["query"] = "gson" });
            Assert.Contains("gson", McpWindowTests.Text(allowedSearch), StringComparison.Ordinal);

            CallToolResult refusedAdd = await McpWindowTests.Refused(agent, McpTools.LibraryAdd, new()
            {
                ["coordinates"] = "com.google.code.gson:gson:2.11.0",
            });
            Assert.Contains("trust", McpWindowTests.Text(refusedAdd), StringComparison.OrdinalIgnoreCase);

            CallToolResult refusedAttach = await McpWindowTests.Refused(agent, McpTools.DebugAttach, new() { ["port"] = 5005 });
            Assert.Contains("trust", McpWindowTests.Text(refusedAttach), StringComparison.OrdinalIgnoreCase);

            // Attach to Process is debug_attach's (refused above); an action no tool does that would run the folder's code is refused untrusted.
            CallToolResult refusedAction = await McpWindowTests.Refused(agent, McpTools.IdeAction, new() { ["action"] = EditorActions.Rerun });
            Assert.Contains("trust", McpWindowTests.Text(refusedAction), StringComparison.OrdinalIgnoreCase);

            // Safe Mode allows project_structure(read) but refuses write actions!
            CallToolResult allowedStructRead = await McpWindowTests.CallAsync(agent, McpTools.ProjectStructure, []);
            Assert.Contains("untrusted4", McpWindowTests.Text(allowedStructRead), StringComparison.OrdinalIgnoreCase);

            string firstJdk = JdkEnvironment.Current.Registry.All().First().Name;
            CallToolResult refusedStructWrite = await McpWindowTests.Refused(agent, McpTools.ProjectStructure, new()
            {
                ["action"] = "set_project_jdk",
                ["jdk"] = firstJdk,
            });
            Assert.Contains("trust", McpWindowTests.Text(refusedStructWrite), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            untrustedWindow.Close();
            TestFolders.Delete(untrusted);
        }

        // 4. Symlinked .idea/libraries pointing outside workspace is refused on library_add and project_structure(remove_library).
        string linkedIdea = CreateIdeaProject();
        string outsideLibs = TestFolders.Create("wayfarer-outside-libs-");
        File.WriteAllText(Path.Combine(outsideLibs, "secret.xml"), """
            <component name="libraryTable">
              <library name="secret-lib" type="repository">
                <properties maven-id="com.secret:lib:1.0" />
                <CLASSES><root url="jar://$MAVEN_REPOSITORY$/com/secret/lib/1.0/lib-1.0.jar!/" /></CLASSES>
              </library>
            </component>
            """);
        Directory.CreateSymbolicLink(Path.Combine(linkedIdea, ".idea", "libraries"), outsideLibs);
        WorkspaceTrust.Trust(linkedIdea);
        EditorWindow linkedWindow = await OpenedAsync(linkedIdea, null);
        try
        {
            await using McpClient agent = await McpWindowTests.ConnectAsync(linkedWindow);
            CallToolResult readLinked = await McpWindowTests.CallAsync(agent, McpTools.ProjectStructure, []);
            Assert.Empty(McpWindowTests.Json(readLinked).GetProperty("libraries").EnumerateArray());
            await McpWindowTests.Refused(agent, McpTools.LibraryAdd, new()
            {
                ["coordinates"] = "com.google.code.gson:gson:2.11.0",
                ["sources"] = false,
            });
            await McpWindowTests.Refused(agent, McpTools.ProjectStructure, new()
            {
                ["action"] = "remove_library",
                ["library"] = "secret-lib",
            });
            Assert.True(File.Exists(Path.Combine(outsideLibs, "secret.xml")));
        }
        finally
        {
            linkedWindow.Close();
            WorkspaceTrust.TakeBack(linkedIdea);
            TestFolders.Delete(linkedIdea);
            TestFolders.Delete(outsideLibs);
        }
    }

    [AvaloniaFact]
    public async Task AttachDebuggerDialogValidatesAndDebugAttachConnectsToLiveJdwpJvmAndDetachesCleanly()
    {
        // Dialog validation & Run menu item.
        Assert.NotNull(AttachDebuggerDialog.ValidationError("", "5005", out _));
        Assert.NotNull(AttachDebuggerDialog.ValidationError("127.0.0.1", "0", out _));
        Assert.NotNull(AttachDebuggerDialog.ValidationError("127.0.0.1", "70000", out _));
        Assert.Null(AttachDebuggerDialog.ValidationError("127.0.0.1", "5005", out JdwpAttachTarget? parsedTarget));
        Assert.Equal(new JdwpAttachTarget("127.0.0.1", 5005), parsedTarget);

        // Compile a tiny Java program in an IntelliJ project and launch it with JDWP server=y,suspend=y.
        string folder = CreateIdeaProject();
        string mainJava = Path.Combine(folder, "src", "Main.java");
        File.WriteAllText(mainJava, """
            public class Main {
                public static void main(String[] args) {
                    int value = 21;
                    int doubled = value * 2;
                    System.out.println("RESULT=" + doubled);
                }
            }
            """);
        string outDir = Path.Combine(folder, "out", "production", "demo");
        Directory.CreateDirectory(outDir);
        ToolingJvm jvm = JdkEnvironment.Current.FindTooling();
        string javac = Path.Combine(jvm.Home, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac");
        string java = Path.Combine(jvm.Home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
        Process compile = Process.Start(new ProcessStartInfo(javac, ["-g", "-d", outDir, mainJava]) { UseShellExecute = false, RedirectStandardError = true })!;
        await compile.WaitForExitAsync(Cancel);
        Assert.Equal(0, compile.ExitCode);

        int livePort = FreeLoopbackPort();
        ProcessStartInfo liveStart = new(java,
        [
            $"-agentlib:jdwp=transport=dt_socket,server=y,suspend=y,address=127.0.0.1:{livePort}",
            "-cp", outDir, "Main",
        ])
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using Process liveJvm = Process.Start(liveStart)!;
        TaskCompletionSource listeningReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StringBuilder stdoutBuf = new();
        liveJvm.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (stdoutBuf) stdoutBuf.AppendLine(e.Data);
            if (e.Data.Contains("Listening for transport dt_socket", StringComparison.Ordinal))
            {
                listeningReady.TrySetResult();
            }
        };
        liveJvm.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null && e.Data.Contains("Listening for transport dt_socket", StringComparison.Ordinal))
            {
                listeningReady.TrySetResult();
            }
        };
        liveJvm.BeginOutputReadLine();
        liveJvm.BeginErrorReadLine();

        WorkspaceTrust.Trust(folder);
        EditorWindow window = await OpenedAsync(folder, mainJava);
        try
        {
            await listeningReady.Task.WaitAsync(TimeSpan.FromSeconds(15) * TestRun.TimeScale, Cancel);

            // Run menu includes Attach to JVM…
            MenuItem runMenu = window.MainMenuNamed("Run");
            Assert.Contains(runMenu.Items.OfType<MenuItem>(), item => item.Header?.ToString() == "Attach to JVM…");

            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            await McpWindowTests.CallAsync(agent, McpTools.BreakpointSet, new() { ["path"] = "src/Main.java", ["line"] = 4 });

            // Attach over JDWP -> hits breakpoint at line 4!
            CallToolResult attached = await McpWindowTests.CallAsync(agent, McpTools.DebugAttach, new()
            {
                ["host"] = "127.0.0.1",
                ["port"] = livePort,
                ["waitSeconds"] = 20,
            });
            JsonElement snap = McpWindowTests.Json(attached);
            Assert.Equal("paused", snap.GetProperty("state").GetString());
            Assert.Contains("Main.java:4", snap.GetProperty("location").GetString() ?? string.Empty, StringComparison.Ordinal);

            // Evaluate expression while attached.
            CallToolResult eval = await McpWindowTests.CallAsync(agent, McpTools.DebugEvaluate, new() { ["expression"] = "value * 2" });
            Assert.Equal("42", McpWindowTests.Json(eval).GetProperty("value").GetString());

            // Stop detaches cleanly and lets the remote JVM finish printing RESULT=42!
            await McpWindowTests.CallAsync(agent, McpTools.Stop, []);
            await liveJvm.WaitForExitAsync(Cancel).WaitAsync(TimeSpan.FromSeconds(15) * TestRun.TimeScale, Cancel);
            Assert.Equal(0, liveJvm.ExitCode);
            string output;
            lock (stdoutBuf) output = stdoutBuf.ToString();
            Assert.Contains("RESULT=42", output, StringComparison.Ordinal);

            // Second live JDWP attach: let the remote JVM exit on its own via debug_continue and verify IDE returns to idle!
            int exitPort = FreeLoopbackPort();
            ProcessStartInfo exitStart = new(java,
            [
                $"-agentlib:jdwp=transport=dt_socket,server=y,suspend=y,address=127.0.0.1:{exitPort}",
                "-cp", outDir, "Main",
            ])
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using Process exitJvm = Process.Start(exitStart)!;
            TaskCompletionSource exitReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            exitJvm.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not null && e.Data.Contains("Listening for transport dt_socket", StringComparison.Ordinal))
                    exitReady.TrySetResult();
            };
            exitJvm.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null && e.Data.Contains("Listening for transport dt_socket", StringComparison.Ordinal))
                    exitReady.TrySetResult();
            };
            exitJvm.BeginOutputReadLine();
            exitJvm.BeginErrorReadLine();
            try
            {
                await exitReady.Task.WaitAsync(TimeSpan.FromSeconds(15) * TestRun.TimeScale, Cancel);
                CallToolResult attached2 = await McpWindowTests.CallAsync(agent, McpTools.DebugAttach, new()
                {
                    ["host"] = "127.0.0.1",
                    ["port"] = exitPort,
                    ["waitSeconds"] = 20,
                });
                Assert.Equal("paused", McpWindowTests.Json(attached2).GetProperty("state").GetString());

                // Continue -> JVM exits on its own -> IDE transitions to idle automatically without calling stop!
                CallToolResult continued = await McpWindowTests.CallAsync(agent, McpTools.DebugContinue, new() { ["waitSeconds"] = 15 });
                Assert.Equal("idle", McpWindowTests.Json(continued).GetProperty("state").GetString());
                await McpWindowTests.Pumped(() => window.Session?.IsDebugging == false, TimeSpan.FromSeconds(10));
                Assert.False(window.Session!.IsDebugging);
                await exitJvm.WaitForExitAsync(Cancel).WaitAsync(TimeSpan.FromSeconds(10) * TestRun.TimeScale, Cancel);
                Assert.Equal(0, exitJvm.ExitCode);
            }
            finally
            {
                try { if (!exitJvm.HasExited) exitJvm.Kill(entireProcessTree: true); } catch { }
            }
        }
        finally
        {
            try { if (!liveJvm.HasExited) liveJvm.Kill(entireProcessTree: true); } catch { }
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    private static int FreeLoopbackPort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<EditorWindow> OpenedAsync(string folder, string? file)
    {
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.AgentsUnattended = true;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(folder, Cancel);
        if (file is not null)
        {
            window.OpenSource(file);
        }
        return window;
    }

    private static string CreateIdeaProject()
    {
        string folder = TestFolders.Create("wayfarer-mcp-idea4-");
        Directory.CreateDirectory(Path.Combine(folder, ".idea"));
        Directory.CreateDirectory(Path.Combine(folder, "src"));
        Jdk jdk = JdkEnvironment.Current.Registry.All().First();
        File.WriteAllText(Path.Combine(folder, ".idea", "misc.xml"), $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <project version="4">
              <component name="ProjectRootManager" version="2" languageLevel="JDK_21" project-jdk-name="{jdk.Name}" project-jdk-type="JavaSDK">
                <output url="file://$PROJECT_DIR$/out" />
              </component>
            </project>
            """);
        File.WriteAllText(Path.Combine(folder, ".idea", "modules.xml"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <project version="4">
              <component name="ProjectModuleManager">
                <modules>
                  <module fileurl="file://$PROJECT_DIR$/demo.iml" filepath="$PROJECT_DIR$/demo.iml" />
                </modules>
              </component>
            </project>
            """);
        File.WriteAllText(Path.Combine(folder, "demo.iml"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <module type="JAVA_MODULE" version="4">
              <component name="NewModuleRootManager" inherit-compiler-output="true">
                <content url="file://$MODULE_DIR$">
                  <sourceFolder url="file://$MODULE_DIR$/src" isTestSource="false" />
                </content>
                <orderEntry type="inheritedJdk" />
                <orderEntry type="sourceFolder" forTests="false" />
              </component>
            </module>
            """);
        File.WriteAllText(Path.Combine(folder, "src", "Main.java"), "public class Main { public static void main(String[] args) {} }\n");
        return folder;
    }

    private sealed class FakeMavenHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string query = request.RequestUri?.Query ?? string.Empty;
            string json = query.Contains("core=gav", StringComparison.Ordinal)
                ? """{"response":{"docs":[{"v":"2.11.0","timestamp":2000},{"v":"2.10.1","timestamp":1000}]}}"""
                : """{"response":{"docs":[{"g":"com.google.code.gson","a":"gson","latestVersion":"2.11.0"}]}}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }
}
