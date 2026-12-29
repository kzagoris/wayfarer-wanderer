// From Passenger 494009d7 src/Passenger.App/Settings/Setting.cs, MIT (notices/Passenger/LICENSE): .editorconfig cut.
// Taken from v0.5.1: a size below the least refused with why; a number that follows another until given (090c561d2). Left at the stamp: the move to Words.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Passenger.Core;
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell.Settings;

/// <summary>Where a setting's own row stands in Settings and what finds it: its page, its label, the words a search
/// matches beside those, and a note under its editor where what it does needs saying.</summary>
public sealed record SettingRow(string Page, string Label, string Words, string? Note = null)
{
    /// <summary>Whether its row takes effect under the settings as they stand, and why not where not: a row another greys
    /// while it is off (a line length while wrapping is off).</summary>
    public SettingWhen? When { get; init; }

    /// <summary>The note as Settings shows it.</summary>
    public string? NoteShown => Note;
}

/// <summary>What a row takes effect under, and the words said on it while it does not.</summary>
public sealed record SettingWhen(Func<AppSettings, bool> Holds, string Why);

/// <summary>A setting of one value, declared once in <see cref="Declared"/>: how it is read and written, what it allows (a
/// number's range, an enum's values) and its own row in Settings, where it has one. Its editor and its clamp come from
/// here; a row that edits two settings, a radio group or one that follows another setting is the dialog's, built round
/// the editor made here where one fits.</summary>
public abstract class Setting
{
    protected Setting(SettingRow? row)
    {
        Row = row;
        Declared.All.Add(this);
    }

    public SettingRow? Row { get; }

    /// <summary>The control that edits it, showing its value in <paramref name="now"/>; each edit goes through
    /// <paramref name="change"/>.</summary>
    public abstract Control Editor(AppSettings now, Action<Func<AppSettings, AppSettings>> change);

    /// <summary>The settings with this one brought into what it allows.</summary>
    public abstract AppSettings Clamp(AppSettings settings);

    /// <summary>Why a change from <paramref name="was"/> to <paramref name="now"/> gives this setting a value Settings
    /// refuses, naming the setting; null where it leaves the value be or the new one is allowed.</summary>
    public virtual string? Refused(AppSettings was, AppSettings now) => null;

    /// <summary>The settings with this one's value as it stands in force where a theme gives it and the person gave none.</summary>
    public virtual AppSettings FilledIn(AppSettings settings) => settings;

    /// <summary>The settings with this one at another value it takes, which tells what it is kept as (<see cref="Member"/>).</summary>
    public abstract AppSettings Other(AppSettings settings);

    /// <summary>The values an .editorconfig key saying over it takes (<see cref="SettingRow.Over"/>) where they are few, as
    /// its reader takes them; none for a number's or a text's.</summary>
    public virtual IReadOnlyList<string> EditorConfigValues => [];

    /// <summary>Its name in settings.json, as the agents' settings tool names it: the member <see cref="Other"/> changes.</summary>
    public string Member => member ??= SettingMembers.Changed(new AppSettings(), Other(new AppSettings()))[0].Split('.')[0];

    private string? member;
}

/// <summary>A setting on or off, edited by a check box.</summary>
public sealed class ToggleSetting(Func<AppSettings, bool> get, Func<AppSettings, bool, AppSettings> set, SettingRow? row = null) : Setting(row)
{
    public override Control Editor(AppSettings now, Action<Func<AppSettings, AppSettings>> change)
    {
        CheckBox box = new() { IsChecked = get(now) };
        box.IsCheckedChanged += (_, _) => change(s => set(s, box.IsChecked == true));
        return box;
    }

    public override AppSettings Clamp(AppSettings settings) => settings;

    public override AppSettings Other(AppSettings settings) => set(settings, !get(settings));

    public override IReadOnlyList<string> EditorConfigValues => ["true", "false"];
}

/// <summary>A number held between <paramref name="min"/> and <paramref name="max"/>, edited by a spin box in steps of
/// <paramref name="step"/>, its unit after it where it has one; one that may be left unset (<paramref name="given"/> false)
/// shows the value in force and stays unset until changed.</summary>
public sealed class NumberSetting(Func<AppSettings, double> get, Func<AppSettings, double, AppSettings> set, double min, double max, double step,
    SettingRow? row = null, string? unit = null, Func<AppSettings, bool>? given = null,
    (string Words, Func<AppSettings, AppSettings> Unset)? same = null) : Setting(row)
{
    public override Control Editor(AppSettings now, Action<Func<AppSettings, AppSettings>> change) =>
        same is { } follows && given is not null ? Following(now, change, follows) : unit is null ? Box(now, change) : WithUnit(Box(now, change), unit);

    /// <summary>The box beside a check of <paramref name="follows"/>'s words, which, checked, gives the value back to what it
    /// follows where none is given, the box greyed showing that value; unchecked, the value shown is given.</summary>
    private NarrowingField Following(AppSettings now, Action<Func<AppSettings, AppSettings>> change, (string Words, Func<AppSettings, AppSettings> Unset) follows)
    {
        // The settings as last changed here, so the box shows the value in force as the check turns, the box's own change
        // heard only while the value is the person's to give.
        AppSettings latest = now;
        bool showing = false;
        NumericUpDown box = Box(now, edit =>
        {
            if (!showing)
            {
                change(s => latest = edit(s));
            }
        });
        CheckBox check = new() { Content = follows.Words, IsChecked = !given!(now), VerticalAlignment = VerticalAlignment.Center };
        box.IsEnabled = !check.IsChecked.Value;
        ToolTip.SetShowOnDisabled(box, true);
        ToolTip.SetTip(box, check.IsChecked.Value ? $"Clear {follows.Words} to set a number of its own" : null);
        check.IsCheckedChanged += (_, _) =>
        {
            bool following = check.IsChecked == true;
            box.IsEnabled = !following;
            ToolTip.SetTip(box, following ? $"Clear {follows.Words} to set a number of its own" : null);
            change(s => latest = following ? follows.Unset(s) : set(s, get(s)));
            showing = true;
            box.Value = (decimal)get(latest);
            showing = false;
        };
        return new NarrowingField(box, check) { Most = OptionRow.NumberWidth };
    }

    /// <summary>A number box with its unit after it, the box as wide as a number's where there is room.</summary>
    public static NarrowingField WithUnit(NumericUpDown box, string unit) =>
        new(box, new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center }) { Most = OptionRow.NumberWidth };

    /// <summary>The spin box alone, for a row the dialog builds round it.</summary>
    public NumericUpDown Box(AppSettings now, Action<Func<AppSettings, AppSettings>> change)
    {
        NumericUpDown number = new()
        {
            Value = (decimal)get(now), Minimum = (decimal)min, Maximum = (decimal)max, Increment = (decimal)step, MaxWidth = OptionRow.NumberWidth,
            HorizontalAlignment = HorizontalAlignment.Stretch, FormatString = step < 1 ? "0.0" : "0",
        };
        number.ValueChanged += (_, e) =>
        {
            if (e.NewValue is { } next)
            {
                change(s => set(s, (double)next));
            }
        };
        return number;
    }

    public override AppSettings Clamp(AppSettings settings) =>
        given is not null && !given(settings) ? settings : set(settings, Math.Clamp(get(settings), min, max));

    public override AppSettings FilledIn(AppSettings settings) => given is not null && !given(settings) ? set(settings, get(settings)) : settings;

    public override AppSettings Other(AppSettings settings) => set(settings, get(settings) == min ? max : min);
}

/// <summary>A size chosen from a drop-down of <paramref name="sizes"/> (1.5 shown as 150%), from the least to the most: the
/// choice is made in a list that closes as it is made, so a size the window takes at once never moves what the pointer is
/// on. A size off the list (written by hand) is shown as one of its own and kept; any is held between the least and most,
/// and one below the least is refused saying <paramref name="belowLeast"/>, why the list goes no lower, where it says.</summary>
public sealed class SizeSetting(Func<AppSettings, double> get, Func<AppSettings, double, AppSettings> set, IReadOnlyList<double> sizes, SettingRow? row = null,
    string? belowLeast = null) : Setting(row)
{
    public override Control Editor(AppSettings now, Action<Func<AppSettings, AppSettings>> change) => Box(now, change);

    /// <summary>The drop-down alone, for a row the dialog builds round it.</summary>
    public ComboBox Box(AppSettings now, Action<Func<AppSettings, AppSettings>> change)
    {
        double value = get(now);
        double[] offered = sizes.Contains(value) ? [.. sizes] : [.. sizes.Append(value).Order()];
        FormDropDown box = new()
        {
            ItemsSource = offered.Select(Percent).ToArray(),
            SelectedIndex = Array.IndexOf(offered, value),
        };
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0)
            {
                change(s => set(s, offered[box.SelectedIndex]));
            }
        };
        return box;
    }

    /// <summary>A size as the list shows it: 1.25 as 125%.</summary>
    public static string Percent(double size) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{size * 100:0.#}%");

    public override AppSettings Clamp(AppSettings settings) => set(settings, Math.Clamp(get(settings), sizes[0], sizes[^1]));

    public override string? Refused(AppSettings was, AppSettings now) =>
        belowLeast is not null && get(now) != get(was) && get(now) < sizes[0]
            ? $"{Row!.Label} {Percent(get(now))} ({SettingsDialog.PlaceOfPage(Row.Page)}) {belowLeast}"
            : null;

    public override AppSettings Other(AppSettings settings) => set(settings, get(settings) == sizes[0] ? sizes[^1] : sizes[0]);

    /// <summary>The settings at the next size of the list above the one set (<paramref name="up"/>), or below it, a size off
    /// the list stepping to the nearest on that side; null where none is.</summary>
    public AppSettings? Stepped(AppSettings settings, bool up)
    {
        double now = get(settings);
        double[] beyond = [.. sizes.Where(size => up ? size > now : size < now)];
        return beyond.Length == 0 ? null : set(settings, up ? beyond.Min() : beyond.Max());
    }

    /// <summary>The settings at the size set by nobody.</summary>
    public AppSettings Unset(AppSettings settings) => set(settings, get(new AppSettings()));
}

/// <summary>One of an enum's values, edited by a drop-down of the names Settings gives them, in <paramref name="choices"/>'
/// order (the enum's own names where it gives none); a value this build does not know goes back to its default.</summary>
public sealed class ChoiceSetting<T> : Setting where T : struct, Enum
{
    private readonly Func<AppSettings, T> get;
    private readonly Func<AppSettings, T, AppSettings> set;
    private readonly IReadOnlyList<(T Value, string Name)> choices;
    private readonly T fallback;

    public ChoiceSetting(Func<AppSettings, T> get, Func<AppSettings, T, AppSettings> set, IReadOnlyList<(T Value, string Name)>? choices = null, SettingRow? row = null)
        : base(row)
    {
        this.get = get;
        this.set = set;
        this.choices = choices ?? [.. Enum.GetValues<T>().Select(v => (v, v.ToString()))];
        fallback = get(new AppSettings());
    }

    public override Control Editor(AppSettings now, Action<Func<AppSettings, AppSettings>> change) => Box(now, change);

    /// <summary>The drop-down alone, for a row the dialog builds round it.</summary>
    public ComboBox Box(AppSettings now, Action<Func<AppSettings, AppSettings>> change)
    {
        T value = get(now);
        FormDropDown box = new()
        {
            ItemsSource = choices.Select(c => c.Name).ToArray(),
            SelectedIndex = choices.Select(c => c.Value).ToList().IndexOf(value),
        };
        box.SelectionChanged += (_, _) => change(s => set(s, choices[Math.Max(0, box.SelectedIndex)].Value));
        return box;
    }

    public override AppSettings Clamp(AppSettings settings) => Enum.IsDefined(get(settings)) ? settings : set(settings, fallback);

    public override AppSettings Other(AppSettings settings) =>
        set(settings, choices.Select(c => c.Value).FirstOrDefault(v => !EqualityComparer<T>.Default.Equals(v, get(settings))));

    /// <summary>Its values' names with their words parted by underscores (<c>do_not_touch</c>), which a reader taking a name
    /// with or without them takes.</summary>
    public override IReadOnlyList<string> EditorConfigValues => [.. choices.Select(c => Parted(c.Value.ToString()))];

    private static string Parted(string name)
    {
        System.Text.StringBuilder parted = new();
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1]))
            {
                parted.Append('_');
            }
            parted.Append(char.ToLowerInvariant(name[i]));
        }
        return parted.ToString();
    }
}

/// <summary>A program to start, by its command line (its path, then its arguments), or null for the one found, which an
/// empty box shows once found off the UI thread: a line naming no program is refused.</summary>
public sealed class ProgramSetting(Func<AppSettings, string?> get, Func<AppSettings, string?, AppSettings> set, Func<string> found, SettingRow row) : Setting(row)
{
    /// <summary>Why a line naming no program is refused.</summary>
    private const string NamesNone = "names no program to start: the program's path comes first, its arguments after it";

    public override Control Editor(AppSettings now, Action<Func<AppSettings, AppSettings>> change)
    {
        TextBox line = new() { Text = get(now) ?? string.Empty };
        TextBlock problem = new() { TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Left };
        problem.Classes.Add(StyleClasses.Error);
        IdeErrors.Observe(FoundAsync());
        Said();
        line.TextChanged += (_, _) =>
        {
            change(s => set(s, string.IsNullOrWhiteSpace(line.Text) ? null : line.Text.Trim()));
            Said();
        };
        return new StackPanel { Spacing = Gaps.Tight, MaxWidth = OptionRow.EditorWidth, Children = { line, problem } };

        // The program an empty line runs, looked for off the window's thread: a search may walk every PATH folder.
        async Task FoundAsync() => line.PlaceholderText = await BackgroundWork.Run(found);

        void Said()
        {
            problem.IsVisible = Terminal.CommandLine.NamesNoProgram(line.Text);
            problem.Text = problem.IsVisible ? $"This {NamesNone}" : null;
        }
    }

    public override AppSettings Clamp(AppSettings settings) => string.IsNullOrWhiteSpace(get(settings)) ? set(settings, null) : settings;

    public override AppSettings Other(AppSettings settings) => set(settings, get(settings) is null ? "program" : null);

    public override string? Refused(AppSettings was, AppSettings now) => get(now) is { } line && line != get(was) && Terminal.CommandLine.NamesNoProgram(line)
        ? $"{Row!.Label} {line.Trim()} ({SettingsDialog.PlaceOfPage(Row.Page)}) {NamesNone}"
        : null;
}

/// <summary>A line of text, or null where it is blank, edited in a box with why it will not do under it where
/// <paramref name="refused"/> says: a formatter file's profile name.</summary>
public sealed class TextSetting(Func<AppSettings, string?> get, Func<AppSettings, string?, AppSettings> set, SettingRow row,
    Func<AppSettings, string?>? refused = null, Func<AppSettings, bool>? shown = null) : Setting(row)
{
    public override Control Editor(AppSettings now, Action<Func<AppSettings, AppSettings>> change)
    {
        TextBox line = new() { Text = get(now) ?? string.Empty };
        TextBlock problem = new() { TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Left };
        problem.Classes.Add(StyleClasses.Error);
        AppSettings latest = now;
        void Said()
        {
            string? why = shown is not null && !shown(latest) ? null : refused?.Invoke(latest);
            problem.IsVisible = why is not null;
            problem.Text = why;
        }
        Said();
        line.TextChanged += (_, _) =>
        {
            change(s => latest = set(s, string.IsNullOrWhiteSpace(line.Text) ? null : line.Text.Trim()));
            Said();
        };
        return new StackPanel { Spacing = Gaps.Tight, MaxWidth = OptionRow.EditorWidth, Children = { line, problem } };
    }

    public override AppSettings Clamp(AppSettings settings) =>
        set(settings, string.IsNullOrWhiteSpace(get(settings)) ? null : get(settings)!.Trim());

    public override AppSettings Other(AppSettings settings) => set(settings, get(settings) is null ? "other" : null);

    public override string? Refused(AppSettings was, AppSettings now) =>
        refused is not null && !Equals(get(now), get(was)) && refused(now) is { } why
            ? $"{Row!.Label} ({SettingsDialog.PlaceOfPage(Row.Page)}) {why}"
            : null;
}

/// <summary>The Eclipse formatter XML file a Java formatter choice reads: its path in a box, a Browse button for
/// picking it, and why it will not do under it (gone, unreadable, its named profile not in it, or no profile
/// named where the file has several), which also refuses OK and Apply.</summary>
public sealed class FormatterFileSetting(Func<AppSettings, string?> get, Func<AppSettings, string?, AppSettings> set, SettingRow row) : Setting(row)
{
    public override Control Editor(AppSettings now, Action<Func<AppSettings, AppSettings>> change)
    {
        TextBox line = new() { Text = get(now) ?? string.Empty, PlaceholderText = "No file chosen" };
        TextBlock problem = new() { TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Left };
        problem.Classes.Add(StyleClasses.Error);
        Button browse = new() { Content = "Browse…", VerticalAlignment = VerticalAlignment.Center };
        browse.Click += async (_, _) =>
        {
            TopLevel? top = TopLevel.GetTopLevel(line);
            if (top is null)
            {
                return;
            }
            var picked = await top.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = "Eclipse formatter XML file",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new Avalonia.Platform.Storage.FilePickerFileType("Eclipse formatter XML") { Patterns = ["*.xml"] },
                    Avalonia.Platform.Storage.FilePickerFileTypes.All,
                ],
            });
            if (picked.FirstOrDefault()?.TryGetLocalPath() is { } path)
            {
                line.Text = path;
            }
        };
        DockPanel box = new() { HorizontalSpacing = Gaps.Small, MaxWidth = OptionRow.EditorWidth };
        DockPanel.SetDock(browse, Dock.Right);
        box.Children.Add(browse);
        box.Children.Add(line);
        AppSettings latest = now;
        void Said()
        {
            // Said of the box as it stands: the choice it belongs to may have been changed since the dialog
            // opened, which the box's own words still answer for. Only an absolute path is accepted here - a
            // relative one typed or pasted in would be checked against the working folder while the server
            // reads it against the project - and Browse gives an absolute one. A relative path written into
            // settings by hand is still resolved against the project where the server reads it.
            string? why = string.IsNullOrWhiteSpace(line.Text)
                ? latest.JavaFormatter == Jvm.JavaFormatterChoice.File ? "no file is named: choose an Eclipse formatter XML file" : null
                : !Path.IsPathRooted(line.Text.Trim())
                    ? $"the path \"{line.Text.Trim()}\" must be absolute: Browse gives a full path"
                    : Jvm.JavaFormatterFiles.WhyNot(new(latest.JavaFormatter, line.Text, latest.JavaFormatterProfile));
            problem.IsVisible = why is not null;
            problem.Text = why;
        }
        Said();
        line.TextChanged += (_, _) =>
        {
            change(s => latest = set(s, string.IsNullOrWhiteSpace(line.Text) ? null : line.Text.Trim()));
            Said();
        };
        return new StackPanel { Spacing = Gaps.Tight, Children = { box, problem } };
    }

    public override AppSettings Clamp(AppSettings settings) =>
        set(settings, string.IsNullOrWhiteSpace(get(settings)) ? null : get(settings)!.Trim());

    public override AppSettings Other(AppSettings settings) => set(settings, get(settings) is null ? "formatter.xml" : null);

    public override string? Refused(AppSettings was, AppSettings now)
    {
        Jvm.JavaFormatterSelection choice = new(now.JavaFormatter, get(now), now.JavaFormatterProfile);
        bool changed = now.JavaFormatter != was.JavaFormatter || get(now) != get(was) || now.JavaFormatterProfile != was.JavaFormatterProfile;
        if (changed && get(now) is { Length: > 0 } file && !Path.IsPathRooted(file.Trim()))
        {
            return $"{Row!.Label} ({SettingsDialog.PlaceOfPage(Row.Page)}) the path \"{file.Trim()}\" must be absolute: Browse gives a full path";
        }
        return changed && Jvm.JavaFormatterFiles.WhyNot(choice) is { } why
            ? $"{Row!.Label} ({SettingsDialog.PlaceOfPage(Row.Page)}) {why}"
            : null;
    }
}

/// <summary>The class patterns stepping never enters, edited as a list: each pattern its own box, with Add, where
/// a box is cleared its pattern's button removes it, and Restore defaults; a pattern that is no class name
/// pattern is said under the list and refuses OK and Apply.</summary>
public sealed class StepFiltersSetting(Func<AppSettings, IReadOnlyList<string>?> get, Func<AppSettings, IReadOnlyList<string>, AppSettings> set, SettingRow row) : Setting(row)
{
    public override Control Editor(AppSettings now, Action<Func<AppSettings, AppSettings>> change)
    {
        List<string> entries = [.. get(now) ?? Jvm.JvmStepFilters.Defaults];
        List<TextBox> rowBoxes = [];
        StackPanel rows = new() { Spacing = Gaps.Tight };
        TextBlock problem = new() { TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Left };
        problem.Classes.Add(StyleClasses.Error);
        Button add = new() { Content = "Add pattern" };
        Button restore = new() { Content = "Restore defaults" };
        void Publish()
        {
            change(s => set(s, [.. entries.Select(e => e.Trim())]));
            Said();
        }
        void Said()
        {
            string? why = entries.Select(e => Jvm.JvmStepFilters.WhyNot(e)).FirstOrDefault(w => w is not null);
            string? bad = entries.FirstOrDefault(e => Jvm.JvmStepFilters.WhyNot(e) is not null);
            problem.IsVisible = bad is not null;
            problem.Text = bad is null ? null : $"\"{bad.Trim()}\" {why}";
        }
        void Rebuild()
        {
            rows.Children.Clear();
            rowBoxes.Clear();
            for (int i = 0; i < entries.Count; i++)
            {
                TextBox line = new() { Text = entries[i], PlaceholderText = "java.*" };
                rowBoxes.Add(line);
                line.TextChanged += (_, _) =>
                {
                    // TextChanged is posted: a row removed since may already be gone, and its box with it.
                    int at = rowBoxes.IndexOf(line);
                    if (at < 0)
                    {
                        return;
                    }
                    entries[at] = line.Text ?? string.Empty;
                    Publish();
                };
                Button remove = new() { Content = "Remove", VerticalAlignment = VerticalAlignment.Center };
                remove.Click += (_, _) =>
                {
                    int at = rowBoxes.IndexOf(line);
                    if (at >= 0)
                    {
                        entries.RemoveAt(at);
                    }
                    Rebuild();
                    Publish();
                };
                DockPanel row = new() { HorizontalSpacing = Gaps.Small, MaxWidth = OptionRow.EditorWidth };
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                row.Children.Add(line);
                rows.Children.Add(row);
            }
            if (entries.Count == 0)
            {
                rows.Children.Add(new TextBlock
                {
                    Text = "No patterns: stepping enters every class.",
                    Classes = { StyleClasses.Muted },
                    TextWrapping = TextWrapping.Wrap,
                });
            }
        }
        add.Click += (_, _) =>
        {
            entries.Add(string.Empty);
            Rebuild();
            Publish();
            if (rows.Children.OfType<DockPanel>().LastOrDefault()?.Children.OfType<TextBox>().FirstOrDefault() is { } last)
            {
                last.Focus();
                last.CaretIndex = 0;
            }
        };
        restore.Click += (_, _) =>
        {
            entries.Clear();
            entries.AddRange(Jvm.JvmStepFilters.Defaults);
            Rebuild();
            Publish();
        };
        Rebuild();
        Said();
        StackPanel buttons = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Small, Children = { add, restore } };
        return new StackPanel { Spacing = Gaps.Small, Children = { rows, problem, buttons } };
    }

    public override AppSettings Clamp(AppSettings settings) =>
        set(settings, get(settings) is { } patterns ? Jvm.JvmStepFilters.ValidOnly(patterns) : Jvm.JvmStepFilters.Defaults);

    public override AppSettings Other(AppSettings settings) =>
        set(settings, get(settings) is { } patterns && patterns.SequenceEqual(Jvm.JvmStepFilters.Defaults) ? [] : Jvm.JvmStepFilters.Defaults);

    public override string? Refused(AppSettings was, AppSettings now)
    {
        IReadOnlyList<string> after = get(now) ?? [];
        if (after.SequenceEqual(get(was) ?? []))
        {
            return null;
        }
        string? bad = after.FirstOrDefault(p => Jvm.JvmStepFilters.WhyNot(p) is not null);
        return bad is null ? null : $"{Row!.Label} \"{bad.Trim()}\" ({SettingsDialog.PlaceOfPage(Row.Page)}) {Jvm.JvmStepFilters.WhyNot(bad)}";
    }
}

/// <summary>One of an enum's values that a theme may give and the person's own choice wins over, edited by a drop-down: its
/// first choice follows the theme (naming what that gives now), then the values by the names Settings gives them. Left
/// unchosen it stays unset, and a value this build does not know follows the theme again.</summary>
public sealed class ThemedChoiceSetting<T>(Func<AppSettings, T?> own, Func<AppSettings, T> inForce, Func<AppSettings, T?, AppSettings> set,
    IReadOnlyList<(T Value, string Name)> choices, SettingRow row) : Setting(row) where T : struct, Enum
{
    public override Control Editor(AppSettings now, Action<Func<AppSettings, AppSettings>> change)
    {
        T themes = inForce(set(now, null));
        string[] names = [$"Theme default ({NameOf(themes)})", .. choices.Select(c => c.Name)];
        FormDropDown box = new()
        {
            ItemsSource = names,
            SelectedIndex = own(now) is { } chosen ? 1 + choices.Select(c => c.Value).ToList().IndexOf(chosen) : 0,
        };
        box.SelectionChanged += (_, _) => change(s => set(s, box.SelectedIndex > 0 ? choices[box.SelectedIndex - 1].Value : null));
        return box;
    }

    /// <summary>The name Settings gives a value.</summary>
    public string NameOf(T value) => choices.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, value)).Name ?? value.ToString();

    public override AppSettings Clamp(AppSettings settings) => own(settings) is { } chosen && !Enum.IsDefined(chosen) ? set(settings, null) : settings;

    public override AppSettings FilledIn(AppSettings settings) => own(settings) is null ? set(settings, inForce(settings)) : settings;

    public override AppSettings Other(AppSettings settings) => set(settings, own(settings) is null ? choices[0].Value : null);
}

/// <summary>A font family by name (<paramref name="property"/>'s), chosen from a drop-down of what <paramref name="fonts"/>
/// offers (the carried font, any choices of its own, the installed families it takes), each named in its own face, the
/// list filled once the installed ones are found off the UI thread; null for the first choice, <paramref name="none"/>'s
/// (the carried font where it names none). A name the fonts refuse is refused, saying why.</summary>
public sealed class FontSetting(string property, Func<AppSettings, string?> get, Func<AppSettings, string?, AppSettings> set, string? none,
    FontChoices fonts, SettingRow row) : Setting(row)
{
    /// <summary>The AppSettings property it reads.</summary>
    public string Property => property;

    /// <summary>The names it takes, the carried font's first.</summary>
    public async Task<IReadOnlyList<string>> ChoicesAsync() => [.. Offered, .. await InstalledAsync()];

    /// <summary>The names it offers of its own: the carried font's, then its own choices (the system's UI font).</summary>
    public IReadOnlyList<string> Offered => [fonts.Carried, .. fonts.Own().Select(own => own.Name)];

    /// <summary>The installed families it takes, by name in order.</summary>
    public Task<IReadOnlyList<string>> InstalledAsync() => fonts.InstalledAsync();

    public override Control Editor(AppSettings now, Action<Func<AppSettings, AppSettings>> change)
    {
        string? chosen = Trimmed(get(now));
        FormDropDown box = new() { Classes = { StyleClasses.Faces }, MaxDropDownHeight = 360 };
        ReusedRows.Use(box, () =>
        {
            TextBlock shown = new() { VerticalAlignment = VerticalAlignment.Center };
            return shown.Showing<Choice>(choice =>
            {
                shown.Text = choice.Shown;
                shown.FontFamily = choice.Face;
            });
        });
        bool filling = false;
        Fill(null);
        box.SelectionChanged += (_, _) =>
        {
            if (!filling && box.SelectedItem is Choice choice)
            {
                chosen = choice.Name;
                change(s => set(s, choice.Name));
            }
        };
        // Settings builds editors for other pages too. Only a displayed editor waits on the shared scan.
        CancellationTokenSource? loading = null;
        bool filled = false;
        box.AttachedToVisualTree += (_, _) =>
        {
            if (!filled) IdeErrors.Observe(FillAsync());
        };
        box.DetachedFromVisualTree += (_, _) => loading?.Cancel();
        return box;

        async Task FillAsync()
        {
            using CancellationTokenSource wait = new();
            loading = wait;
            try
            {
                IReadOnlyList<string> installed = await fonts.InstalledAsync(wait.Token);
                if (wait.IsCancellationRequested) return;
                Fill(installed);
                filled = true;
            }
            catch (OperationCanceledException) when (wait.IsCancellationRequested) { }
            finally
            {
                if (loading == wait) loading = null;
            }
        }

        // Before the installed fonts are found, the list holds the first choice, the fonts' own and the one in force.
        void Fill(IReadOnlyList<string>? installed)
        {
            List<Choice> choices = [none is null ? new(null, fonts.Carried, fonts.Face) : new(null, none, FontFamily.Default)];
            if (none is not null)
            {
                choices.Add(new(fonts.Carried, fonts.Carried, fonts.Face));
            }
            choices.AddRange(fonts.Own().Select(own => new Choice(own.Name, own.Shown, own.Face)));
            choices.AddRange((installed ?? []).Select(name => new Choice(name, name, new FontFamily(name))));
            int at = choices.FindIndex(c => string.Equals(c.Name, chosen, StringComparison.OrdinalIgnoreCase));
            if (at < 0 && none is null && string.Equals(chosen, fonts.Carried, StringComparison.OrdinalIgnoreCase))
            {
                at = 0;
            }
            if (at < 0 && chosen is not null)
            {
                string shown = installed is null ? chosen : $"{chosen} ({fonts.Unusable(chosen)})";
                choices.Insert(1, new(chosen, shown, fonts.Named(chosen) ?? FontFamily.Default));
                at = 1;
            }
            filling = true;
            box.ItemsSource = choices;
            box.SelectedIndex = Math.Max(0, at);
            filling = false;
        }
    }

    public override AppSettings Clamp(AppSettings settings) => set(settings, Trimmed(get(settings)));

    public override AppSettings Other(AppSettings settings) => set(settings, get(settings) is null ? fonts.Carried : null);

    public override string? Refused(AppSettings was, AppSettings now) =>
        Trimmed(get(now)) is { } name && !string.Equals(name, Trimmed(get(was)), StringComparison.OrdinalIgnoreCase) && fonts.WhyNot(name) is { } why
            ? $"{Row!.Label} {name} ({SettingsDialog.PlaceOfPage(Row.Page)}) {why}"
            : null;

    private static string? Trimmed(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();

    /// <summary>A row of the list: the name it sets (null for the first), the words shown, and the face they are shown in.</summary>
    private sealed record Choice(string? Name, string Shown, FontFamily Face)
    {
        public override string ToString() => Shown;
    }
}

/// <summary>What a font setting offers and takes: the font Passenger carries, by its name and face, any choices of its
/// own after it, the installed families it takes, and why it refuses a name.</summary>
public abstract class FontChoices
{
    /// <summary>Code's: the carried JetBrains Mono or an installed monospaced family (<see cref="CodeFonts"/>).</summary>
    public static readonly FontChoices Code = new CodeChoices();

    /// <summary>The window's: the carried Inter, the system's own UI font or any installed family (<see cref="WindowFonts"/>).</summary>
    public static readonly FontChoices Window = new WindowChoices();

    /// <summary>The carried font's name.</summary>
    public abstract string Carried { get; }

    /// <summary>The carried font.</summary>
    public abstract FontFamily Face { get; }

    /// <summary>The choices after the carried font and before the installed families: each the name it sets, the words
    /// shown and its face.</summary>
    public virtual IReadOnlyList<(string Name, string Shown, FontFamily Face)> Own() => [];

    /// <summary>The installed families it takes, by name in order.</summary>
    public abstract Task<IReadOnlyList<string>> InstalledAsync(CancellationToken cancel = default);

    /// <summary>The family a name gives, or null for one it refuses.</summary>
    public abstract FontFamily? Named(string name);

    /// <summary>Why a name gives no font, as words after it; null where it gives one.</summary>
    public abstract string? WhyNot(string name);

    /// <summary>A name it refuses, as the list says so after it: "not installed".</summary>
    public abstract string Unusable(string name);

    private sealed class CodeChoices : FontChoices
    {
        public override string Carried => CodeFonts.Carried;

        public override FontFamily Face => CodeEditor.CodeFont;

        public override Task<IReadOnlyList<string>> InstalledAsync(CancellationToken cancel = default) => CodeFonts.InstalledAsync(cancel);

        public override FontFamily? Named(string name) => CodeFonts.Named(name);

        public override string? WhyNot(string name) => CodeFonts.WhyNot(name)?.Shown;

        public override string Unusable(string name) => !CodeFonts.IsInstalled(name) ? "not installed"
            : CodeFonts.IsReadable(name.Trim()) ? "not monospaced" : "unreadable";
    }

    private sealed class WindowChoices : FontChoices
    {
        public override string Carried => WindowFontNames.Carried;

        public override FontFamily Face => WindowFonts.Carried;

        public override IReadOnlyList<(string Name, string Shown, FontFamily Face)> Own() =>
            [(WindowFontNames.SystemUi, WindowFonts.SystemShown(), WindowFonts.Named(WindowFontNames.SystemUi) ?? FontFamily.Default)];

        public override Task<IReadOnlyList<string>> InstalledAsync(CancellationToken cancel = default) => WindowFonts.InstalledAsync(cancel);

        public override FontFamily? Named(string name) => WindowFonts.Named(name);

        public override string? WhyNot(string name) => WindowFonts.WhyNot(name);

        public override string Unusable(string name) => WindowFonts.Choice(name) is { Kind: WindowFontKind.Installed } ? "unreadable" : "not installed";
    }
}
