// From Passenger 32c967849 src/Passenger.App/Database/DatabaseExportDialog.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words.
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>Export Data: what rows it writes, then the format (CSV with its separator and header row, JSON, or SQL inserts
/// into a table named here, in the connection's SQL), how each format holds what the rows hold, and the file. Export closes
/// with the choice made (<see cref="ExportChoice"/>).</summary>
public sealed class DatabaseExportDialog : IdeWindow
{
    /// <summary>The formats offered, in <see cref="ExportFormat"/>'s order.</summary>
    public static readonly string[] Formats = ["CSV", "JSON", "SQL inserts"];

    /// <summary>A CSV's separators offered, with the character each is.</summary>
    public static readonly (string Title, char Separator)[] Separators =
        [("Comma", ','), ("Semicolon", ';'), ("Tab", '\t'), ("Vertical bar", '|')];

    private readonly FormDropDown format = new() { Name = "ExportFormat", ItemsSource = DropDown.Choices(Formats), SelectedIndex = 0 };
    private readonly FormDropDown separator = new() { Name = "ExportSeparator", ItemsSource = DropDown.Choices(Separators.Select(s => s.Title)), SelectedIndex = 0 };
    private readonly CheckBox header = new() { Name = "ExportHeader", Content = "First row names the columns", IsChecked = true };
    private readonly TextBox table = new() { Name = "ExportTable" };
    private readonly TextBox file = new() { Name = "ExportFile" };
    private readonly TextBlock holds = FormRows.Note();
    private readonly TextBlock replaces = FormRows.Note();
    private readonly Button export = DialogFooter.Default("Export");
    private readonly TextBlock problem = new WrappingWords { Name = "ExportProblem", VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid separatorRow;
    private readonly Grid headerRow;
    private readonly Grid tableRow;
    private readonly DatabaseKind kind;
    private readonly string folder;
    private int looking;

    /// <summary>Whether the file the dialog opened on has yet to be looked at.</summary>
    private bool opening;

    /// <param name="stem">The file's name before its extension, as first offered.</param>
    /// <param name="last">The choice the last export made, whose format, separator, header and folder it offers again.</param>
    public DatabaseExportDialog(ExportSource source, string folder, string stem, ExportChoice? last)
    {
        kind = source.Connection.Kind;
        this.folder = folder;
        Title = "Export Data";
        DialogWidths.Fix(this, DialogWidths.Form);
        FormRows.Scope(this);
        problem.Classes.Add(StyleClasses.Error);
        table.Text = source.Into.Table;
        separatorRow = FormRows.Of("Separator", separator);
        headerRow = FormRows.Of(null, header);
        tableRow = FormRows.Of("Into table", table);
        if (last is not null)
        {
            format.SelectedIndex = (int)last.Format;
            separator.SelectedIndex = Math.Max(0, Array.FindIndex(Separators, s => s.Separator == last.Separator));
            header.IsChecked = last.Header;
        }
        // Offered where the last export went, as a person exporting again most often wants.
        file.Text = Shown(Path.Combine(last is null ? folder : Path.GetDirectoryName(last.Path) ?? folder, FileNames.Safe(stem) + Extension));
        format.SelectionChanged += (_, _) => Follow(changed: true);
        TypedText.Hear(file, () => IdeErrors.Observe(LookAsync()));
        export.Name = "ExportConfirm";
        export.Click += (_, _) => Export();
        StackPanel fields = new()
        {
            Spacing = FormRows.Between,
            Children =
            {
                FormRows.Of("Format", format, [holds]),
                separatorRow,
                headerRow,
                tableRow,
                FormRows.Of("File", BrowseRow.Of(file, BrowseAsync), [replaces]),
            },
        };
        TextBlock what = MutedText.Wrapped(source.Said);
        Content = DialogFooter.Headed("Export Data", what, fields, DialogFooter.OkCancel(export, () => Close(null), problem));
        opening = true;
        Opened += (_, _) => export.Focus();
        Follow(changed: false);
        IdeErrors.Observe(LookAsync());
    }

    /// <summary>What the file field says of the file it names: that the export replaces it, where it is there now.</summary>
    public string Replaces => replaces.Text ?? string.Empty;

    /// <summary>Whether the file named is there now, looked at off the window's thread: where it is, the field says the
    /// export replaces it, on a line kept for it so nothing under it moves as a path is typed, and, as the dialog opens,
    /// takes the keys, so Enter exports over nothing unseen.</summary>
    private async Task LookAsync()
    {
        int mine = ++looking;
        string typed = file.Text?.Trim() ?? string.Empty;
        string? there = null;
        try
        {
            string full = typed.Length == 0 ? string.Empty : Path.GetFullPath(typed, folder);
            there = full.Length > 0 && await BackgroundWork.Run(() => FileLinks.LeadsToFile(full)) ? full : null;
        }
        catch (ArgumentException)
        {
            // A path the system can't read names no file there now.
        }
        if (mine != looking)
        {
            return;
        }
        replaces.SetValue(TextBlock.TextProperty, there is null ? null : $"Replaces the {Path.GetFileName(there)} there now");
        if (opening && there is not null)
        {
            file.Focus();
        }
        opening = false;
    }

    /// <summary>The format chosen.</summary>
    public ExportFormat Format => (ExportFormat)Math.Max(0, format.SelectedIndex);

    /// <summary>What the dialog says the format chosen makes of the rows' values.</summary>
    public string Holds => holds.Text ?? string.Empty;

    /// <summary>Why it cannot export as it stands; empty when it can.</summary>
    public string Problem => problem.Text ?? string.Empty;

    /// <summary>A file as the field shows it: from the open folder where it is under it, else whole.</summary>
    private string Shown(string path) => PathNames.Relative(path, folder) ?? path;

    private string Extension => Format switch
    {
        ExportFormat.Csv => ".csv",
        ExportFormat.Json => ".json",
        _ => ".sql",
    };

    /// <summary>The rows shown for the format chosen and what it makes of the values; the file's extension the format's,
    /// where it was one of the formats'.</summary>
    private void Follow(bool changed)
    {
        bool csv = Format == ExportFormat.Csv;
        separatorRow.IsVisible = csv;
        headerRow.IsVisible = csv;
        tableRow.IsVisible = Format == ExportFormat.Inserts;
        holds.SetValue(TextBlock.TextProperty, Format switch
        {
            ExportFormat.Csv => "UTF-8, a row a line as RFC 4180 has it, a field holding the separator, a quote or a line break quoted. NULL is an empty field and empty text \"\"; binary is Base64; dates and times are ISO 8601 (2024-05-01 13:45:00).",
            ExportFormat.Json => "UTF-8, an array of one object a row. NULL is null; numbers, true and false are JSON's own; a JSON column's value is itself; binary is Base64 text; dates and times are ISO 8601 text (2024-05-01T13:45:00).",
            _ => $"An INSERT a row in {kind.Engine.Title}'s SQL, which its console runs. NULL stays NULL; text is quoted as it reads it; binary is its byte literal; dates and times are text it reads (2024-05-01 13:45:00).",
        });
        if (changed && file.Text is { Length: > 0 } typed && Path.GetExtension(typed).ToLowerInvariant() is ".csv" or ".json" or ".sql")
        {
            file.Text = Path.ChangeExtension(typed, Extension);
        }
    }

    /// <summary>Export: the dialog closed with the choice made; null once closed, else why not, said in it.</summary>
    public string? Export()
    {
        string path = file.Text?.Trim() ?? string.Empty;
        string? why = path.Length == 0 ? Refusals.NoExportFile
            : Format == ExportFormat.Inserts && string.IsNullOrWhiteSpace(table.Text) ? Refusals.NoInsertTableNamed : null;
        if (why is not null)
        {
            problem.SetValue(TextBlock.TextProperty, why);
            return why;
        }
        Close(new ExportChoice(Format, Separators[Math.Max(0, separator.SelectedIndex)].Separator, header.IsChecked == true, (table.Text ?? string.Empty).Trim(),
            Path.GetFullPath(path, folder)));
        return null;
    }

    private async Task BrowseAsync()
    {
        if (await Pickers.SaveAsync(this, "Export Data", Path.GetFileName(file.Text ?? string.Empty), Extension.TrimStart('.'),
            Pickers.Type(Formats[(int)Format], ["*" + Extension]), Path.GetDirectoryName(Path.GetFullPath(file.Text ?? string.Empty, folder)) ?? folder) is { } path)
        {
            file.Text = Shown(PathNames.Canonical(path));
        }
    }
}
