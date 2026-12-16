namespace WayfarerWanderer.Jvm;

/// <summary>How the build runs annotation processors over a source set.</summary>
public enum JvmProcessing
{
    /// <summary>As javac does unasked: those on the compile classpath, and none from JDK 23 on.</summary>
    Default,

    /// <summary>The build asks for it, or names the processors or the path they are on.</summary>
    On,

    /// <summary>Turned off (<c>-proc:none</c>).</summary>
    Off,
}

/// <summary>How the build compiles a source set's Java: the one compile that makes its outputs, its raw arguments read
/// into what they say. Levels are feature releases (8 for <c>1.8</c>).</summary>
public sealed record JvmCompilerSettings
{
    public int? Source { get; init; }

    public int? Target { get; init; }

    /// <summary><c>--release</c>: compiled against that Java's own API, whatever JDK compiles it.</summary>
    public int? Release { get; init; }

    public bool Preview { get; init; }

    /// <summary>Whether parameter names are kept in the classes (<c>-parameters</c>).</summary>
    public bool Parameters { get; init; }

    public string? Encoding { get; init; }

    /// <summary>Ant patterns under each source root; none means every file.</summary>
    public IReadOnlyList<string> Includes { get; init; } = [];

    public IReadOnlyList<string> Excludes { get; init; } = [];

    /// <summary>The values of <c>--add-exports</c>: <c>module/package=reader</c>.</summary>
    public IReadOnlyList<string> AddExports { get; init; } = [];

    /// <summary>The values of <c>--add-reads</c>: <c>module=read</c>.</summary>
    public IReadOnlyList<string> AddReads { get; init; } = [];

    public IReadOnlyList<string> AddModules { get; init; } = [];

    /// <summary>The module path the build gives the compile itself (<c>--module-path</c>): files as it names them. Null where
    /// it leaves the split to the build tool.</summary>
    public IReadOnlyList<string>? ModulePath { get; init; }

    public JvmProcessing Processing { get; init; }

    /// <summary>Where processors are looked for; null for the compile classpath.</summary>
    public IReadOnlyList<string>? ProcessorPath { get; init; }

    /// <summary>The processors named; none means every one found.</summary>
    public IReadOnlyList<string> Processors { get; init; } = [];

    public IReadOnlyDictionary<string, string> ProcessorOptions { get; init; } = new Dictionary<string, string>();

    /// <summary>The folder the build has processors write sources to.</summary>
    public string? GeneratedSources { get; init; }

    /// <summary>The folder the build has processors write to in place of <see cref="GeneratedSources"/> (javac's <c>-s</c>), as
    /// it names it: from the module's folder where it is relative. One in the source tree is kept in Git with what is in it.</summary>
    public string? SourceOutput { get; init; }

    /// <summary>The level the Java is written in.</summary>
    public int? Level => Release ?? Source ?? Target;

    /// <summary>Reads what a build said of a compile. An argument says more than the setting beside it, as it does to javac,
    /// which is given both, the arguments last.</summary>
    public static JvmCompilerSettings From(HostCompiler said)
    {
        ArgumentNullException.ThrowIfNull(said);
        int? source = Feature(said.Source), target = Feature(said.Target), release = Feature(said.Release);
        bool preview = said.Preview, parameters = said.Parameters;
        string? encoding = said.Encoding, sourceOutput = null;
        JvmProcessing processing = said.Proc switch
        {
            "none" => JvmProcessing.Off,
            "only" or "full" => JvmProcessing.On,
            _ => said.ProcessorPath is { Count: > 0 } || said.Processors is { Count: > 0 } ? JvmProcessing.On : JvmProcessing.Default,
        };
        // Named and empty, as Gradle's is where a module has no processors: javac is given -proc:none.
        if (said.ProcessorPath is { Count: 0 } && processing == JvmProcessing.Default) processing = JvmProcessing.Off;
        IReadOnlyList<string>? path = said.ProcessorPath, modulePath = null;
        List<string> processors = [.. said.Processors ?? []], exports = [], reads = [], modules = [];
        Dictionary<string, string> options = new(StringComparer.Ordinal);

        Queue<string> rest = new(said.Arguments ?? []);
        while (rest.TryDequeue(out string? argument))
        {
            // --name=value and --name value are one thing to javac.
            string name = argument, value = "";
            if (argument.StartsWith("--", StringComparison.Ordinal) && argument.IndexOf('=') is > 0 and var equals)
                (name, value) = (argument[..equals], argument[(equals + 1)..]);
            string Value() => value.Length > 0 ? value : rest.TryDequeue(out string? next) ? next : "";
            switch (name)
            {
                case "--enable-preview": preview = true; break;
                case "-parameters": parameters = true; break;
                case "-proc:none": processing = JvmProcessing.Off; break;
                case "-proc:full" or "-proc:only": processing = JvmProcessing.On; break;
                case "--release": release = Feature(Value()) ?? release; break;
                case "-source" or "--source": source = Feature(Value()) ?? source; break;
                case "-target" or "--target": target = Feature(Value()) ?? target; break;
                case "-encoding": encoding = Value() is { Length: > 0 } named ? named : encoding; break;
                case "--add-exports": exports.Add(Value()); break;
                case "--add-reads": reads.Add(Value()); break;
                case "--add-modules": modules.AddRange(Value().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); break;
                case "-processor":
                    // The last one said is the one javac takes.
                    processors.Clear();
                    processors.AddRange(Value().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    if (processing == JvmProcessing.Default) processing = JvmProcessing.On;
                    break;
                case "-processorpath" or "--processor-path" or "--processor-module-path":
                    path = Value().Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (processing == JvmProcessing.Default) processing = JvmProcessing.On;
                    break;
                case "-p" or "--module-path": modulePath = [.. Value().Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]; break;
                case "-s": sourceOutput = Value() is { Length: > 0 } written ? written : sourceOutput; break;
                // Each takes a value of its own that is no option.
                case "-d" or "-h" or "-cp" or "-classpath" or "--class-path" or "-sourcepath" or "--source-path"
                    or "--module-source-path" or "--patch-module" or "--limit-modules" or "--system" or "--module" or "-m" or "--module-version"
                    or "-Xmaxerrs" or "-Xmaxwarns" or "-bootclasspath" or "-extdirs" or "-endorseddirs":
                    _ = Value(); break;
                default:
                    if (name.StartsWith("-A", StringComparison.Ordinal) && name.Length > 2)
                    {
                        string option = argument[2..];
                        int at = option.IndexOf('=');
                        options[at < 0 ? option : option[..at]] = at < 0 ? "" : option[(at + 1)..];
                    }
                    break;
            }
        }
        return new JvmCompilerSettings
        {
            Source = release is null ? source : null, Target = release is null ? target : null, Release = release, Preview = preview,
            Parameters = parameters, Encoding = encoding, Includes = said.Includes ?? [], Excludes = said.Excludes ?? [],
            AddExports = exports, AddReads = reads, AddModules = modules, ModulePath = modulePath, Processing = processing, ProcessorPath = path,
            Processors = processors, ProcessorOptions = options, GeneratedSources = said.Generated, SourceOutput = sourceOutput,
        };
    }

    private static int? Feature(string? level)
    {
        if (level is null) return null;
        string digits = level.Trim();
        if (digits.StartsWith("1.", StringComparison.Ordinal)) digits = digits[2..];
        int end = 0;
        while (end < digits.Length && char.IsAsciiDigit(digits[end])) end++;
        return int.TryParse(digits[..end], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int feature) ? feature : null;
    }
}
