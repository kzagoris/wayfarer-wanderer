using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Passenger.Core;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>All that the IDE makes of an import now, in lines that name no machine: the model's own views, which file is of which set, what is run and tested, what the Explorer
/// marks, and what both language servers are told as they start and as a build changes. It uses nothing that is newer than commit 504afb7e, whose own words of the fixtures
/// are kept in <c>fixtures/jvm/production</c>: to have those of another commit, this file is put beside its tests and <see cref="OfAsync"/> asked there.</summary>
internal static partial class ProductionView
{
    /// <summary>What says something of the machine's JDKs, is long and no more than names, or says that there is none.</summary>
    [GeneratedRegex(@"^(workspace tooling|workspace input\[|(workspace|[.\w:-]+) task(\[|:)|.* (origin\[|JDK:|jdk:)|.*: (none|-)$)")]
    private static partial Regex Left { get; }

    [GeneratedRegex(@"^(platform |[.\w:-]+ platform )")]
    private static partial Regex OfPlatforms { get; }

    public static async Task<IReadOnlyList<string>> OfAsync(WorkspaceSnapshot snapshot, IEnumerable<string> inputs, CancellationToken cancel)
    {
        string root = snapshot.Root;
        List<string> lines = [.. EffectiveContexts.Of(snapshot).Where(line => !Left.IsMatch(line) && !OfPlatforms.IsMatch(line))];
        // The machine's own Gradle settings are none of the build's.
        lines.AddRange(inputs.Where(input => PathNames.IsUnder(input, root)).Select(input => $"input {input}"));
        WorkspaceQueries queries = snapshot.Queries;
        string[] skipped = ["build", ".gradle", ".kotlin", ".state", "gradle"];
        string[] files = [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(file => Path.GetExtension(file) is ".kt" or ".java" or ".kts"
            && !Path.GetRelativePath(root, file).Split('\\', '/').Any(skipped.Contains)).Order(StringComparer.Ordinal)];
        foreach (string file in files)
        {
            JvmFileContexts of = queries.ContextsFor(file);
            lines.Add($"file {file}: {queries.Has(file)} {queries.InSourceFolder(file)} {queries.InGeneratedFolder(file)} "
                + $"[{string.Join(", ", of.Members.Select(member => $"{member.Module.Id} {member.Set?.Id} {member.Folder} {member.Role}"))}] "
                + $"[{string.Join(", ", of.Contexts.Select(context => $"{context.Compilation.Key.Name} of {context.Compilation.Key.Module.Path}"))}]");
            (JvmTarget? own, string? none) = JvmTarget.ForFile(snapshot, file);
            lines.Add($"file {file} target: {Target(own)} {none}");
        }
        foreach (JvmModule module in snapshot.Modules)
        {
            (JvmTarget? target, string? whyNot) = JvmTarget.ForTests(snapshot, new(JvmBuildSystem.Gradle, module.Id, "example.PlatformTest"));
            lines.Add($"test {module.Id}: {Target(target)} {whyNot}");
            foreach (string main in module.MainClasses.Select(main => main.ClassName).DefaultIfEmpty("example.Main"))
            {
                (target, whyNot) = JvmTarget.ForLaunch(snapshot, new JvmLaunchConfiguration { Name = main, Module = module.Id, MainClass = main });
                lines.Add($"launch {module.Id} {main}: {Target(target)} {whyNot}");
            }
        }
        foreach ((string folder, ExplorerMark mark) in ExplorerMarks.Of(snapshot, cancel).Folders.OrderBy(mark => mark.Key, StringComparer.Ordinal)) lines.Add($"tree {folder}: {mark}");
        await ServersAsync(lines, snapshot, cancel);
        return [.. lines.Select(line => Clean(line, snapshot.Root))];
    }

    private static string Target(JvmTarget? target) => target is null ? "none"
        : $"{target.Selector} {target.SetName} {target.Task} in {target.WorkingDirectory} outputs [{string.Join(", ", target.Outputs)}] classpath [{string.Join(", ", target.Classpath)}] runtime [{string.Join(", ", target.Runtime)}]";

    private static async Task ServersAsync(List<string> lines, WorkspaceSnapshot snapshot, CancellationToken cancel)
    {
        string state = TestFolders.Create("wayfarer-production-");
        object[] folders = [new { uri = new Uri(snapshot.Root).AbsoluteUri, name = "project" }];
        await KotlinAsync(lines, snapshot, cancel);
        foreach (string language in new[] { "java" })
        {
            JsonNode start = JsonSerializer.SerializeToNode(JvmLanguageClient.InitializeParameters(snapshot.Root, folders, new JvmLanguageConfiguration(snapshot, language, state).Init(["bundle"])))!;
            start["processId"] = 0;
            // The formatter's file is written where the cache is, by a name of its content.
            if (start["initializationOptions"]?["settings"]?["java"]?["format"]?["settings"] is JsonObject formatter) formatter["url"] = "formatter";
            lines.Add($"server {language} start: {start.ToJsonString()}");
            string own = Path.Combine(state, language);
            Directory.CreateDirectory(own);
            InMemoryLanguageTransport told = new();
            await using (JvmLanguageClient client = JvmLanguageClient.Attach(told, language, snapshot.Root, snapshot, state: own)) await client.ReloadModelAsync(snapshot, cancel);
            foreach (JsonElement said in told.Sent) lines.Add($"server {language} reload: {said.GetRawText().Replace(JsonSerializer.Serialize(own)[1..^1], "<state>", StringComparison.Ordinal)}");
            foreach (string file in Directory.EnumerateFiles(own).Order(StringComparer.Ordinal))
            {
                JsonNode model = JsonNode.Parse(await File.ReadAllTextAsync(file, cancel))!;
                foreach (JsonNode? project in model["projects"]!.AsArray())
                {
                    project!["jdk"] = null;
                    lines.Add($"server {language} project: {project.ToJsonString()}");
                }
            }
        }
        TestFolders.Delete(state);
    }

    /// <summary>What the Kotlin server is told by the session that starts it and has it read a later import: its model's folder, and no build.</summary>
    private static async Task KotlinAsync(List<string> lines, WorkspaceSnapshot snapshot, CancellationToken cancel)
    {
        KotlinStandIn stand = new();
        Known known = new(snapshot);
        using WorkspaceImportSession imports = new(known);
        await using JvmLanguageSession session = new(snapshot.Root, "", null, (_, _) => throw new InvalidOperationException(), _ => null, _ => null, imports) { KotlinServer = stand.Install };
        await imports.RefreshAsync(snapshot.Root, cancel);
        await using (JvmLanguageClient client = await session.StartKotlinAsync(null, cancel))
        {
            // Found the same it is the very model there was, and the server is asked nothing; it is asked for another one.
            WorkspaceSnapshot had = imports.State.Current!;
            int sent = stand.Server(0).Sent.Count();
            Assert.Same(had, await imports.RefreshAsync(snapshot.Root, cancel));
            Assert.False(await session.ReloadKotlinAsync(client, had, cancel));
            Assert.Equal(sent, stand.Server(0).Sent.Count());
            known.Now = WithoutALibrary(snapshot);
            WorkspaceSnapshot another = (await imports.RefreshAsync(snapshot.Root, cancel))!;
            Assert.NotSame(had, another);
            Assert.False(await session.ReloadKotlinAsync(client, another, cancel));
        }
        string folder = new Uri(KotlinStandIn.FolderIn(stand.Options(0)[0])!).AbsoluteUri;
        foreach (JsonElement said in stand.Server(0).Sent.Where(said => said.TryGetProperty("method", out _)))
        {
            JsonNode told = JsonNode.Parse(said.GetRawText())!;
            bool starts = told["method"]!.GetValue<string>() == "initialize";
            if (starts)
            {
                told = told["params"]!;
                told["processId"] = 0;
                // Its index is in the state it was started with, here one of its own.
                Assert.EndsWith("index", told["initializationOptions"]!["indexDir"]!.GetValue<string>(), StringComparison.Ordinal);
                told["initializationOptions"]!["indexDir"] = "index";
                told["workspaceFolders"]![0]!["name"] = "project";
            }
            lines.Add($"server kotlin {(starts ? "start" : "reload")}: {told.ToJsonString().Replace(folder, "<model>", StringComparison.Ordinal)}");
        }
    }

    /// <summary>The model with one library fewer for each source set that has any.</summary>
    private static WorkspaceSnapshot WithoutALibrary(WorkspaceSnapshot snapshot)
    {
        static JvmSourceSet[] Fewer(IReadOnlyList<JvmSourceSet> sets) => [.. sets.Select(set => set with { CompileClasspath = [.. set.CompileClasspath.SkipLast(1)] })];
        return snapshot with
        {
            Modules = [.. snapshot.Modules.Select(module => module with { SourceSets = Fewer(module.SourceSets), Platforms = module.Platforms is { } platforms ? platforms with { SourceSets = Fewer(platforms.SourceSets) } : null })],
        };
    }

    private sealed class Known(WorkspaceSnapshot snapshot) : IWorkspaceImporter
    {
        public WorkspaceSnapshot Now { get; set; } = snapshot;

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken) => Task.FromResult(new WorkspaceCandidate(Now with { Generation = generation }));
    }

    /// <summary>A line with no folder of this machine in it: the build's is <c>&lt;root&gt;</c> and Gradle's own <c>&lt;gradle&gt;</c>.</summary>
    internal static string Clean(string line, string root)
    {
        string gradle = Environment.GetEnvironmentVariable("GRADLE_USER_HOME") is { Length: > 0 } home ? home : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gradle");
        foreach ((string path, string name) in new[] { (Path.GetFullPath(root), "<root>"), (PathNames.Canonical(root), "<root>"), (Path.GetFullPath(gradle), "<gradle>") })
            foreach (string form in new[] { new Uri(path).AbsoluteUri, JsonSerializer.Serialize(path)[1..^1], path, path.Replace('\\', '/') })
                line = line.Replace(form, name, PathNames.Comparison);
        return line.Replace("\\\\", "/", StringComparison.Ordinal).Replace('\\', '/');
    }
}
