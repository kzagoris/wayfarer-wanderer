// From Passenger 8a1df7e4 src/Passenger.App/Welcome/FirstStartView.cs, MIT (notices/Passenger/LICENSE): with Wayfarer's
// mark, name and pictures.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.VisualTree;
using WayfarerWanderer.App.Shell.Settings;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Welcome;

/// <summary>The first start's question, laid over the window before anything else: the theme, chosen from large pictures of
/// Wayfarer in each (its own and every theme it carries), then dark or light, chosen from pictures of the theme just chosen
/// in each, or the system's by a small choice under them, then the keymap, from a tile of each Settings offers showing its
/// own keys for a few actions. A click or Enter chooses, put in force at once through <c>change</c>, so the page itself is
/// drawn in it; the arrow keys move between the choices, Back returns to the question before, and Escape or Keep the
/// Defaults ends it keeping what is in force. Every key is the page's while it shows, so nothing of the IDE under it
/// runs.</summary>
public sealed class FirstStartView : UserControl, IOwnKeys
{
    /// <summary>The gap between two tiles.</summary>
    private const double Gap = Gaps.Page;
    private const int TilesPerRow = 3;

    /// <summary>The actions whose keys a keymap's tile shows.</summary>
    private static readonly string[] KeysShown = [AppActions.FindAction, AppActions.GoToFile, AppActions.SaveAll];

    private readonly Func<AppSettings> now;
    private readonly Action<Func<AppSettings, AppSettings>> change;
    private readonly Func<string, string> titleOf;
    private readonly Dictionary<string, Bitmap> pictures = [];
    private readonly TextBlock title = new() { Classes = { StyleClasses.WelcomeTitle } };
    private readonly TextBlock about = new() { Classes = { StyleClasses.WelcomeSubtitle }, TextWrapping = TextWrapping.Wrap };
    private readonly Grid tiles = new() { RowSpacing = Gap, ColumnSpacing = Gap };
    private readonly Button system;
    private readonly PathIcon systemChosen = new() { Classes = { StyleClasses.FirstStartCheck } };
    private readonly TextBlock systemWords = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button back = new() { Classes = { StyleClasses.Link, StyleClasses.FirstStartQuiet }, Content = "Back", VerticalAlignment = VerticalAlignment.Center };
    private readonly Button keep = new() { Content = "Keep the Defaults" };

    /// <param name="titleOf">An action's title, as the window's actions name it.</param>
    public FirstStartView(Func<AppSettings> now, Action<Func<AppSettings, AppSettings>> change, Func<string, string>? titleOf = null)
    {
        this.now = now;
        this.change = change;
        this.titleOf = titleOf ?? FallbackTitle;
        Classes.Add(StyleClasses.FirstStart);
        Focusable = true;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        Looks = [.. Carried()];

        Image mark = new() { Classes = { StyleClasses.WelcomeMark }, Source = new Bitmap(AssetLoader.Open(new Uri("avares://WayfarerWanderer.App/Shell/Assets/wayfarer.png"))) };
        RenderOptions.SetBitmapInterpolationMode(mark, BitmapInterpolationMode.HighQuality);
        Grid hero = new() { Classes = { StyleClasses.WelcomeHero }, ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        hero.Children.Add(mark);
        hero.Children.Add(new StackPanel { [Grid.ColumnProperty] = 1, VerticalAlignment = VerticalAlignment.Center, Children = { title, about } });

        systemChosen.Bind(PathIcon.DataProperty, systemChosen.GetResourceObservable(IconKeys.Check));
        system = new Button
        {
            Classes = { StyleClasses.FirstStartSystem },
            Content = new StackPanel { Classes = { StyleClasses.FirstStartCaption }, Children = { systemChosen, systemWords } },
        };
        system.Click += (_, _) => ChooseVariant(ThemeChoice.System);
        back.Click += (_, _) => Show(Shown == Screen.Keymap ? Screen.DarkOrLight : Screen.Theme);
        keep.Click += (_, _) => End();
        DockPanel foot = new() { Classes = { StyleClasses.FirstStartFoot } };
        StackPanel keeping = DialogFooter.Listed(keep);
        DockPanel.SetDock(keeping, Dock.Right);
        foot.Children.Add(keeping);
        foot.Children.Add(back);

        StackPanel page = new() { Classes = { StyleClasses.FirstStartPage }, Children = { hero, tiles, system, foot } };
        // As tall as the view at least, so the page stands in its middle; on a shorter view it scrolls.
        Panel middle = new() { Children = { page } };
        ScrollViewer scroller = new() { Content = middle };
        scroller.SizeChanged += (_, e) => middle.MinHeight = e.NewSize.Height;
        Content = scroller;
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        ActualThemeVariantChanged += (_, _) =>
        {
            // Refresh the system appearance caption while preserving keyboard focus.
            bool held = IsKeyboardFocusWithin;
            Fill();
            if (held)
            {
                FocusChoice();
            }
        };
        Loaded += (_, _) =>
        {
            // Let go of as the page left the window, so read again.
            if (pictures.Count == 0)
            {
                Fill();
            }
            FocusChoice();
        };
        Unloaded += (_, _) =>
        {
            foreach (Bitmap picture in pictures.Values)
            {
                picture.Dispose();
            }
            pictures.Clear();
        };
        Show(Screen.Theme);
    }

    /// <summary>The page's three questions.</summary>
    public enum Screen
    {
        Theme,
        DarkOrLight,
        Keymap,
    }

    /// <summary>A theme offered: Wayfarer's own (<see cref="Theme"/> null) or one it carries, its name and what it is like
    /// in a few words.</summary>
    public sealed record Look(SourcedTheme? Theme, string Name, string Words)
    {
        /// <summary>Its picture in dark or light, among the app's resources.</summary>
        public Uri Picture(bool dark) => FirstStartPictures.Place(Name, dark);
    }

    /// <summary>The themes offered, in the order shown: Wayfarer's own, then each it carries that has its pictures.</summary>
    public IReadOnlyList<Look> Looks { get; }

    /// <summary>The question shown.</summary>
    public Screen Shown { get; private set; }

    /// <summary>The tiles shown, in their order: the themes', Dark and Light, or the keymaps'.</summary>
    public IReadOnlyList<Button> Tiles => [.. tiles.Children.OfType<Button>()];

    /// <summary>The small choice under Dark and Light to follow the system's dark or light.</summary>
    public Button SystemChoice => system;

    /// <summary>The way back to the question before.</summary>
    public Button Back => back;

    /// <summary>Keep the Defaults, a footer's button, which ends the page keeping what is in force.</summary>
    public Button KeepDefaults => keep;

    /// <summary>The page ended, by a choice of keymap, Escape or Keep the Defaults.</summary>
    public event EventHandler? Ended;

    public bool TakesKey(KeyEventArgs e) => true;

    /// <summary>Wayfarer's own theme and every theme it carries whose pictures it carries too.</summary>
    private static IEnumerable<Look> Carried() =>
        Candidates().Where(look => AssetLoader.Exists(look.Picture(dark: true)) && AssetLoader.Exists(look.Picture(dark: false)));

    /// <summary>Wayfarer's own theme and every theme it carries, pictured or not: those the first start's pictures are
    /// taken of.</summary>
    public static IEnumerable<Look> Candidates()
    {
        yield return new Look(null, Themes.OwnName, "Roomy and rounded, in deep blues");
        foreach (ListedTheme listed in BuiltInThemes.Listed(ThemeResources.Kinds).Listed)
        {
            if (!listed.Code && listed.Read.Read is { } theme && listed.Named is { } named)
            {
                yield return new Look(named, theme.Name, theme.Description.Split(':')[0].Trim());
            }
        }
    }

    /// <summary>Shows a question, its tiles marking what is in force, the keys at that choice.</summary>
    public void Show(Screen screen)
    {
        Shown = screen;
        Fill();
        if (IsLoaded)
        {
            FocusChoice();
        }
    }

    /// <summary>The theme chosen: put in force and kept, then dark or light asked in it.</summary>
    public void ChooseLook(Look look)
    {
        change(settings => settings with { Look = look.Theme });
        Show(Screen.DarkOrLight);
    }

    /// <summary>Dark, light or the system's chosen: put in force and kept, then the keymap asked.</summary>
    public void ChooseVariant(ThemeChoice choice)
    {
        change(settings => settings with { Theme = choice });
        Show(Screen.Keymap);
    }

    /// <summary>A keymap chosen: put in force and kept, which ends the page.</summary>
    public void ChooseKeymap(Passenger.Editor.KeymapPreset keymap)
    {
        change(settings => settings with { Keymap = keymap });
        End();
    }

    /// <summary>The page ends, keeping what is in force.</summary>
    public void End() => Ended?.Invoke(this, EventArgs.Empty);

    /// <summary>The tiles, words and marks of the question shown, in the theme and dark or light in force.</summary>
    private void Fill()
    {
        AppSettings settings = now();
        tiles.Children.Clear();
        tiles.ColumnDefinitions.Clear();
        tiles.RowDefinitions.Clear();
        if (Shown == Screen.Theme)
        {
            title.Text = $"Welcome to {Product.Name}";
            about.Text = Themes.InHighContrast
                ? $"Your system asks for high contrast, so {ThemeSource.HighContrast} shows while it does. Choose the theme for when it no longer asks, "
                    + $"then dark or light. {SettingsDialog.PlaceOfPage(SettingsDialog.Appearance)} changes either at any time."
                : $"Choose a theme to begin, then dark or light. {SettingsDialog.PlaceOfPage(SettingsDialog.Appearance)} changes either at any time.";
            foreach (Look look in Looks)
            {
                Add(Tile(look.Name, look.Words, PreviewPair(look), look.Theme == settings.Look, () => ChooseLook(look)));
            }
        }
        else if (Shown == Screen.DarkOrLight)
        {
            Look look = Looks.FirstOrDefault(l => l.Theme == settings.Look) ?? Looks[0];
            title.Text = "Dark or light";
            about.Text = $"{look.Name} comes in both. {SettingsDialog.PlaceOfPage(SettingsDialog.Appearance)} changes it at any time.";
            Add(Tile("Dark", null, Preview(look.Picture(dark: true)), settings.Theme == ThemeChoice.Dark, () => ChooseVariant(ThemeChoice.Dark)));
            Add(Tile("Light", null, Preview(look.Picture(dark: false)), settings.Theme == ThemeChoice.Light, () => ChooseVariant(ThemeChoice.Light)));
        }
        else
        {
            title.Text = "Your keys";
            about.Text = $"Choose the keys your hands know. {SettingsDialog.PlaceOfPage(SettingsDialog.KeymapPage)} changes them and any shortcut at any time.";
            foreach (Passenger.Editor.KeymapPreset keymap in SettingsDialog.KeymapChoices)
            {
                Add(Tile(KnownAs(keymap), PresetWords(keymap), KeysPreview(settings with { Keymap = keymap }), settings.Keymap == keymap, () => ChooseKeymap(keymap)),
                    SettingsDialog.KeymapChoices.Length);
            }
        }
        system.IsVisible = Shown == Screen.DarkOrLight;
        systemWords.Text = SystemWords();
        systemChosen.IsVisible = settings.Theme == ThemeChoice.System;
        system.Classes.Set(StyleClasses.Chosen, systemChosen.IsVisible);
        back.IsVisible = Shown != Screen.Theme;
    }

    /// <summary>A keymap's name as people know it, whatever the system.</summary>
    private static string KnownAs(Passenger.Editor.KeymapPreset keymap) => keymap switch
    {
        Passenger.Editor.KeymapPreset.VSCode => "VS Code",
        Passenger.Editor.KeymapPreset.IntelliJ => "IntelliJ IDEA",
        Passenger.Editor.KeymapPreset.Emacs => "Emacs",
        _ => "Visual Studio",
    };

    /// <summary>Which of a keymap's own it is on this system, where they differ: Visual Studio for Mac's on the Mac.</summary>
    private static string PresetWords(Passenger.Editor.KeymapPreset keymap) => (keymap, OperatingSystem.IsMacOS()) switch
    {
        (Passenger.Editor.KeymapPreset.VisualStudio, true) => "Visual Studio for Mac's keys",
        (Passenger.Editor.KeymapPreset.VisualStudio, false) => "Visual Studio's keys",
        (Passenger.Editor.KeymapPreset.VSCode, true) => "VS Code's keys on macOS",
        (Passenger.Editor.KeymapPreset.VSCode, false) => "VS Code's keys",
        (Passenger.Editor.KeymapPreset.IntelliJ, true) => "IntelliJ IDEA's keys on macOS",
        (Passenger.Editor.KeymapPreset.IntelliJ, false) => "IntelliJ IDEA's keys",
        _ => "Emacs's keys on every system",
    };

    /// <summary>A keymap's own keys for <see cref="KeysShown"/>, each action's name over its first shortcut in a box as the
    /// Keymap page shows it, framed as a picture tile is.</summary>
    private Border KeysPreview(AppSettings with)
    {
        Passenger.Editor.Keymap keymap = AppActions.Keymap(with);
        StackPanel keys = new() { Margin = new Thickness(Gaps.Normal), Spacing = Gaps.Small };
        foreach (string action in KeysShown)
        {
            StackPanel one = new()
            {
                Children =
                {
                    new TextBlock { Classes = { StyleClasses.FirstStartWords }, Text = titleOf(action), TextWrapping = TextWrapping.Wrap },
                },
            };
            if (KeyWords.Of(keymap, action) is { } first)
            {
                Border box = SettingsDialog.KeyBox(first);
                box.HorizontalAlignment = HorizontalAlignment.Left;
                one.Children.Add(box);
            }
            keys.Children.Add(one);
        }
        return new Border { Classes = { StyleClasses.FirstStartPicture }, Child = keys };
    }

    private static string FallbackTitle(string action) => action switch
    {
        AppActions.FindAction => "Find Action…",
        AppActions.GoToFile => "Go to File…",
        AppActions.SaveAll => "Save All",
        _ => action,
    };

    private void Add(Button tile, int perRow = TilesPerRow)
    {
        int column = tiles.Children.Count % perRow;
        if (column == 0)
        {
            tiles.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }
        if (tiles.RowDefinitions.Count == 1)
        {
            tiles.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        }
        Grid.SetColumn(tile, column);
        Grid.SetRow(tile, tiles.RowDefinitions.Count - 1);
        tiles.Children.Add(tile);
    }

    private Grid PreviewPair(Look look)
    {
        Grid pair = new() { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 4 };
        foreach (bool dark in new[] { true, false })
        {
            StackPanel variant = new()
            {
                Children =
                {
                    Preview(look.Picture(dark)),
                    new TextBlock { Classes = { StyleClasses.FirstStartWords }, Text = dark ? "Dark" : "Light" },
                },
            };
            Grid.SetColumn(variant, dark ? 0 : 1);
            pair.Children.Add(variant);
        }
        return pair;
    }

    private Border Preview(Uri picture)
    {
        // Never wider than its pixels keep sharp.
        Image image = new() { Source = Picture(picture), Stretch = Stretch.Uniform, MaxWidth = FirstStartPictures.Widest };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        return new Border { Classes = { StyleClasses.FirstStartPicture }, Child = image };
    }

    private static Button Tile(string name, string? words, Control preview, bool chosen, Action choose)
    {
        PathIcon check = new() { Classes = { StyleClasses.FirstStartCheck }, IsVisible = chosen };
        check.Bind(PathIcon.DataProperty, check.GetResourceObservable(IconKeys.Check));
        TextBlock named = new() { Classes = { StyleClasses.FirstStartName }, Text = name };
        TextBlock said = new() { Classes = { StyleClasses.FirstStartWords }, Text = words, IsVisible = words is not null, TextWrapping = TextWrapping.Wrap };
        Button tile = new()
        {
            Classes = { StyleClasses.FirstStartTile },
            Content = new StackPanel
            {
                Children = { preview, new StackPanel { Classes = { StyleClasses.FirstStartCaption }, Children = { check, named } }, said },
            },
        };
        tile.Classes.Set(StyleClasses.Chosen, chosen);
        AutomationProperties.SetName(tile, name);
        tile.Click += (_, _) => choose();
        return tile;
    }

    /// <summary>The small choice's words: to follow the system, saying which it is now where the system says.</summary>
    private static string SystemWords()
    {
        string? shown = Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant switch
        {
            Avalonia.Platform.PlatformThemeVariant.Dark => "dark",
            Avalonia.Platform.PlatformThemeVariant.Light => "light",
            _ => null,
        };
        return shown is null ? "Follow the system" : $"Follow the system ({shown} now)";
    }

    /// <summary>A picture the app carries, read once while the page shows.</summary>
    private Bitmap Picture(Uri place)
    {
        string key = place.ToString();
        if (!pictures.TryGetValue(key, out Bitmap? picture))
        {
            using Stream stream = AssetLoader.Open(place);
            picture = new Bitmap(stream);
            pictures[key] = picture;
        }
        return picture;
    }

    /// <summary>The keys at the choice in force, unringed until a key moves them: its tile, or the system's choice.</summary>
    private void FocusChoice()
    {
        Control? chosen = Tiles.FirstOrDefault(t => t.Classes.Contains(StyleClasses.Chosen));
        if (system.IsVisible && system.Classes.Contains(StyleClasses.Chosen))
        {
            chosen = system;
        }
        (chosen ?? Tiles.FirstOrDefault() ?? (Control)this).Focus();
    }

    /// <summary>Left and Right move between the tiles, Down to the system's choice under them and Up back; Escape ends the
    /// page keeping what is in force. Enter and Space are the focused button's own.</summary>
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }
        IReadOnlyList<Button> shown = Tiles;
        int perRow = Shown == Screen.Keymap ? SettingsDialog.KeymapChoices.Length : TilesPerRow;
        Control? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        int at = focused is null ? -1 : shown.ToList().FindIndex(t => t == focused || t.IsVisualAncestorOf(focused));
        switch (e.Key)
        {
            case Key.Escape:
                End();
                break;
            case Key.Left or Key.Right when at >= 0:
                shown[Math.Clamp(at + (e.Key == Key.Right ? 1 : -1), 0, shown.Count - 1)].Focus(NavigationMethod.Directional);
                break;
            case Key.Left or Key.Right or Key.Up when at < 0:
                (shown.FirstOrDefault(t => t.Classes.Contains(StyleClasses.Chosen)) ?? shown[0]).Focus(NavigationMethod.Directional);
                break;
            case Key.Down when at >= 0 && at + perRow < shown.Count:
                shown[at + perRow].Focus(NavigationMethod.Directional);
                break;
            case Key.Up when at >= perRow:
                shown[at - perRow].Focus(NavigationMethod.Directional);
                break;
            case Key.Down when at >= 0 && system.IsVisible:
                system.Focus(NavigationMethod.Directional);
                break;
            case Key.Down when at < 0 && focused != system:
                shown[0].Focus(NavigationMethod.Directional);
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
