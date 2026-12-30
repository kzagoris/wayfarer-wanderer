// From Passenger 8a1df7e4 src/Passenger.App/Theme/Themes.cs, MIT (notices/Passenger/LICENSE): the
// own theme named for Wayfarer (OwnName, UseChoice), and the application taken in hand where the one laid in is gone.
// From 24ddc10d3: share the active brace palette with indentation guides.
// From b924b7597: retain the previous layout until the chosen theme is ready.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace WayfarerWanderer.App.Shell;

/// <summary>A theme or code colour scheme the command line names: Passenger's own (<see cref="Theme"/> null) or another.</summary>
public sealed record NamedTheme(SourcedTheme? Theme);

/// <summary>Puts a theme and a code colour scheme in force for the process, each named by its source and name: Passenger's
/// own theme is Tokens.axaml (App.axaml's), under every other; another's tokens, made from its file as kept
/// (<see cref="KeptThemes"/>, or the built-in source's), laid over it in the application's resources, then the scheme's over
/// either, so the last laid wins. One named but not kept yet is fetched from its source, Passenger's own drawn meanwhile and
/// said so (<see cref="Said"/>), and laid once kept; one that cannot be fetched is said, never dropped from the settings.
/// While the system asks for high contrast and the settings follow it (<see cref="InHighContrast"/>), the carried High
/// Contrast is laid in their place, with no code colour scheme, in the system's dark or light. Fluent's palette takes the
/// theme's accent. UI thread only.</summary>
public static class Themes
{
    /// <summary>The name the theme Wayfarer carries as its own is shown by (the theme kept as no theme at all): Passenger's
    /// own look, named for Wayfarer.</summary>
    public const string OwnName = "Wayfarer";

    private static readonly List<IResourceProvider> laid = [];
    private static readonly Dictionary<(bool Code, SourcedTheme Theme), Task> fetching = [];
    private static readonly Dictionary<(bool Code, SourcedTheme Theme), string> unfetched = [];
    private static readonly Dictionary<(bool Code, SourcedTheme Theme), ThemeFile> read = [];
    private static Application? applying;
    private static bool applied;
    private static ThemeVariant chosenVariant = ThemeVariant.Default;
    private static ThemeShows shows;
    private static ContrastAsked contrast = ContrastAsked.None;
    private static bool followsContrast = true;
    private static StatePalette states;

    /// <summary>The theme in force, or wanted while it is fetched; null for Passenger's own.</summary>
    public static SourcedTheme? Look { get; private set; }

    /// <summary>The code's colours in force, or wanted while they are fetched; null for the theme's own.</summary>
    public static SourcedTheme? Scheme { get; private set; }

    /// <summary>What the window says of the themes: one being fetched, or one that could not be and why; null for nothing.</summary>
    public static string? Said { get; private set; }

    /// <summary>Whether <see cref="Said"/> is a problem rather than work under way.</summary>
    public static bool SaidProblem { get; private set; }

    /// <summary>What the window says of the themes changed.</summary>
    public static event EventHandler? SaidChanged;

    /// <summary>The fonts the theme in force gives, which a font Settings names wins over.</summary>
    public static ThemeFonts Fonts { get; private set; } = ThemeFonts.None;

    /// <summary>The theme in force gave other fonts.</summary>
    public static event EventHandler? FontsChanged;

    /// <summary>The variants the theme in force shows in: one alone where it is a VS Code theme's, whatever the setting.</summary>
    public static ThemeShows Shows => shows;

    /// <summary>Puts the dark or light the setting chooses in force, unless the theme in force shows in one alone or the
    /// system's high contrast is in force, whose own dark or light stands.</summary>
    public static void UseVariant(Application app, ThemeVariant chosen)
    {
        chosenVariant = chosen;
        app.RequestedThemeVariant = InHighContrast
            ? contrast.Dark switch
            {
                true => ThemeVariant.Dark,
                false => ThemeVariant.Light,
                null => ThemeVariant.Default,
            }
            : shows switch
            {
                ThemeShows.Dark => ThemeVariant.Dark,
                ThemeShows.Light => ThemeVariant.Light,
                _ => chosen,
            };
    }

    /// <summary>Whether High Contrast is laid in the chosen theme's place: the system asks for high contrast and the
    /// settings follow it.</summary>
    public static bool InHighContrast => contrast.High && followsContrast;

    /// <summary>What the system asks of contrast, put in force where it changes what is laid (<see cref="SystemContrast"/>).</summary>
    public static void UseContrast(Application app, ContrastAsked asked) => Contrast(app, asked, followsContrast);

    /// <summary>Whether the settings follow the system's high contrast, put in force where it changes what is laid.</summary>
    public static void FollowContrast(Application app, bool follows) => Contrast(app, contrast, follows);

    /// <summary>The colours of tests', changes' and signatures' states, laid over the theme and the scheme in force, and over
    /// every one laid after.</summary>
    public static void UseStates(Application app, StatePalette palette)
    {
        if (palette == states)
        {
            return;
        }
        states = palette;
        Take(app);
        if (ReferenceEquals(app, applying))
        {
            LayWanted();
        }
    }

    private static void Contrast(Application app, ContrastAsked asked, bool follows)
    {
        bool was = InHighContrast;
        ContrastAsked before = contrast;
        contrast = asked;
        followsContrast = follows;
        if (InHighContrast == was && (!was || asked == before))
        {
            return;
        }
        Take(app);
        LayWanted();
        UseVariant(app, chosenVariant);
    }

    /// <summary>Lays in <paramref name="app"/> even where no theme was put in force yet (Wayfarer's own, a window keeping no
    /// settings), or where the application one was put in force in is gone (a headless test's, each test its own).</summary>
    private static void Take(Application app)
    {
        if (applying is null || !ReferenceEquals(applying, Application.Current))
        {
            applying = app;
        }
    }

    /// <summary>The chosen theme's default layout, or the previous layout until that theme is available.</summary>
    public static ThemeLayout? Layout { get; private set; }

    public static bool LaysChosen => Look is null || read.ContainsKey((false, Look));

    /// <summary>The theme in force gave another default layout.</summary>
    public static event EventHandler? LayoutChanged;

    /// <summary>Puts a theme and a scheme in force over those before, each fetched first where it is not kept.</summary>
    public static void Apply(Application app, SourcedTheme? look, SourcedTheme? scheme)
    {
        if (applied && look == Look && scheme == Scheme && ReferenceEquals(app, applying))
        {
            return;
        }
        applying = app;
        applied = true;
        Look = look;
        Scheme = scheme;
        LayWanted();
    }

    /// <summary>Lays the wanted theme and scheme again, as a refresh kept newer copies of them.</summary>
    public static void Reload()
    {
        read.Clear();
        unfetched.Clear();
        if (applied)
        {
            LayWanted();
        }
    }

    /// <summary>Lays a theme and a scheme as read, for a check of their tokens alone; the next <see cref="Apply"/> lays what
    /// it names again.</summary>
    public static void Wear(Application app, ThemeFile? theme, ThemeFile? scheme)
    {
        Lay(app, theme, scheme, _ => null, _ => null, theme?.Layout);
        applied = false;
    }

    /// <summary>A theme or scheme as kept, read once; null where it is not kept here (fetched in its place) or is refused,
    /// with why in <see cref="unfetched"/>.</summary>
    private static ThemeFile? Kept(bool code, SourcedTheme theme)
    {
        if (read.TryGetValue((code, theme), out ThemeFile? known))
        {
            return known;
        }
        if (theme.From is not { } source)
        {
            unfetched[(code, theme)] = $"{theme.Name} comes from {theme.Source}, which names no folder, repository or address";
            return null;
        }
        byte[]? bytes = source == ThemeSource.BuiltIn ? BuiltInThemes.Bytes(code, theme.Name) : KeptThemes.Bytes(source, code, theme.Name);
        if (bytes is null)
        {
            return null;
        }
        string file = KeptThemes.PathOf(source, code, theme.Name);
        ThemeRead<ThemeFile> got = code ? ThemeFiles.ReadCodeColours(file, bytes, ThemeResources.Kinds) : ThemeFiles.ReadTheme(file, bytes, ThemeResources.Kinds);
        if (got.Read is not { } whole || whole.Name != theme.Name)
        {
            unfetched[(code, theme)] = got.Refused ?? $"{file} holds {got.Read?.Name}, not {theme.Name}";
            return null;
        }
        if (whole.Base is { } wanted)
        {
            // A base not kept beside the theme is fetched in its place.
            if (VsCodeBases.Kept(source, code, theme.Name, wanted, out string? why) is not { } under)
            {
                if (why is not null)
                {
                    unfetched[(code, theme)] = $"{theme.Name}'s VS Code theme {wanted.File ?? $"{wanted.Theme} ({wanted.Id})"} is refused: {why}";
                }
                return null;
            }
            whole = ThemeFiles.Over(code ? VsCodeColours.ToScheme(under) : VsCodeColours.ToTheme(under), whole);
        }
        read[(code, theme)] = whole;
        return whole;
    }

    private static void LayWanted()
    {
        if (applying is not { } app)
        {
            return;
        }
        SourcedTheme? wanted = InHighContrast ? SourcedTheme.BuiltIn(ThemeSource.HighContrast) : Look;
        ThemeFile? theme = wanted is { } look ? Kept(false, look) ?? Fetched(false, look) : null;
        ThemeFile? scheme = !InHighContrast && Scheme is { } colours ? Kept(true, colours) ?? Fetched(true, colours) : null;
        // Backgrounds are read as pictures (PNG, JPEG or WebP, checked as such); icons are read as assets
        // (SVGs and icon-theme JSON, each held to its own size): one reader for both would refuse every icon.
        Func<string, byte[]?> backgrounds = theme is null || wanted is not { From: { } source } shown ? _ => null
            : source == ThemeSource.BuiltIn ? image => BuiltInThemes.Image(false, shown.Name, image)
            : image => KeptThemes.Image(source, false, shown.Name, image);
        Func<string, byte[]?> icons = theme is null || wanted is not { From: { } iconSource } iconShown ? _ => null
            : iconSource == ThemeSource.BuiltIn ? path => BuiltInThemes.Asset(false, iconShown.Name, path)
            : path => KeptThemes.Asset(iconSource, false, iconShown.Name, path);
        // High contrast replaces the colours, but the chosen theme still determines the dock layout.
        ThemeFile? arranged = InHighContrast ? Look is { } chosen ? Kept(false, chosen) ?? Fetched(false, chosen) : null : theme;
        Lay(app, theme, scheme, backgrounds, icons, LaysChosen ? arranged?.Layout : Layout);
        Say();
    }

    /// <summary>Starts fetching one not kept, unless under way or refused already; null, for Passenger's own meanwhile.</summary>
    private static ThemeFile? Fetched(bool code, SourcedTheme theme)
    {
        if (fetching.ContainsKey((code, theme)) || unfetched.ContainsKey((code, theme)))
        {
            return null;
        }
        Task fetch = FetchAsync(code, theme);
        if (!fetch.IsCompleted)
        {
            fetching[(code, theme)] = fetch;
        }
        IdeErrors.Observe(fetch);
        return null;
    }

    private static async Task FetchAsync(bool code, SourcedTheme theme)
    {
        IReadOnlyDictionary<string, ThemeTokenKind> kinds = ThemeResources.Kinds;
        ThemeSource source = theme.From!;
        string? why;
        try
        {
            byte[]? kept = source == ThemeSource.BuiltIn ? BuiltInThemes.Bytes(code, theme.Name) : KeptThemes.Bytes(source, code, theme.Name);
            ThemeFile? file = kept is null ? null : (code ? ThemeFiles.ReadCodeColours(theme.Name, kept, kinds) : ThemeFiles.ReadTheme(theme.Name, kept, kinds)).Read;
            why = null;
            if (file?.Base is { Id: not null })
            {
                why = await Passenger.Core.BackgroundWork.Run(() => VsCodeBases.KeepAsync(source, code, theme.Name, file, CancellationToken.None));
            }
            if (why is null && file is not null && file.IconThemes.Any(t => t.Id is not null))
            {
                why = await Passenger.Core.BackgroundWork.Run(() => VsCodeIconSets.KeepAsync(source, code, theme.Name, file, CancellationToken.None));
            }
            if (why is null && file?.Base is not { Id: not null } && !(file is not null && file.IconThemes.Any(t => t.Id is not null)))
            {
                why = source.Kind is ThemeSourceKind.BuiltIn or ThemeSourceKind.Added or ThemeSourceKind.OpenVsx
                    ? $"{theme.Name} is no longer kept: {(source.Kind == ThemeSourceKind.OpenVsx ? "choose it again from VS Code themes" : "add its file again")} in {Settings.SettingsDialog.PlaceOfPage(Settings.SettingsDialog.Appearance)}"
                    : await Passenger.Core.BackgroundWork.Run(() => FetchOnceAsync(source, code, theme.Name, kinds));
            }
        }
        finally
        {
            fetching.Remove((code, theme));
        }
        if (why is not null)
        {
            unfetched[(code, theme)] = why;
            IdeErrors.Write($"Themes: {why}");
        }
        if (theme == (code ? Scheme : Look))
        {
            LayWanted();
        }
    }

    /// <summary>A theme of a name fetched from its source and kept; why not where it cannot be. Off the UI thread.</summary>
    public static async Task<string?> FetchOnceAsync(ThemeSource source, bool code, string name, IReadOnlyDictionary<string, ThemeTokenKind> kinds)
    {
        ThemeSource reached;
        try
        {
            reached = source.Reached;
        }
        catch (FormatException error)
        {
            return error.Message;
        }
        (byte[]? bytes, string? why) = await ThemeSourceReads.BytesAsync(reached, ThemeFiles.IndexFile, ThemeFiles.MostBytes, CancellationToken.None);
        if (bytes is null)
        {
            return $"{name} could not be fetched from {source.Shown}: {why}";
        }
        ThemeRead<ThemeIndex> index = ThemeFiles.ReadIndex($"{source.Shown}'s {ThemeFiles.IndexFile}", bytes);
        if (index.Read is not { } listed)
        {
            return $"{name} could not be fetched from {source.Shown}: {index.Refused}";
        }
        // The file named as the theme is tried first, as a source's files usually are.
        IReadOnlyList<string> paths = code ? listed.CodeColours : listed.Themes;
        foreach (string path in paths.OrderBy(p => Path.GetFileNameWithoutExtension(p) == name ? 0 : 1))
        {
            ListedTheme file = await ThemeSourceReads.FileAsync(source, reached, path, code, kinds, CancellationToken.None);
            if (file.Read.Read is { } theme && theme.Name == name && file.Bytes is { } whole)
            {
                // Everything it needs beside it, as choosing it in the picker keeps it.
                (Dictionary<string, byte[]> images, string? unseen) = await ThemeSourceReads.DependenciesAsync(file, reached, CancellationToken.None);
                if (unseen is not null)
                {
                    return unseen;
                }
                return await VsCodeBases.KeepAsync(source, code, name, theme, CancellationToken.None) ?? KeptThemes.Keep(source, code, name, whole, images);
            }
        }
        return $"{source.Shown} lists no {(code ? "code colour scheme" : "theme")} named {name} that reads whole";
    }

    private static void Say()
    {
        string? said = null;
        bool problem = false;
        foreach ((bool code, SourcedTheme? theme) in ((bool, SourcedTheme?)[])[(false, Look), (true, Scheme)])
        {
            if (theme is null || read.ContainsKey((code, theme)))
            {
                continue;
            }
            string own = code ? "the theme's own colours for the code" : $"{Passenger.Core.Product.Name}'s own theme";
            if (unfetched.TryGetValue((code, theme), out string? why))
            {
                said = $"{why}. {own} shows in its place until it can be";
                problem = true;
            }
            else if (fetching.ContainsKey((code, theme)))
            {
                said ??= $"{theme.Name} is being fetched from {theme.From?.Shown ?? theme.Source}, chosen before; {own} shows until it comes";
            }
        }
        if (said == Said && problem == SaidProblem)
        {
            return;
        }
        Said = said;
        SaidProblem = problem;
        SaidChanged?.Invoke(null, EventArgs.Empty);
    }

    private static void Lay(Application app, ThemeFile? theme, ThemeFile? scheme, Func<string, byte[]?> backgrounds, Func<string, byte[]?> icons, ThemeLayout? layout)
    {
        Passenger.Editor.BraceLevels.InForce = Passenger.Editor.BraceLevels.Given(level =>
        {
            string key = $"Syntax.Brace{level}";
            return theme is not null && ThemeFiles.Gives(theme, key) || scheme is not null && ThemeFiles.Gives(scheme, key);
        });
        // Made before those in force go; the scheme after the theme, so it wins.
        ResourceDictionary[] next = [.. ((ThemeFile?[])[theme, scheme]).OfType<ThemeFile>().Select(ThemeResources.Dictionary)];
        IList<IResourceProvider> merged = app.Resources.MergedDictionaries;
        foreach (IResourceProvider was in laid)
        {
            merged.Remove(was);
        }
        laid.Clear();
        foreach (ResourceDictionary tokens in next)
        {
            laid.Add(tokens);
            merged.Add(tokens);
        }
        if (states == StatePalette.ColourBlindSafe && StatesOver(app, theme) is { } palette)
        {
            laid.Add(palette);
            merged.Add(palette);
        }
        if (theme is not null && ThemeIcons.Dictionary(theme, icons) is { } iconDictionary)
        {
            laid.Add(iconDictionary);
            merged.Add(iconDictionary);
        }
        ResourceDictionary followed = Followed(app, theme);
        laid.Add(followed);
        merged.Add(followed);
        TakeAccentFromTokens(app);
        if ((theme?.Shows ?? ThemeShows.Both) != shows)
        {
            shows = theme?.Shows ?? ThemeShows.Both;
            UseVariant(app, chosenVariant);
        }
        ThemeLanguages.Use(theme, scheme);
        ThemeBackdrops.Use(theme, backgrounds);
        ThemeFonts fonts = theme?.Fonts ?? ThemeFonts.None;
        if (fonts != Fonts)
        {
            Fonts = fonts;
            FontsChanged?.Invoke(null, EventArgs.Empty);
        }
        if (!ReferenceEquals(layout, Layout))
        {
            Layout = layout;
            LayoutChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>The colours the theme gives none of that follow another (<see cref="ThemeFiles.Follows"/>), each as that one
    /// stands in the resources just laid, in dark and light.</summary>
    private static ResourceDictionary Followed(Application app, ThemeFile? theme)
    {
        ResourceDictionary followed = [];
        foreach (ThemeVariant variant in (ThemeVariant[])[ThemeVariant.Dark, ThemeVariant.Light])
        {
            ResourceDictionary held = [];
            foreach ((string token, string from) in ThemeFiles.Follows)
            {
                if ((theme is null || !ThemeFiles.Gives(theme, token))
                    && (held.TryGetValue(ThemeResources.KeyOf(from), out object? found) || app.TryGetResource(ThemeResources.KeyOf(from), variant, out found)))
                {
                    held[ThemeResources.KeyOf(token)] = found;
                }
            }
            followed.ThemeDictionaries[variant] = held;
        }
        return followed;
    }

    /// <summary>The colour-blind safe palette worked out from the grounds and words the theme and scheme just laid give, in
    /// dark and light; null where one is no plain colour, so the theme's own stand.</summary>
    private static ResourceDictionary? StatesOver(Application app, ThemeFile? theme)
    {
        bool high = theme?.Name == ThemeSource.HighContrast;
        Dictionary<string, TokenValue>[] variants = [[], []];
        ThemeVariant[] both = [ThemeVariant.Dark, ThemeVariant.Light];
        for (int i = 0; i < both.Length; i++)
        {
            if (ThemeResources.Colours(app, both[i], StateColours.Read) is not { } given)
            {
                return null;
            }
            foreach ((string token, uint colour) in StateColours.Tokens(given, high))
            {
                variants[i][token] = new ColourValue(colour, 1);
            }
        }
        return ThemeResources.Dictionary(new ThemeFile(nameof(StatePalette.ColourBlindSafe), string.Empty, new Dictionary<string, TokenValue>(), variants[0], variants[1]));
    }

    /// <summary>Fluent's own accented parts (a ticked box, a chosen radio button, a focused drop-down) in the theme's
    /// Passenger.Accent: Fluent takes the system's accent otherwise (the user's on macOS, #0078D4 headless).</summary>
    public static void TakeAccentFromTokens(Application app)
    {
        FluentTheme fluent = app.Styles.OfType<FluentTheme>().Single();
        foreach (ThemeVariant variant in (ThemeVariant[])[ThemeVariant.Dark, ThemeVariant.Light])
        {
            if (app.TryGetResource(TokenKeys.Accent, variant, out object? found) && found is ISolidColorBrush accent
                && (!fluent.Palettes.TryGetValue(variant, out ColorPaletteResources? existing) || existing.Accent != accent.Color))
            {
                fluent.Palettes[variant] = new ColorPaletteResources { Accent = accent.Color };
            }
        }
    }

    /// <summary>Puts a person's dark, light or system choice in force (Passenger's Program.ApplyTheme).</summary>
    public static void UseChoice(Application app, ThemeChoice choice) => UseVariant(app, choice switch
    {
        ThemeChoice.Dark => ThemeVariant.Dark,
        ThemeChoice.Light => ThemeVariant.Light,
        _ => ThemeVariant.Default,
    });
}
