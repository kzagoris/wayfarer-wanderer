namespace WayfarerWanderer.Jvm;

/// <summary>
/// What a multiplatform module, or an Android one, is compiled for: its targets, its Kotlin source sets (each with a
/// <see cref="JvmSourceSet.Kotlin"/>) and the compilations of those.
/// <para>Apart from <see cref="JvmModule.SourceSets"/> and <see cref="JvmModule.Compilations"/>, which are Java's view of the module and what the
/// language servers, launches, tests and the project tree go by: none of them sees what is here, and only the Kotlin server's projection
/// is to. A set may be in both by one key, as <c>jvmMain</c> is for its Java.</para>
/// <para>Only the compile classpath of a set is known here. Nothing is run by these, so the import does not ask for the other, and
/// <see cref="JvmSourceSet.RuntimeClasspath"/> is empty.</para>
/// </summary>
public sealed record JvmPlatforms(IReadOnlyList<JvmKotlinTarget> Targets, IReadOnlyList<JvmSourceSet> SourceSets, IReadOnlyList<JvmCompilation> Compilations)
{
    /// <summary>The variants of an Android module, whose sets and compilations here are those of the selected one alone; null for any other module.</summary>
    public JvmAndroid? Android { get; init; }

    /// <summary>What of all this could not be read, or is not whole, and why. None of it is the module's own <see cref="JvmModule.Problem"/>: its view of
    /// itself, which everything else goes by, is whole without. Empty, too, for a module that has nothing here and says so.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>Whether this is an earlier import's, the module or one it uses having failed in this one (<see cref="WorkspaceSnapshot.KeepingWhatFailed"/>).</summary>
    public bool IsRetained { get; init; }

    /// <summary>The targets a set is for: those one of whose compilations has it, in the module's order.</summary>
    public IReadOnlyList<JvmKotlinTarget> TargetsOf(JvmSourceSetKey set) =>
        [.. Targets.Where(target => Compilations.Any(one => one.Language == "kotlin" && one.Target == target.Name && one.Sets.Contains(set)))];

    public JvmSourceSet? SourceSet(JvmSourceSetKey key) => SourceSets.FirstOrDefault(set => set.Key == key);

    /// <summary>The sets one refines, by itself or by one it refines, each once and the nearest first.</summary>
    public IReadOnlyList<JvmSourceSetKey> RefinedBy(JvmSourceSetKey set)
    {
        List<JvmSourceSetKey> found = [set];
        for (int at = 0; at < found.Count; at++) found.AddRange((SourceSet(found[at])?.Kotlin?.DependsOn ?? []).Where(key => !found.Contains(key)));
        return found[1..];
    }
}

/// <summary>What a module's Kotlin is compiled for, by the build's name of it (<c>jvm</c>, <c>desktop</c>, <c>wasmJs</c>, <c>android</c>).
/// The metadata of what targets share is none.</summary>
/// <param name="Name">What the build calls it, which <see cref="JvmCompilationKey.Target"/> has.</param>
/// <param name="Platform"><c>jvm</c>, <c>androidJvm</c>, <c>js</c>, <c>wasm</c> or <c>native</c>.</param>
/// <param name="Wasm">Which of Wasm's: <c>js</c> or <c>wasi</c>; null for no Wasm.</param>
public sealed record JvmKotlinTarget(string Name, string Platform, string? Wasm = null);

/// <summary>What Kotlin has of a source set of <see cref="JvmPlatforms"/> beside its folders and libraries.</summary>
public sealed record JvmKotlinSet
{
    /// <summary>The sets it refines (<c>dependsOn</c>), those alone that it names itself; <see cref="JvmPlatforms.RefinedBy"/> has all.</summary>
    public IReadOnlyList<JvmSourceSetKey> DependsOn { get; init; } = [];

    /// <summary>The sets whose <c>internal</c> declarations it sees, as the build associates them, and never for being a test.</summary>
    public IReadOnlyList<JvmUsedSet> Friends { get; init; } = [];

    /// <summary>The sets of other modules it is compiled with by their sources, which no file on its classpath is for.</summary>
    public IReadOnlyList<JvmUsedSet> Uses { get; init; } = [];

    /// <summary>The compilations whose own set it is, by the plugin's word for it and never by order: none for one that is only shared.</summary>
    public IReadOnlyList<JvmCompilationKey> Owners { get; init; } = [];

    /// <summary>The one compilation whose own set it is, and by whose settings it is read; null for one that none or several own.</summary>
    public JvmCompilationKey? Compile => Owners is [var own] ? own : null;

    /// <summary>Why something of the set could not be read, by its name: <c>dependsOn</c>, <c>friends</c>, <c>uses</c>, <c>made</c>, <c>sources</c>, <c>outputs</c> or <c>generators</c>. What
    /// is here has nothing, or not all, in its own place, which is not for want of any.</summary>
    public IReadOnlyDictionary<string, string> Unread { get; init; } = System.Collections.Frozen.FrozenDictionary<string, string>.Empty;

    /// <summary>How a set that none or several own is read, by the build's own settings of it; null for one that has <see cref="Compile"/>.</summary>
    public JvmKotlinSettings? Settings { get; init; }

    /// <summary>Why <see cref="Settings"/>, or some of them, are not known; null where they are.</summary>
    public string? Unknown { get; init; }

    /// <summary>The files on its classpath that a task writes and may not have yet (Android's <c>R.jar</c>), each with that task.</summary>
    public IReadOnlyList<JvmGenerator> Made { get; init; } = [];
}

/// <summary>A source set that another uses: which it is, or why that is not known. One of the two is null.</summary>
public sealed record JvmUsedSet(JvmSourceSetKey? Target, string? Unresolved);

/// <summary>An Android module's variants, the one that is read, and the SDK it is compiled with.</summary>
/// <param name="Variants">The names of all, in the build's order. Of one that is not selected nothing more is asked.</param>
public sealed record JvmAndroid(IReadOnlyList<string> Variants)
{
    public string? PluginVersion { get; init; }

    /// <summary>The variant whose sets are read; null for none (<see cref="Unselected"/>).</summary>
    public string? Selected { get; init; }

    /// <summary>Who asked for the one that is declared, or for what is none: <c>request</c> (<see cref="ProjectJdk.AndroidVariant"/>), or by what the Kotlin
    /// server goes by, <c>gradleProperty</c>, <c>systemProperty</c> (both <c>lsp.android.variant</c>) or <c>environment</c> (<c>LSP_ANDROID_VARIANT</c>). Null where nobody did.</summary>
    public string? Asked { get; init; }

    /// <summary>What selected it: <see cref="JvmOptionOrigin.Declared"/> for one that was asked for (<see cref="Asked"/>), <see cref="JvmOptionOrigin.Effective"/> for the
    /// one the build resolved for a module that uses this one, and <see cref="JvmOptionOrigin.Inferred"/> for the Kotlin server's own rule. Null with none selected.</summary>
    public JvmOptionOrigin? SelectedBy { get; init; }

    /// <summary>Why no variant is selected; null where one is.</summary>
    public string? Unselected { get; init; }

    /// <summary>Whether that is for no variant having the name <see cref="Asked"/> for, all of them being read: there is none then, where otherwise one may be that
    /// is not known (variants that were not read, or what is asked for that is no name).</summary>
    public bool IsAbsent { get; init; }

    /// <summary>The folder of the SDK; null where none is known.</summary>
    public string? Sdk { get; init; }

    /// <summary>The platform's own classes, in order; null where they are not known (<see cref="Unknown"/>), and never empty.</summary>
    public IReadOnlyList<string>? BootClasspath { get; init; }

    /// <summary>Why <c>pluginVersion</c> or <c>sdk</c> could not be read, by that name; one that is null and not here is none.</summary>
    public IReadOnlyDictionary<string, string> Unread { get; init; } = System.Collections.Frozen.FrozenDictionary<string, string>.Empty;

    /// <summary>Whether another import selected the same, by the same and for the same reason: only then may a part of one stand in the other.</summary>
    public bool IsSelectedAs(JvmAndroid other) => (Selected, SelectedBy, Asked, Unselected) == (other.Selected, other.SelectedBy, other.Asked, other.Unselected);

    /// <summary>Why the boot classpath is not known, as for want of an SDK or of the platform; null where it is.</summary>
    public string? Unknown { get; init; }
}
