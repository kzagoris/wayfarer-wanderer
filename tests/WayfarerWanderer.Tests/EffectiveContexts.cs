using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What each source set of a build is compiled and run with, as lines of text: a refactoring of the model that changes
/// none of it leaves every line as it was. A line says whose it is and its place in its list, so a changed order, an entry twice
/// or one too many are each a different text. The project's folder is <c>&lt;root&gt;</c>, and the generation and the files' stamps
/// are left out, and an annotation processor's options and a compiler's arguments are told by a hash, as one may be a secret; everything else stands as the
/// model has it.</summary>
internal static class EffectiveContexts
{
    public static IReadOnlyList<string> Of(WorkspaceSnapshot snapshot)
    {
        Writer to = new(snapshot.Root);
        to.Line("workspace", $"{snapshot.BuildSystem} build {to.At(snapshot.BuildFile)} output {to.At(snapshot.OutputRoot)} partly old {snapshot.IsPartlyOld}");
        to.List("workspace build", snapshot.Builds, build => $"{build.Path} is {to.Build(build.Key)}");
        to.Line("workspace tooling", to.Jdk(snapshot.ToolingToolchain));
        to.List("workspace input", snapshot.BuildInputs, input => to.At(input.Path) + (input.Length < 0 ? " absent" : ""));
        to.List("workspace task", snapshot.Tasks, task => task);
        to.List("workspace main", snapshot.MainClasses, main => $"{main.ClassName} of {main.SourceSet}");
        foreach (JvmModule module in snapshot.Modules)
        {
            string of = module.Id;
            to.Line(of, $"module {module.Name} in {to.At(module.Root)}");
            to.Line($"{of} key", to.Module(module.Key));
            to.Line($"{of} problem", module.Problem is { } problem ? to.Text(problem) : "none");
            to.Line($"{of} import JDK", to.Jdk(module.ImportToolchain));
            to.Line($"{of} compile JDK", to.Jdk(module.CompileToolchain));
            to.Line($"{of} runtime JDK", to.Jdk(module.RuntimeToolchain));
            to.List($"{of} profile", module.ActiveProfiles, profile => profile);
            to.List($"{of} absent library", module.AbsentLibraries, to.At);
            to.List($"{of} sibling", module.Siblings, sibling => $"{sibling.Module} type {sibling.Type} classifier {sibling.Classifier} scope {sibling.Scope}");
            to.List($"{of} sibling target", module.Siblings, sibling => sibling.Target is { } used ? to.Module(used) : $"unresolved, {sibling.Unresolved}");
            to.List($"{of} task", module.Tasks, task => task);
            to.List($"{of} main", module.MainClasses, main => $"{main.ClassName} of {main.SourceSet} in {to.At(main.SourcePath)}{(main.Configured ? " configured" : "")}");
            foreach (JvmSourceSet set in module.SourceSets) Set(to, set);
            // The module's own views, which run, test and the language servers still read.
            to.List($"{of} module root", module.SourceRoots, root => $"{root.Kind} {to.At(root.Path)}");
            to.List($"{of} module compile", module.Classpath.Compile, to.At);
            to.List($"{of} module test", (module.SourceSet("test") ?? module.SourceSets.FirstOrDefault(set => set.IsTest))?.RuntimeClasspath.Select(entry => entry.Path).ToArray() ?? [], to.At);
            to.List($"{of} module runtime", module.Classpath.Runtime, to.At);
            foreach (JvmCompilation compilation in module.Compilations) Compilation(to, module, compilation);
            if (module.Platforms is { } platforms) Platforms(to, module, platforms);
        }
        return to.Lines;
    }

    /// <summary>What only the Kotlin server's projection goes by, each line of which is said to be a platform's.</summary>
    private static void Platforms(Writer to, JvmModule module, JvmPlatforms platforms)
    {
        string of = $"{module.Id} platform";
        to.List($"{of} target", platforms.Targets, target => $"{target.Name} for {target.Platform} {target.Wasm ?? "-"}");
        if (platforms.Android is { } android)
        {
            to.Line($"{of} android", $"plugin {android.PluginVersion ?? "-"} variant {android.Selected ?? "-"} {android.SelectedBy?.ToString() ?? "-"} {to.Text(android.Unselected ?? "-")} "
                + $"SDK {to.At(android.Sdk)} {to.Text(android.Unknown ?? "-")}");
            to.List($"{of} variant", android.Variants, variant => variant);
            to.List($"{of} boot", android.BootClasspath, to.At);
        }
        foreach (JvmSourceSet set in platforms.SourceSets)
        {
            Set(to, set, "platform ");
            string own = $"platform {set.Id}";
            JvmKotlinSet kotlin = set.Kotlin!;
            string Used(JvmUsedSet used) => used.Target is { } target ? to.Set(target) : $"unresolved, {to.Text(used.Unresolved!)}";
            to.List($"{own} target", platforms.TargetsOf(set.Key), target => target.Name);
            to.List($"{own} refines", kotlin.DependsOn, to.Set);
            to.List($"{own} friend", kotlin.Friends, Used);
            to.List($"{own} uses", kotlin.Uses, Used);
            to.List($"{own} made", kotlin.Made, made => $"{to.At(made.Path)} by [{string.Join(", ", made.Producers)}]");
            to.List($"{own} made by", set.CompileClasspath, entry => entry.MadeBy is { } made ? $"{made.Name} for {made.Target} {made.Variant ?? "-"} of {to.Module(made.Module)}" : "-");
            to.Line($"{own} own", kotlin.Compile is { } compile ? $"{compile.Name} for {compile.Target} {compile.Variant ?? "-"}" : "shared");
            to.Line($"{own} unknown", to.Text(kotlin.Unknown ?? "nothing"));
            if (kotlin.Settings is { } settings) Kotlin(to, own, settings);
        }
        foreach (JvmCompilation compilation in platforms.Compilations) Compilation(to, module, compilation, $" platform {compilation.Target} {compilation.Variant ?? "-"}");
    }

    /// <summary>The Java server's projects, as they come of a snapshot and what is on disk.</summary>
    public static IReadOnlyList<string> Of(string root, IReadOnlyList<JdtProject> projects)
    {
        Writer to = new(root);
        foreach (JdtProject project in projects)
        {
            string of = project.Name;
            to.Line(of, $"project of {project.Set} in {project.Module} at {to.At(project.ModuleRoot)} test {project.Test}");
            to.Line($"{of} compiler", $"JDK {to.At(project.Jdk)} level {Said(project.Level)} release {project.Release} preview {project.Preview} "
                + $"parameters {project.Parameters} encoding {project.Encoding ?? "-"} modular {project.Modular}");
            to.List($"{of} root", project.Roots, source => $"{to.At(source.Path)} includes [{string.Join(", ", source.Includes)}] excludes [{string.Join(", ", source.Excludes)}]"
                + (source.Generated ? " generated" : "") + (source.Shared ? " shared" : ""));
            to.List($"{of} entry", project.Entries, entry => (entry.Project is { } used ? $"project {used}" : to.At(entry.Path))
                + $" sources {to.At(entry.Sources)}" + (entry.Closed ? " closed" : "") + (entry.Module ? " module" : ""));
            to.List($"{of} add-exports", project.AddExports, export => export);
            to.List($"{of} add-reads", project.AddReads, read => read);
            to.List($"{of} processor path", project.Processing?.Path, to.At);
            to.List($"{of} processor", project.Processing?.Processors, processor => processor);
            to.List($"{of} processor option", to.Options(project.Processing?.Options), option => option);
        }
        return to.Lines;
    }

    /// <summary>Fails at the first line that differs, naming whose it is.</summary>
    public static void Same(IReadOnlyList<string> expected, IReadOnlyList<string> actual)
    {
        if (FirstDivergence(expected, actual) is { } said) Assert.Fail(said);
    }

    /// <summary>Where two dumps part, in words; null where they are one.</summary>
    public static string? FirstDivergence(IReadOnlyList<string> expected, IReadOnlyList<string> actual)
    {
        int at = 0;
        while (at < expected.Count && at < actual.Count && expected[at] == actual[at]) at++;
        if (at == expected.Count && at == actual.Count) return null;
        static string Line(IReadOnlyList<string> lines, int at) => at < lines.Count ? lines[at] : "(nothing more)";
        return $"The contexts first differ at line {at + 1} of {expected.Count} expected and {actual.Count} actual:\n"
            + $"  expected: {Line(expected, at)}\n  actual:   {Line(actual, at)}\n  after:    {(at == 0 ? "(the start)" : expected[at - 1])}";
    }

    private static void Set(Writer to, JvmSourceSet set, string platform = "")
    {
        string of = platform + set.Id;
        to.Line(of, $"set {set.Name} test {set.IsTest}");
        to.Line($"{of} key", to.Set(set.Key));
        to.List($"{of} root", set.Roots, root => $"{root.Kind} {to.At(root.Path)}");
        to.List($"{of} output", set.Outputs, to.At);
        to.List($"{of} compile", set.CompileClasspath, to.Entry);
        to.List($"{of} runtime", set.RuntimeClasspath, to.Entry);
        // Beside the entries, which read as they did before a set had a key.
        to.List($"{of} compile target", set.CompileClasspath, to.Target);
        to.List($"{of} runtime target", set.RuntimeClasspath, to.Target);
        to.List($"{of} unresolved", set.Unresolved, entry => $"{entry.Scope} library {entry.Coordinates ?? "-"}, {to.Text(entry.Why)}");
        to.Line($"{of} JDK", to.Jdk(set.Jdk));
        to.List($"{of} generator", set.Generators, generator => $"{to.At(generator.Path)} by [{string.Join(", ", generator.Producers)}]");
        to.List($"{of} language", set.Languages, language => $"{language.Language} by {language.Task ?? "-"} in [{string.Join(", ", language.Folders.Select(to.At))}]");
        if (set.Compile is { } own) to.Line($"{of} own compilation", own.Name);
        Compiler(to, of, set.Compiler);
    }

    /// <summary>What the build compiles, beside the sets, which read as they did before it was said. Its arguments are told by a
    /// hash each, as one may be a secret.</summary>
    private static void Compilation(Writer to, JvmModule module, JvmCompilation compilation, string platform = "")
    {
        string of = $"{module.Id}{platform} compilation {compilation.Key.Name}";
        to.Line(of, $"{compilation.Language} for {compilation.Target} test {compilation.IsTest} by {compilation.Selector ?? "-"}");
        to.Line($"{of} key", $"{compilation.Key.Name} of {to.Module(compilation.Key.Module)}");
        to.List($"{of} set", compilation.Sets, to.Set);
        to.Line($"{of} unplaced", compilation.Unplaced is { } unplaced ? to.Text(unplaced) : "none");
        to.List($"{of} output", compilation.Outputs, to.At);
        to.Line($"{of} JDK", to.Jdk(compilation.Jdk));
        to.Line($"{of} unknown", compilation.Unknown is { } unknown ? to.Text(unknown) : "nothing");
        if (compilation.Kotlin is { } kotlin) Kotlin(to, of, kotlin);
        else Compiler(to, of, compilation.Options);
        if (compilation.Options is not { } options) return;
        to.List($"{of} argument", options.Arguments, to.Hash);
        to.List($"{of} other argument", options.OtherArguments, to.Hash);
        foreach (JvmOption option in Enum.GetValues<JvmOption>())
            if (options.OriginOf(option) is { Origin: not JvmOptionOrigin.Unknown } source) to.Line($"{of} origin", $"{option} {source.Origin} over {to.Text(source.Overrides ?? "nothing")}");
    }

    /// <summary>What is null has no line of its own but in the origins: nothing said for one that nothing sets, else why it is. What an
    /// argument says is told by a hash, as the argument is.</summary>
    private static void Kotlin(Writer to, string of, JvmKotlinSettings kotlin)
    {
        // An argument's words are read out of it as they are, so what is in none is no argument's.
        bool IsArgued(string word) => word.Length > 0 && kotlin.Arguments?.Any(argument => argument.Contains(word, StringComparison.Ordinal)) == true;
        string Word(string? word) => word is null ? "-" : IsArgued(word) ? to.Hash(word) : word;
        string At(string path) => IsArgued(path) ? to.Hash(path) : to.At(path);
        to.Line($"{of} kotlin", $"plugin {kotlin.PluginVersion ?? "-"} language {Word(kotlin.LanguageVersion)} api {Word(kotlin.ApiVersion)} target {Word(kotlin.JvmTarget)} "
            + $"module {Word(kotlin.ModuleName)} JDK home {(kotlin.JdkHome is { } home ? At(home) : "-")} release {Word(kotlin.JdkRelease)} no JDK {Flag(kotlin.NoJdk)} no stdlib {Flag(kotlin.NoStdlib)} "
            + $"no reflect {Flag(kotlin.NoReflect)} parameters {Flag(kotlin.JavaParameters)} progressive {Flag(kotlin.Progressive)} JVM default {Word(kotlin.JvmDefault)} "
            + $"warnings as errors {Flag(kotlin.AllWarningsAsErrors)}");
        to.List($"{of} opt-in", kotlin.OptIn, Word);
        to.List($"{of} argument", kotlin.Arguments, to.Hash);
        to.List($"{of} other argument", kotlin.OtherArguments, to.Hash);
        to.List($"{of} plugin classpath", kotlin.PluginClasspath, At);
        to.List($"{of} plugin option", kotlin.PluginOptions, option => $"{Word(option.Plugin)} {Word(option.Key)} {to.Hash(option.Value)}");
        to.List($"{of} friend", kotlin.Friends, friend => $"{At(friend.Path)} of {(friend.Sets.Count == 0 ? "no set" : string.Join(", ", friend.Sets.Select(to.Set)))}");
        to.List($"{of} generated", kotlin.Generated, to.At);
        to.List($"{of} Java output", kotlin.JavaOutputs, to.At);
        foreach (JvmKotlinOption option in Enum.GetValues<JvmKotlinOption>())
            if (kotlin.SourceOf(option) is { } source)
                // It names the setting that an argument wins over, or the argument that another does.
                to.Line($"{of} origin", $"{option} {source.Origin} over {(source.Overrides is not { } over ? "nothing" : over.StartsWith('-') || over.Split(' ', 2) is [_, var word] && IsArgued(word) ? to.Hash(over) : to.Text(over))}");
    }

    private static string Flag(bool? flag) => flag?.ToString() ?? "-";

    private static void Compiler(Writer to, string of, JvmCompilerSettings? compiler)
    {
        if (compiler is null)
        {
            to.Line($"{of} compiler", "-");
            return;
        }
        to.Line($"{of} compiler", $"source {Said(compiler.Source)} target {Said(compiler.Target)} release {Said(compiler.Release)} preview {compiler.Preview} "
            + $"parameters {compiler.Parameters} encoding {compiler.Encoding ?? "-"} processing {compiler.Processing} "
            + $"generated {to.At(compiler.GeneratedSources)} source output {to.At(compiler.SourceOutput)}");
        to.List($"{of} include", compiler.Includes, pattern => pattern);
        to.List($"{of} exclude", compiler.Excludes, pattern => pattern);
        to.List($"{of} add-exports", compiler.AddExports, export => export);
        to.List($"{of} add-reads", compiler.AddReads, read => read);
        to.List($"{of} add-modules", compiler.AddModules, module => module);
        to.List($"{of} module path", compiler.ModulePath, to.At);
        to.List($"{of} processor path", compiler.ProcessorPath, to.At);
        to.List($"{of} processor", compiler.Processors, processor => processor);
        to.List($"{of} processor option", to.Options(compiler.ProcessorOptions), option => option);
    }

    private static string Said(int? level) => level?.ToString(CultureInfo.InvariantCulture) ?? "-";

    private sealed class Writer(string root)
    {
        private readonly string[] roots = [.. new[] { Path.GetFullPath(root), PathNames.Canonical(root) }.Distinct(StringComparer.Ordinal)];

        public List<string> Lines { get; } = [];

        public void Line(string of, string said) => Lines.Add($"{of}: {said}");

        /// <summary>One line for each item, in order; an empty list and one the build does not give are told apart.</summary>
        public void List<T>(string of, IReadOnlyList<T>? items, Func<T, string> say)
        {
            if (items is not { Count: > 0 }) Line(of, items is null ? "-" : "none");
            else for (int at = 0; at < items.Count; at++) Line($"{of}[{at}]", say(items[at]));
        }

        public string Entry(JvmClasspathEntry entry) => $"{At(entry.Path)} library {entry.Coordinates ?? "-"} set {entry.ModuleRef ?? "-"}";

        /// <summary>Which source set an entry is made of, a library being none's.</summary>
        public string Target(JvmClasspathEntry entry) => entry.Target is { } used ? Set(used) : entry.Unresolved is { } why ? $"unresolved, {Text(why)}" : "library";

        public string Build(JvmBuildKey key) => $"{At(key.Root)} of {key.Owner.System} {At(key.Owner.Root)} {key.Owner.EntryFile}";

        public string Module(JvmModuleKey key) => $"{key.Path} in {At(key.Build.Root)}";

        public string Set(JvmSourceSetKey key) => $"{key.Name} of {Module(key.Module)}";

        public string Jdk(JvmToolchain? jdk) => jdk is null ? "-" : $"{At(jdk.Home)} version {Said(jdk.LanguageVersion)} vendor {jdk.Vendor ?? "-"} asks "
            + (jdk.Requirement is { } asked ? $"{asked.Name ?? "-"} {Said(asked.Feature)} {asked.Vendor ?? "-"} by {asked.Source}" : "nothing");

        /// <summary>A path as the model has it, one in the project from <c>&lt;root&gt;</c> with forward slashes.</summary>
        public string At(string? path)
        {
            if (path is null) return "-";
            string? inside = roots.FirstOrDefault(root => PathNames.Within(path, root));
            return inside is null ? path : "<root>" + path[inside.Length..].Replace('\\', '/');
        }

        /// <summary>Words that may name the project's folder, or a path in it: not one that only starts as it does
        /// (<c>C:\work.backup</c>), nor the end of another (<c>/other/work</c>).</summary>
        public string Text(string said) => roots.Aggregate(said, (text, root) =>
            Regex.Replace(text, @"(?:(?<=file:/{2,3})|(?<![\w.\-/\\]))" + Regex.Escape(root) + @"(?=[\\/\s:;,'"")\]]|\.(?:\s|$)|$)", "<root>",
                PathNames.Comparison == StringComparison.Ordinal ? RegexOptions.None : RegexOptions.IgnoreCase));

        /// <summary>A processor's options by name, as a map has no order of its own, each value a short hash of it.</summary>
        public string[]? Options(IReadOnlyDictionary<string, string>? options) => options is null ? null : [.. options.OrderBy(option => option.Key, StringComparer.Ordinal)
            .Select(option => $"{option.Key} {Hash(option.Value)}")];

        public string Hash(string value) => $"sha256 {Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Text(value))))[..12]}";
    }
}
