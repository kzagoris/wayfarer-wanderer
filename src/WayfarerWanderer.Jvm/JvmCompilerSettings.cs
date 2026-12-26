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

    /// <summary>The processors run, and nothing is compiled (<c>-proc:only</c>).</summary>
    Only,
}

/// <summary>Where the value of a compiler's setting is known from.</summary>
public enum JvmOptionOrigin
{
    /// <summary>Nothing says it, so it is the compiler's own default; or something does and it could not be read.</summary>
    Unknown,

    /// <summary>The build's own files name it.</summary>
    Declared,

    /// <summary>The build tool evaluated it, and does not tell who set it.</summary>
    Effective,

    /// <summary>Wayfarer worked it out, as the build names none: a plugin's default, or IntelliJ's language level.</summary>
    Inferred,

    /// <summary>Nowhere: the version of the build's plugin has no such setting. Of a Kotlin compile's alone (<see cref="JvmKotlinSettings"/>).</summary>
    Unsupported,
}

/// <summary>The settings whose origin is kept (<see cref="JvmCompilerSettings.OriginOf"/>).</summary>
public enum JvmOption
{
    /// <summary>Whichever of the release, source and target is the level.</summary>
    Level,
    Source,
    Target,
    Release,
    Preview,
    Parameters,
    Encoding,
    Processing,
    ProcessorPath,
    Processors,
    GeneratedSources,
    SourceOutput,
    ModulePath,

    /// <summary>The arguments as a whole: with a list and an unknown origin, there are more that could not be read.</summary>
    Arguments,
}

/// <summary>Where a setting is from, and what the build says beside it that it wins over, in words (<c>source 21, target 21</c>);
/// null for nothing.</summary>
public sealed record JvmOptionSource(JvmOptionOrigin Origin, string? Overrides = null)
{
    /// <summary>Without what it wins over, which may be an argument.</summary>
    public override string ToString() => $"{nameof(JvmOptionSource)} {{ Origin = {Origin}, Overrides = {(Overrides is null ? "nothing" : "withheld")} }}";
}

/// <summary>How the build compiles Java, its raw arguments read into what they say. Levels are feature releases (8 for
/// <c>1.8</c>). The JDK that compiles is not among them (<see cref="JvmCompilation.Jdk"/>).</summary>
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

    /// <summary>The build's own arguments, in order, as raw as it has them: one may be a secret, so they are not to be shown or
    /// written anywhere. Null where the build gives no list, empty where it gives one with nothing in it.</summary>
    public IReadOnlyList<string>? Arguments { get; init; }

    /// <summary>Those of <see cref="Arguments"/> that none of the settings here says, in order, each with its value: as raw.</summary>
    public IReadOnlyList<string> OtherArguments { get; init; } = [];

    /// <summary>Where each setting is from, by its number; null for one that nothing says. An array, as a map keyed by an enum takes
    /// longer to make the first time than all of a kept model's settings do to read.</summary>
    private JvmOptionSource?[] Origins { get; init; } = new JvmOptionSource?[(int)JvmOption.Arguments + 1];

    /// <summary>Whether each setting is from where <paramref name="other"/> has it from, and wins over the same: one that nothing says is not one that is unknown.</summary>
    internal bool HasOriginsOf(JvmCompilerSettings other) => ReferenceEquals(Origins, other.Origins) || Enumerable.SequenceEqual(Origins, other.Origins);

    /// <summary>The level the Java is written in.</summary>
    public int? Level => Release ?? Source ?? Target;

    /// <summary>Where a setting is from, <see cref="JvmOptionOrigin.Unknown"/> for one that nothing says.</summary>
    public JvmOptionSource OriginOf(JvmOption option) =>
        Origins[(int)(option != JvmOption.Level ? option : Release is not null ? JvmOption.Release : Source is not null ? JvmOption.Source : JvmOption.Target)]
        ?? new(JvmOptionOrigin.Unknown);

    /// <summary>Reads what a build said of a compile. An argument says more than the setting beside it, as it does to javac,
    /// which is given both, the arguments last.</summary>
    public static JvmCompilerSettings From(HostCompiler said)
    {
        ArgumentNullException.ThrowIfNull(said);
        int? source = Feature(said.Source), target = Feature(said.Target), release = Feature(said.Release);
        bool preview = said.Preview ?? false, parameters = said.Parameters ?? false;
        string? encoding = said.Encoding, sourceOutput = null;
        JvmProcessing processing = said.Proc switch
        {
            "none" => JvmProcessing.Off,
            "only" => JvmProcessing.Only,
            "full" => JvmProcessing.On,
            _ => said.ProcessorPath is { Count: > 0 } || said.Processors is { Count: > 0 } ? JvmProcessing.On : JvmProcessing.Default,
        };
        // Named and empty, as Gradle's is where a module has no processors: javac is given -proc:none.
        if (said.ProcessorPath is { Count: 0 } && processing == JvmProcessing.Default) processing = JvmProcessing.Off;
        IReadOnlyList<string>? path = said.ProcessorPath, modulePath = null;
        List<string> processors = [.. said.Processors ?? []], exports = [], reads = [], modules = [], others = [];
        Dictionary<string, string> options = new(StringComparer.Ordinal);
        bool[] argued = new bool[(int)JvmOption.Arguments + 1];

        Queue<string> rest = new(said.Arguments ?? []);
        while (rest.TryDequeue(out string? argument))
        {
            // --name=value and --name value are one thing to javac.
            string name = argument;
            string? value = null;
            if (argument.StartsWith("--", StringComparison.Ordinal) && argument.IndexOf('=') is > 0 and var equals)
                (name, value) = (argument[..equals], argument[(equals + 1)..]);
            List<string> taken = [argument];
            string Value()
            {
                if (value is not null || !rest.TryDequeue(out string? next)) return value ?? "";
                taken.Add(next);
                return next;
            }
            // Whether a setting says what the argument does.
            bool Says(JvmOption option, bool read = true)
            {
                argued[(int)option] |= read;
                return read;
            }
            bool Level(JvmOption option, ref int? level)
            {
                int? given = Feature(Value());
                level = given ?? level;
                return Says(option, given is not null);
            }
            bool told = true;
            switch (name)
            {
                case "--enable-preview": preview = Says(JvmOption.Preview); break;
                case "-parameters": parameters = Says(JvmOption.Parameters); break;
                case "-proc:none": processing = JvmProcessing.Off; Says(JvmOption.Processing); break;
                case "-proc:full": processing = JvmProcessing.On; Says(JvmOption.Processing); break;
                case "-proc:only": processing = JvmProcessing.Only; Says(JvmOption.Processing); break;
                case "--release": told = Level(JvmOption.Release, ref release); break;
                case "-source" or "--source": told = Level(JvmOption.Source, ref source); break;
                case "-target" or "--target": told = Level(JvmOption.Target, ref target); break;
                case "-encoding":
                    told = Says(JvmOption.Encoding, Value() is { Length: > 0 } named && (encoding = named) is not null);
                    break;
                case "--add-exports": exports.Add(Value()); break;
                case "--add-reads": reads.Add(Value()); break;
                case "--add-modules": modules.AddRange(Value().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); break;
                case "-processor":
                    // The last one said is the one javac takes.
                    processors.Clear();
                    processors.AddRange(Value().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    Says(JvmOption.Processors);
                    if (processing == JvmProcessing.Default) processing = JvmProcessing.On;
                    break;
                case "-processorpath" or "--processor-path" or "--processor-module-path":
                    path = Value().Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    Says(JvmOption.ProcessorPath);
                    if (processing == JvmProcessing.Default) processing = JvmProcessing.On;
                    break;
                case "-p" or "--module-path":
                    modulePath = [.. Value().Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
                    Says(JvmOption.ModulePath);
                    break;
                case "-s":
                    told = Says(JvmOption.SourceOutput, Value() is { Length: > 0 } written && (sourceOutput = written) is not null);
                    break;
                // Each takes a value of its own that is no option.
                case "-d" or "-h" or "-cp" or "-classpath" or "--class-path" or "-sourcepath" or "--source-path"
                    or "--module-source-path" or "--patch-module" or "--limit-modules" or "--system" or "--module" or "-m" or "--module-version"
                    or "-Xmaxerrs" or "-Xmaxwarns" or "-bootclasspath" or "-extdirs" or "-endorseddirs":
                    _ = Value();
                    told = false;
                    break;
                default:
                    if (name.StartsWith("-A", StringComparison.Ordinal) && name.Length > 2)
                    {
                        string option = argument[2..];
                        int at = option.IndexOf('=');
                        options[at < 0 ? option : option[..at]] = at < 0 ? "" : option[(at + 1)..];
                    }
                    else told = false;
                    break;
            }
            if (!told) others.AddRange(taken);
        }

        JvmOptionSource?[] origins = new JvmOptionSource?[argued.Length];
        bool IsArgued(JvmOption option) => argued[(int)option];
        // An argument that is read is from where the rest is, though others may not be. What it wins over is only what is not the same.
        void From(JvmOption option, string name, bool isSaid, params string?[] beside)
        {
            if (!IsArgued(option) && !isSaid) return;
            string over = string.Join(", ", beside.Where(one => one is not null));
            origins[(int)option] = new(Origin(said, IsArgued(option) ? null : name), over.Length > 0 ? over : null);
        }
        string? Beaten(string name, string? setting, bool isBeaten) => isBeaten && setting is not null ? $"{name} {setting}" : null;
        string? Below(string name, string? setting, int? level) => Feature(setting) is { } feature && feature != level ? $"{name} {feature}" : null;
        if (release is null)
        {
            From(JvmOption.Source, "source", source is not null, Below("source", said.Source, source));
            From(JvmOption.Target, "target", target is not null, Below("target", said.Target, target));
        }
        else From(JvmOption.Release, "release", true, Below("release", said.Release, release), Below("source", said.Source, release), Below("target", said.Target, release));
        From(JvmOption.Preview, "preview", said.Preview is not null, Beaten("preview", "false", said.Preview is false && preview));
        From(JvmOption.Parameters, "parameters", said.Parameters is not null, Beaten("parameters", "false", said.Parameters is false && parameters));
        From(JvmOption.Encoding, "encoding", encoding is not null, Beaten("encoding", said.Encoding, said.Encoding != encoding));
        bool isPathSaid = said.ProcessorPath is not null, isOff = processing == JvmProcessing.Off;
        if (IsArgued(JvmOption.Processing) || said.Proc is not null)
            From(JvmOption.Processing, "proc", true, Beaten("proc", said.Proc, IsArgued(JvmOption.Processing) && ProcessingOf(said.Proc) != processing),
                isOff && path is { Count: > 0 } ? "the processor path" : null, isOff && processors.Count > 0 ? "the processors named" : null);
        else if (processing != JvmProcessing.Default)
        {
            // Asked for by naming the processors or where they are, or turned off by a path with nothing on it.
            JvmOption by = IsArgued(JvmOption.ProcessorPath) || !IsArgued(JvmOption.Processors) && isPathSaid ? JvmOption.ProcessorPath : JvmOption.Processors;
            origins[(int)JvmOption.Processing] = new(Origin(said, IsArgued(by) ? null : by == JvmOption.ProcessorPath ? "processorPath" : "processors"));
        }
        From(JvmOption.ProcessorPath, "processorPath", isPathSaid, IsArgued(JvmOption.ProcessorPath) && isPathSaid ? "the build's own processor path" : null);
        From(JvmOption.Processors, "processors", processors.Count > 0,
            IsArgued(JvmOption.Processors) && said.Processors is { Count: > 0 } own ? "processors " + string.Join(", ", own) : null);
        From(JvmOption.GeneratedSources, "generated", said.Generated is not null);
        From(JvmOption.SourceOutput, "arguments", false, Beaten("generated", said.Generated, true));
        From(JvmOption.ModulePath, "arguments", false);
        From(JvmOption.Arguments, "arguments", said.Arguments is not null);
        return new JvmCompilerSettings
        {
            Source = release is null ? source : null, Target = release is null ? target : null, Release = release, Preview = preview,
            Parameters = parameters, Encoding = encoding, Includes = said.Includes ?? [], Excludes = said.Excludes ?? [],
            AddExports = exports, AddReads = reads, AddModules = modules, ModulePath = modulePath, Processing = processing, ProcessorPath = path,
            Processors = processors, ProcessorOptions = options, GeneratedSources = said.Generated, SourceOutput = sourceOutput,
            Arguments = said.Arguments, OtherArguments = others, Origins = origins,
        };
    }

    private static JvmProcessing? ProcessingOf(string? proc) => proc switch
    {
        "none" => JvmProcessing.Off,
        "only" => JvmProcessing.Only,
        "full" => JvmProcessing.On,
        _ => null,
    };

    /// <summary>Where the importer has a part of its answer from: from where it has it all, unless it says otherwise of that part.</summary>
    private static JvmOptionOrigin Origin(HostCompiler said, string? part) => ((part is null ? null : said.Origins?.GetValueOrDefault(part)) ?? said.Origin) switch
    {
        "declared" => JvmOptionOrigin.Declared,
        "effective" => JvmOptionOrigin.Effective,
        "inferred" => JvmOptionOrigin.Inferred,
        _ => JvmOptionOrigin.Unknown,
    };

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
