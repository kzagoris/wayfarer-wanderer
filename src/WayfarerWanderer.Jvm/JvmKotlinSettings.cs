namespace WayfarerWanderer.Jvm;

/// <summary>The settings of a Kotlin compile, each with where it is from (<see cref="JvmKotlinSettings.SourceOf"/>).</summary>
public enum JvmKotlinOption
{
    PluginVersion,
    LanguageVersion,
    ApiVersion,
    JvmTarget,
    ModuleName,
    JdkHome,
    JdkRelease,
    NoJdk,
    NoStdlib,
    NoReflect,
    JavaParameters,
    Progressive,
    JvmDefault,
    AllWarningsAsErrors,
    OptIn,

    /// <summary>The arguments as a whole: unread, one of them may say otherwise of any other setting.</summary>
    Arguments,
    PluginClasspath,
    PluginOptions,
    Friends,
    Generated,
    JavaOutputs,
}

/// <summary>An option of a compiler plugin: the plugin's id, empty where the argument that gives it names none
/// (<c>-Xcompiler-plugin</c>), and what it is told. The value is as raw as the build has it and may be a secret.</summary>
public sealed record JvmKotlinPluginOption(string Plugin, string Key, string Value)
{
    /// <summary>Without any of it: an argument that is a secret whole may have been taken apart into the three.</summary>
    public override string ToString() => $"{nameof(JvmKotlinPluginOption)} {{ withheld }}";
}

/// <summary>A file or folder whose <c>internal</c> declarations a Kotlin compile sees, as the build passes it, and the source sets
/// whose classes the build has written there; none for one that is no set's output, as a jar is.</summary>
public sealed record JvmKotlinFriend(string Path, IReadOnlyList<JvmSourceSetKey> Sets);

/// <summary>
/// How the build compiles Kotlin for the JVM, its raw arguments read into what they say. Versions and targets are the words the build
/// has (<c>2.4</c>, <c>1.8</c>).
/// <para>Each setting is one of four things, which <see cref="SourceOf"/> tells apart. Nothing sets it: it is null and has no source,
/// and the compiler's own default holds. It is set, an empty one too: it has a value, and the source says from where; an empty word is
/// the compiler's default again. The build's Kotlin plugin has no such setting in its version: it is null and
/// <see cref="JvmOptionOrigin.Unsupported"/>. Or it could not be read: it is null and <see cref="JvmOptionOrigin.Unknown"/>, and
/// <see cref="JvmCompilation.Unknown"/> says why.</para>
/// <para>A test sees the internal declarations of what <see cref="Friends"/> has, and of nothing else for being a test.</para>
/// </summary>
public sealed record JvmKotlinSettings
{
    /// <summary>The most entries of one list, the longest value of one, and the most characters of a compile's lists together that
    /// the host writes (<c>Protocol.MOST_ENTRIES</c> and those beside it, the same numbers). It says of what is over one that it was not
    /// read, so an answer with more is none of its.</summary>
    public const int MostEntries = 2_000;

    public const int LongestValue = 32 * 1024;

    public const int LongestLists = 1024 * 1024;

    /// <summary>The version of the build's Kotlin plugin, which is mostly its compiler's.</summary>
    public string? PluginVersion { get; init; }

    public string? LanguageVersion { get; init; }

    public string? ApiVersion { get; init; }

    /// <summary>The Java whose classes it writes, which the Java beside it need not share.</summary>
    public string? JvmTarget { get; init; }

    public string? ModuleName { get; init; }

    /// <summary>The JDK whose classes it compiles against, where that is not the one it runs on.</summary>
    public string? JdkHome { get; init; }

    /// <summary>Compiled against that Java's own API (<c>-Xjdk-release</c>), whatever the JDK.</summary>
    public string? JdkRelease { get; init; }

    public bool? NoJdk { get; init; }

    /// <summary>Whether the compiler adds no standard library of its own, as where the build has it among the dependencies.</summary>
    public bool? NoStdlib { get; init; }

    public bool? NoReflect { get; init; }

    public bool? JavaParameters { get; init; }

    public bool? Progressive { get; init; }

    /// <summary>How interfaces' own bodies are compiled, in the words of <c>-jvm-default</c>, or of <c>-Xjvm-default</c> where only that is given.</summary>
    public string? JvmDefault { get; init; }

    public bool? AllWarningsAsErrors { get; init; }

    public IReadOnlyList<string>? OptIn { get; init; }

    /// <summary>The build's own arguments, in order with what is repeated, as raw as it has them: one may be a secret, so they are not to
    /// be shown or written anywhere.</summary>
    public IReadOnlyList<string>? Arguments { get; init; }

    /// <summary>Those of <see cref="Arguments"/> that none of the settings here says, in order, each with its value: as raw.</summary>
    public IReadOnlyList<string> OtherArguments { get; init; } = [];

    public IReadOnlyList<string>? PluginClasspath { get; init; }

    /// <summary>In order: a key given twice is there twice.</summary>
    public IReadOnlyList<JvmKotlinPluginOption>? PluginOptions { get; init; }

    public IReadOnlyList<JvmKotlinFriend>? Friends { get; init; }

    /// <summary>The folders a generator of the build writes sources to for it, there yet or not.</summary>
    public IReadOnlyList<string>? Generated { get; init; }

    /// <summary>Where the Java it is compiled together with goes.</summary>
    public IReadOnlyList<string>? JavaOutputs { get; init; }

    /// <summary>Without its settings, which an argument may have said, nor any argument: which plugin it is by, and how many there are.</summary>
    public override string ToString() => $"{nameof(JvmKotlinSettings)} {{ PluginVersion = {PluginVersion}, Arguments = {Arguments?.Count ?? 0} withheld, PluginOptions = {PluginOptions?.Count ?? 0} withheld }}";

    private JvmOptionSource?[] Sources { get; init; } = new JvmOptionSource?[Count];

    private const int Count = (int)JvmKotlinOption.JavaOutputs + 1;

    /// <summary>Where a setting is from; null for one that nothing sets.</summary>
    public JvmOptionSource? SourceOf(JvmKotlinOption option) => Sources[(int)option];

    /// <summary>Whether each setting is from where <paramref name="other"/> has it from, and wins over the same.</summary>
    internal bool HasSourcesOf(JvmKotlinSettings other) => ReferenceEquals(Sources, other.Sources) || Enumerable.SequenceEqual(Sources, other.Sources);

    /// <summary>Reads what a build said of a Kotlin compile. An argument wins over the setting beside it, as it does in the
    /// compiler, which reads them last. A list that both give is both, but for the friends of a Maven compile: its plugin gives the
    /// compiler its own before the arguments are read, and from Kotlin 2.4 on an argument then takes their place.</summary>
    /// <param name="said">What the host said.</param>
    /// <param name="system">The build it is of, whose plugin has its own order of the two.</param>
    /// <param name="setsOf">The sets a friend is the classes of; null for none known.</param>
    /// <param name="unread">What could not be told, and why, in words that have nothing of the build's; null for nothing.</param>
    public static JvmKotlinSettings From(HostKotlinCompiler said, JvmBuildSystem system, Func<HostKotlinFriend, IReadOnlyList<JvmSourceSetKey>>? setsOf, out string? unread)
    {
        ArgumentNullException.ThrowIfNull(said);
        Argued argued = Argued.Of(said.Arguments ?? []);
        JvmOptionSource?[] sources = new JvmOptionSource?[Count];
        JvmOptionOrigin arguments = Origin(said, "arguments");
        List<string> why = [];

        // One value: the argument's where there is one.
        T? Of<T>(JvmKotlinOption option, T? setting, Func<T, string> shown)
        {
            string name = Name(option);
            if (argued.Values.TryGetValue(option, out object? value))
            {
                sources[(int)option] = new(arguments, setting is not null && !setting.Equals(value) ? $"{name} {shown(setting)}" : null);
                return (T)value;
            }
            sources[(int)option] = Source(said, name, setting is not null);
            return setting;
        }
        string? Text(JvmKotlinOption option, string? setting) => Of(option, setting, text => text);
        bool? Flag(JvmKotlinOption option, bool? setting) => Of(option, (object?)setting, flag => (bool)flag ? "true" : "false") as bool?;

        IReadOnlyList<T>? Unread<T>(JvmKotlinOption option, string because)
        {
            sources[(int)option] = new(JvmOptionOrigin.Unknown);
            why.Add($"its {Name(option)} {because}");
            return null;
        }

        // A list: both, the arguments' after the setting's or before. The arguments' may be more than are read of any.
        IReadOnlyList<T>? Both<T>(JvmKotlinOption option, IReadOnlyList<T>? setting, List<T>? more, bool argumentsFirst = false)
        {
            string name = Name(option);
            JvmOptionSource? own = Source(said, name, setting is not null);
            sources[(int)option] = own;
            if (more is null || own is { Origin: JvmOptionOrigin.Unknown }) return setting;
            if ((setting?.Count ?? 0) + more.Count > MostEntries) return Unread<T>(option, $"has more than {MostEntries} entries, which is not read");
            if (setting is not null) return argumentsFirst ? [.. more, .. setting] : [.. setting, .. more];
            sources[(int)option] = new(arguments);
            return more;
        }

        bool isMaven = system == JvmBuildSystem.Maven;
        IReadOnlyList<HostKotlinFriend>? friends;
        if (isMaven && said.Friends is not null && argued.Friends is { } argument)
        {
            // Up to 2.2.20 what is argued adds to the plugin's, from 2.4 on it takes their place; in between, and of no known version, neither is known.
            if (IsAtLeast(said.PluginVersion, 2, 4) is true)
            {
                friends = argument.Count > MostEntries ? Unread<HostKotlinFriend>(JvmKotlinOption.Friends, $"has more than {MostEntries} entries, which is not read") : argument;
                if (friends is not null) sources[(int)JvmKotlinOption.Friends] = new(arguments, $"friends {string.Join(", ", said.Friends.Select(friend => friend.Path))}");
            }
            else friends = IsAtLeast(said.PluginVersion, 2, 2, 21) is false ? Both(JvmKotlinOption.Friends, said.Friends, argument)
                : Unread<HostKotlinFriend>(JvmKotlinOption.Friends, "are not known, as whether an argument adds to them or takes their place in this version of its plugin is not");
        }
        else friends = Both(JvmKotlinOption.Friends, said.Friends, argued.Friends);
        // Maven's plugin adds its own files to those the arguments name, each once.
        IReadOnlyList<string>? classpath = isMaven && argued.PluginClasspath is { } named ? said.PluginClasspath?.Except(named, StringComparer.Ordinal).ToArray() : said.PluginClasspath;
        IReadOnlyList<JvmKotlinPluginOption>? options = said.PluginOptions is { } own ? [.. own.Select(one => new JvmKotlinPluginOption(one.Plugin, one.Key, one.Value))] : null;
        // The newer word wins, whichever of the two is an argument.
        string? jvmDefault = Text(JvmKotlinOption.JvmDefault, said.JvmDefault);
        if (argued.OldJvmDefault is { } old && sources[(int)JvmKotlinOption.JvmDefault] is not { Origin: JvmOptionOrigin.Unknown })
        {
            if (jvmDefault is null || !argued.Values.ContainsKey(JvmKotlinOption.JvmDefault) && jvmDefault is "all" or "all-compatibility")
            {
                sources[(int)JvmKotlinOption.JvmDefault] = new(arguments, jvmDefault is null || jvmDefault == old ? null : $"jvmDefault {jvmDefault}");
                jvmDefault = old;
            }
            else sources[(int)JvmKotlinOption.JvmDefault] = sources[(int)JvmKotlinOption.JvmDefault]! with { Overrides = $"-Xjvm-default={old}" };
        }
        sources[(int)JvmKotlinOption.Arguments] = Source(said, "arguments", said.Arguments is not null);
        JvmKotlinSettings settings = new()
        {
            PluginVersion = Text(JvmKotlinOption.PluginVersion, said.PluginVersion), LanguageVersion = Text(JvmKotlinOption.LanguageVersion, said.LanguageVersion),
            ApiVersion = Text(JvmKotlinOption.ApiVersion, said.ApiVersion), JvmTarget = Text(JvmKotlinOption.JvmTarget, said.JvmTarget),
            ModuleName = Text(JvmKotlinOption.ModuleName, said.ModuleName), JdkHome = Text(JvmKotlinOption.JdkHome, said.JdkHome),
            JdkRelease = Text(JvmKotlinOption.JdkRelease, said.JdkRelease), NoJdk = Flag(JvmKotlinOption.NoJdk, said.NoJdk),
            NoStdlib = Flag(JvmKotlinOption.NoStdlib, said.NoStdlib), NoReflect = Flag(JvmKotlinOption.NoReflect, said.NoReflect),
            JavaParameters = Flag(JvmKotlinOption.JavaParameters, said.JavaParameters), Progressive = Flag(JvmKotlinOption.Progressive, said.Progressive),
            JvmDefault = jvmDefault, AllWarningsAsErrors = Flag(JvmKotlinOption.AllWarningsAsErrors, said.AllWarningsAsErrors),
            OptIn = Both(JvmKotlinOption.OptIn, said.OptIn, argued.OptIn), Arguments = said.Arguments, OtherArguments = argued.Others,
            PluginClasspath = Both(JvmKotlinOption.PluginClasspath, classpath, argued.PluginClasspath, isMaven),
            PluginOptions = Both(JvmKotlinOption.PluginOptions, options, argued.PluginOptions, isMaven),
            Friends = friends is null ? null : [.. friends.Select(friend => new JvmKotlinFriend(friend.Path, setsOf?.Invoke(friend) ?? []))],
            Generated = Both(JvmKotlinOption.Generated, said.Generated, null), JavaOutputs = Both(JvmKotlinOption.JavaOutputs, said.JavaOutputs, null), Sources = sources,
        };
        unread = why.Count == 0 ? null : string.Join("; ", why);
        return settings;
    }

    /// <summary>A setting's name on the wire.</summary>
    internal static string Name(JvmKotlinOption option) => Names[(int)option];

    private static readonly string[] Names = [.. Enum.GetNames<JvmKotlinOption>().Select(name => char.ToLowerInvariant(name[0]) + name[1..])];

    private static JvmOptionSource? Source(HostKotlinCompiler said, string name, bool isSet) =>
        Origin(said, name) is var origin && (isSet || said.Origins?.ContainsKey(name) == true && origin is JvmOptionOrigin.Unknown or JvmOptionOrigin.Unsupported) ? new(origin) : null;

    private static JvmOptionOrigin Origin(HostKotlinCompiler said, string name) => (said.Origins?.GetValueOrDefault(name) ?? said.Origin) switch
    {
        "declared" => JvmOptionOrigin.Declared,
        "effective" => JvmOptionOrigin.Effective,
        "inferred" => JvmOptionOrigin.Inferred,
        "unsupported" => JvmOptionOrigin.Unsupported,
        _ => JvmOptionOrigin.Unknown,
    };

    /// <summary>Whether a version is that one or a later; null for one whose numbers do not tell.</summary>
    private static bool? IsAtLeast(string? version, params ReadOnlySpan<int> least)
    {
        string[] parts = (version ?? "?").Split('.', '-');
        for (int at = 0; at < least.Length; at++)
        {
            int own = 0;
            if (at < parts.Length && !int.TryParse(parts[at], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out own)) return null;
            if (own != least[at]) return own > least[at];
        }
        return true;
    }

    /// <summary>What a list of arguments says, read as the compiler reads its command line: the last of one that has one value, and
    /// all of one that has several.</summary>
    private sealed class Argued
    {
        public Dictionary<JvmKotlinOption, object> Values { get; } = [];
        public string? OldJvmDefault { get; private set; }
        public List<string>? OptIn { get; private set; }
        public List<HostKotlinFriend>? Friends { get; private set; }
        public List<string>? PluginClasspath { get; private set; }
        public List<JvmKotlinPluginOption>? PluginOptions { get; private set; }
        public List<string> Others { get; } = [];

        public static Argued Of(IReadOnlyList<string> arguments)
        {
            Argued argued = new();
            foreach (KotlinArgument one in KotlinArgument.Of(arguments))
                if (!argued.Reads(one)) argued.Others.AddRange(one.Written);
            return argued;
        }

        private bool Reads(KotlinArgument one)
        {
            string? value = one.Value;
            bool Text(JvmKotlinOption option)
            {
                if (value is null) return false;
                Values[option] = value;
                return true;
            }
            bool Flag(JvmKotlinOption option)
            {
                if (value is not (null or "true" or "false")) return false;
                Values[option] = value is not "false";
                return true;
            }
            switch (one.Name)
            {
                case "-language-version": return Text(JvmKotlinOption.LanguageVersion);
                case "-api-version": return Text(JvmKotlinOption.ApiVersion);
                case "-jvm-target": return Text(JvmKotlinOption.JvmTarget);
                case "-module-name": return Text(JvmKotlinOption.ModuleName);
                case "-jdk-home": return Text(JvmKotlinOption.JdkHome);
                case "-Xjdk-release": return Text(JvmKotlinOption.JdkRelease);
                case "-jvm-default": return Text(JvmKotlinOption.JvmDefault);
                case "-Xjvm-default": return (OldJvmDefault = value ?? OldJvmDefault) is not null;
                case "-no-jdk": return Flag(JvmKotlinOption.NoJdk);
                case "-no-stdlib": return Flag(JvmKotlinOption.NoStdlib);
                case "-no-reflect": return Flag(JvmKotlinOption.NoReflect);
                case "-java-parameters": return Flag(JvmKotlinOption.JavaParameters);
                case "-progressive" or "-Xprogressive": return Flag(JvmKotlinOption.Progressive);
                case "-Werror": return Flag(JvmKotlinOption.AllWarningsAsErrors);
                case "-opt-in" or "-Xopt-in": return value is not null && Add(OptIn ??= [], KotlinArgument.Listed(value));
                case "-Xfriend-paths": return value is not null && Add(Friends ??= [], KotlinArgument.Listed(value).Select(path => new HostKotlinFriend(path)));
                case "-Xplugin": return value is not null && Add(PluginClasspath ??= [], KotlinArgument.Listed(value));
                // The compiler takes none of them where one is not of its form.
                case "-P": return one.PluginOptions is { } given && given.All(option => option.Plugin is not null) && Add(PluginOptions ??= [], Options(given));
                case "-Xcompiler-plugin": return value is not null && Add(PluginClasspath ??= [], one.PluginFiles)
                    && (!one.PluginOptions!.Any() || Add(PluginOptions ??= [], Options(one.PluginOptions!)));
                default: return false;
            }
            static IEnumerable<JvmKotlinPluginOption> Options(IEnumerable<(string? Plugin, string Key, string Value)> given) => given.Select(option => new JvmKotlinPluginOption(option.Plugin!, option.Key, option.Value));
        }

        /// <summary>Adds what is more, and no further than to one over what is read of any list, which tells that there were more.</summary>
        private static bool Add<T>(List<T> to, IEnumerable<T> more)
        {
            to.AddRange(more.Take(MostEntries + 1 - to.Count));
            return true;
        }
    }
}
