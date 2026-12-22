using System.Text.RegularExpressions;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// One of kotlinc's arguments as the compiler takes a list of them apart: an option with its value, which is in the same word after
/// <c>=</c> or the next word whatever that looks like; or a word that is no option's, as a source is. What reads the arguments
/// (<see cref="JvmKotlinSettings.From"/>) and what looks for secrets in them (<see cref="Secrets.HoldsKotlincs"/>) go by this alone,
/// so that nothing is taken for a setting that was not looked at.
/// </summary>
/// <param name="Written">The words it is, one or two, as given.</param>
/// <param name="Name">The option's name; null for a word that is no option's.</param>
/// <param name="Value">The option's value; null for none.</param>
internal sealed partial record KotlinArgument(IReadOnlyList<string> Written, string? Name, string? Value)
{
    /// <summary>Those of kotlinc's options that take a value: all that the argument classes of 2.2.20 and 2.4.21 have, with their short
    /// and their earlier names.</summary>
    private static readonly HashSet<string> Valued = new(StringComparer.Ordinal)
    {
        "-P", "-XXLanguage", "-XXdump-model", "-XXexplicit-return-types", "-Xabi-stability", "-Xadd-modules", "-Xannotation-default-target", "-Xassertions", "-Xbackend-threads",
        "-Xbuild-file", "-Xcommon-fragments-metadata-destination", "-Xcommon-sources", "-Xcompiler-plugin", "-Xcompiler-plugin-order", "-Xdefault-script-extension",
        "-Xdisable-ir-checkers", "-Xdisable-phases", "-Xdump-directory", "-Xdump-fqname", "-Xdump-perf", "-Xenable-additional-ir-checkers", "-Xescaping-functions", "-Xexplicit-api",
        "-Xfragment-dependency", "-Xfragment-friend-dependency", "-Xfragment-incremental-classpath", "-Xfragment-refines", "-Xfragment-sources", "-Xfragments", "-Xfriend-paths",
        "-Xheader-mode-type", "-Xignored-annotations-for-bridges", "-Xintellij-plugin-root", "-Xjava-package-prefix", "-Xjava-source-roots", "-Xjavac-arguments", "-Xjdk-release",
        "-Xjspecify-annotations", "-Xjsr305", "-Xjsr305-annotations", "-Xjvm-default", "-Xklib", "-Xlambdas", "-Xmetadata-version", "-Xmodule-path", "-Xname-based-destructuring",
        "-Xnullability-annotations", "-Xopt-in", "-Xphases-to-dump", "-Xphases-to-dump-after", "-Xphases-to-dump-before", "-Xphases-to-validate", "-Xphases-to-validate-after",
        "-Xphases-to-validate-before", "-Xplugin", "-Xprofile", "-Xreturn-value-checker", "-Xsam-conversions", "-Xscript-resolver-environment", "-Xserialize-ir", "-Xstring-concat",
        "-Xsupport-compatqual-checker-framework-annotations", "-Xsuppress-warning", "-Xverbose-phases", "-Xverify-ir", "-Xwarning-level", "-Xwhen-expressions", "-api-version",
        "-classpath", "-cp", "-d", "-e", "-expression", "-jdk-home", "-jvm-default", "-jvm-target", "-kotlin-home", "-language-version", "-module", "-module-name", "-opt-in",
        "-script-templates",
    };

    /// <summary>Those of them whose value may have another's words in it: Java's arguments, a script's environment or a script.</summary>
    private static readonly HashSet<string> Free = new(StringComparer.Ordinal) { "-Xjavac-arguments", "-Xscript-resolver-environment", "-e", "-expression" };

    /// <summary>Whether its value is what the option says it is, as a path, a version or a name, however that looks.</summary>
    public bool IsPlain => Name is not null && Valued.Contains(Name) && !Free.Contains(Name);

    public static IEnumerable<KotlinArgument> Of(IReadOnlyList<string> arguments)
    {
        for (int at = 0; at < arguments.Count; at++)
        {
            string argument = arguments[at];
            if (argument == "--")
            {
                yield return new([argument], argument, null);
                // What follows is sources, whatever it looks like.
                while (++at < arguments.Count) yield return new([arguments[at]], null, null);
                yield break;
            }
            int equals = argument.StartsWith('-') ? argument.IndexOf('=') : -1;
            if (!argument.StartsWith('-')) yield return new([argument], null, null);
            else if (equals >= 0) yield return new([argument], argument[..equals], argument[(equals + 1)..]);
            else if (Valued.Contains(argument) && at + 1 < arguments.Count) yield return new([argument, arguments[++at]], argument, arguments[at]);
            else yield return new([argument], argument, null);
        }
    }

    /// <summary>The compiler plugin's files that <c>-Xcompiler-plugin=a.jar,b.jar=key=value</c> names; none for another option.</summary>
    public IEnumerable<string> PluginFiles => Name == "-Xcompiler-plugin" && Value is { } value ? Listed(value.IndexOf('=') is >= 0 and var at ? value[..at] : value) : [];

    /// <summary>The options of compiler plugins it gives, by <c>-P plugin:id:key=value</c>, more of them after a comma, or by
    /// <c>-Xcompiler-plugin</c>, which names no plugin; null for another option. One of <c>-P</c>'s that is not of its form, for which
    /// the compiler takes none of them, has a null plugin.</summary>
    public IEnumerable<(string? Plugin, string Key, string Value)>? PluginOptions
    {
        get
        {
            if (Value is not { } value) return null;
            return Name switch
            {
                "-P" => value.Split(',').Select(one => PluginOption().Match(one) is { Success: true } parts
                    ? (parts.Groups[1].Value, parts.Groups[2].Value, parts.Groups[3].Value) : Split(null, one)),
                "-Xcompiler-plugin" => value.IndexOf('=') is >= 0 and var at ? Listed(value[(at + 1)..]).Select(one => Split("", one)) : [],
                _ => null,
            };
            static (string? Plugin, string Key, string Value) Split(string? plugin, string one) => one.IndexOf('=') is >= 0 and var at ? (plugin, one[..at], one[(at + 1)..]) : (plugin, one, "");
        }
    }

    /// <summary>A list as an option has it: apart at the commas, and none for nothing.</summary>
    public static IEnumerable<string> Listed(string value)
    {
        if (value.Length == 0) yield break;
        for (int from = 0; from <= value.Length;)
        {
            int to = value.IndexOf(',', from) is >= 0 and var comma ? comma : value.Length;
            yield return value[from..to];
            from = to + 1;
        }
    }

    [GeneratedRegex("^plugin:([^:]*):([^=]*)=(.*)$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex PluginOption();

    /// <summary>Its option's name alone: the rest may be a secret.</summary>
    public override string ToString() => $"{nameof(KotlinArgument)} {{ Name = {(Name is not null && Valued.Contains(Name) ? Name : "withheld")} }}";
}
