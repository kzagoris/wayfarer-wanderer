// From Passenger 32c967849 src/Passenger.App/Database/DatabaseImportDialog.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words.
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell.Tables;
using Passenger.Core;
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>Import Data: a CSV's or JSON file's rows into a new table or one of the database's, the file read again as its
/// format, separator or header row changes. Its columns go into the table's of their names, or each into one chosen (a new
/// table's named and typed as its first rows propose), its first rows shown as read, and how its text becomes values said.
/// Import closes with the choice made (<see cref="ImportChoice"/>).</summary>
public sealed class DatabaseImportDialog : IdeWindow
{
    /// <summary>How many of the file's rows it reads to show them and propose a new table's types.</summary>
    public const int Previewed = 100;

    /// <summary>How many of the rows that don't fit the question about them names.</summary>
    private const int NamedUnfit = 5;

    private readonly DatabaseKind kind;
    private readonly string folder;
    private readonly string schema;
    private readonly IReadOnlyList<DatabaseTable> tables;
    private readonly Func<DatabaseTable, CancellationToken, Task<DatabaseSchema>> columnsOf;
    private readonly Func<string, System.Text.Encoding?>? encodingOf;
    private readonly TextBox file = new() { Name = "ImportFile" };
    private readonly FormDropDown format = new() { Name = "ImportFormat", ItemsSource = DropDown.Choices(["CSV", "JSON"]), SelectedIndex = 0 };
    private readonly FormDropDown separator = new()
    {
        Name = "ImportSeparator", ItemsSource = DropDown.Choices(DatabaseExportDialog.Separators.Select(s => s.Title)), SelectedIndex = 0,
    };
    private readonly CheckBox header = new() { Name = "ImportHeader", Content = "First row names the columns", IsChecked = true };
    private readonly FormDropDown into = new() { Name = "ImportInto" };
    private readonly TextBox name = new() { Name = "ImportTableName" };
    private readonly ImportColumnsTable columns = new() { Name = "ImportColumns" };
    private readonly CellGrid preview = new() { Name = "ImportPreview", Height = 6 * ListRow.Height, [Avalonia.Automation.AutomationProperties.NameProperty] = "First rows" };
    private readonly TextBlock holds = FormRows.Note();
    private readonly TextBlock problem = new WrappingWords { Name = "ImportProblem", VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid separatorRow;
    private readonly Grid headerRow;
    private readonly Grid nameRow;
    private readonly CancellationTokenSource closing = new();
    private CancellationTokenSource? reading;
    private ImportPreview? read;
    private DatabaseSchema? target;

    /// <summary>The read of the table chosen last, whose answer alone is taken: an earlier choice's read is cancelled.</summary>
    private CancellationTokenSource? targeting;
    private bool following;
    private bool fileReading;
    private bool tableReading;
    private bool checking;
    private string? lastNamed;

    /// <param name="schema">The schema a new table is made in (empty for none).</param>
    /// <param name="tables">The tables of the database a file's rows may go into.</param>
    /// <param name="chosen">The table offered first, null for a new one.</param>
    /// <param name="columnsOf">Reads a table's columns.</param>
    /// <param name="encodingOf">The encoding a file is open in, by its path; null for one that isn't.</param>
    public DatabaseImportDialog(DatabaseKind kind, string folder, string schema, IReadOnlyList<DatabaseTable> tables, DatabaseTable? chosen,
        Func<DatabaseTable, CancellationToken, Task<DatabaseSchema>> columnsOf, Func<string, System.Text.Encoding?>? encodingOf = null)
    {
        this.encodingOf = encodingOf;
        this.kind = kind;
        this.folder = folder;
        this.schema = schema;
        this.tables = tables;
        this.columnsOf = columnsOf;
        Title = "Import Data";
        DialogWidths.Fix(this, DialogWidths.Wide);
        FormRows.Scope(this);
        problem.Classes.Add(StyleClasses.Error);
        into.ItemsSource = (object[])[.. DropDown.Choices(["A new table"]), .. tables.Select(t => t.ToString())];
        into.SelectedIndex = chosen is null ? 0 : Math.Max(0, tables.ToList().IndexOf(chosen) + 1);
        separatorRow = FormRows.Of("Separator", separator);
        headerRow = FormRows.Of(null, header);
        nameRow = FormRows.Of("Table name", name);
        holds.SetValue(TextBlock.TextProperty, "An empty field of a CSV is NULL and \"\" empty text; JSON's null is NULL. A binary column takes Base64 or 0x-hex; dates and times are read as ISO 8601 (2024-05-01 13:45:00). The rows are written in one transaction: the first the database refuses stops the import, and nothing is written.");
        Button import = DialogFooter.Default("Import");
        import.Name = "ImportConfirm";
        import.Click += (_, _) => IdeErrors.Observe(ImportAsync());
        // Leaving the field reads a path typed since the last read, never the same file again under a click on Import.
        file.LostFocus += (_, _) =>
        {
            if (File.Trim() is { Length: > 0 } typed && !PathNames.Same(Path.GetFullPath(typed, folder), lastNamed ?? string.Empty))
            {
                Reread(fromName: false);
            }
        };
        file.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                Reread(fromName: false);
                e.Handled = true;
            }
        };
        format.SelectionChanged += (_, _) => Reread(fromName: false);
        separator.SelectionChanged += (_, _) => Reread(fromName: false);
        header.IsCheckedChanged += (_, _) => Reread(fromName: false);
        into.SelectionChanged += (_, _) => IdeErrors.Observe(TargetAsync());
        columns.Changed += (_, _) => MarkUnfit();
        Closed += (_, _) => closing.Cancel();
        StackPanel fields = new()
        {
            Spacing = FormRows.Between,
            Children =
            {
                FormRows.Of("File", BrowseRow.Of(file, BrowseAsync)),
                FormRows.Of("Format", format),
                separatorRow,
                headerRow,
                FormRows.Of("Into", into),
                nameRow,
                FormRows.Of("Columns", columns, top: true),
                FormRows.Of("First rows", new Border { Classes = { StyleClasses.Framed }, Child = preview }, [holds], top: true),
            },
        };
        TextBlock about = MutedText.Wrapped("Reads the rows of a CSV or JSON file into a new table or one of this database's, matching columns by name.");
        Content = DialogFooter.Headed("Import Data", about, fields, DialogFooter.OkCancel(import, () => Close(null), problem));
        columns.Say("Choose a file to read its columns");
        Follow();
        IdeErrors.Observe(TargetAsync());
    }

    /// <summary>The file's path as typed; set, the file is read again.</summary>
    public string File
    {
        get => file.Text ?? string.Empty;
        set
        {
            file.Text = value;
            Reread(fromName: true);
        }
    }

    /// <summary>Whether the file or the table chosen is being read, or the file's rows checked.</summary>
    public bool IsReading => fileReading || tableReading || checking;

    /// <summary>The file's first rows as read, null until they are.</summary>
    public ImportPreview? Preview => read;

    /// <summary>The columns as the table of them stands.</summary>
    public IReadOnlyList<ImportColumn> Columns => columns.Columns;

    /// <summary>Why it cannot import as it stands; empty when it can.</summary>
    public string Problem => problem.Text ?? string.Empty;

    private bool IsNew => into.SelectedIndex <= 0;

    private void Follow()
    {
        bool csv = format.SelectedIndex == 0;
        separatorRow.IsVisible = csv;
        headerRow.IsVisible = csv;
        nameRow.IsVisible = IsNew;
    }

    /// <summary>The file read again as it is named or read otherwise; a name given sets the format, the separator and the new
    /// table's name as the file's own say.</summary>
    private void Reread(bool fromName)
    {
        if (!following && File.Trim() is { Length: > 0 } path)
        {
            string full = Path.GetFullPath(path, folder);
            // A file named anew is read as its own name says, whether set or typed.
            bool named = fromName || !PathNames.Same(full, lastNamed ?? string.Empty);
            lastNamed = full;
            IdeErrors.Observe(ReadAsync(full, named));
        }
    }

    /// <summary>The separator a CSV's first line has most of, as its viewer reads it.</summary>
    private static char SeparatorOf(string path)
    {
        try
        {
            using StreamReader reader = new(Passenger.Text.FileText.OpenRead(path));
            char[] start = new char[4096];
            int length = reader.Read(start, 0, start.Length);
            return CsvTable.SeparatorFor(path, start.AsSpan(0, length));
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException)
        {
            return ',';
        }
    }

    private async Task ReadAsync(string full, bool fromName)
    {
        reading?.Cancel();
        CancellationTokenSource now = reading = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        fileReading = true;
        columns.Say("Reading the file…");
        try
        {
            if (fromName)
            {
                ImportFile named = ImportFile.Of(full, ',');
                char found = named.Json ? ',' : await BackgroundWork.Run(() => SeparatorOf(full), now.Token);
                following = true;
                format.SelectedIndex = named.Json ? 1 : 0;
                separator.SelectedIndex = Math.Max(0, Array.FindIndex(DatabaseExportDialog.Separators, s => s.Separator == found));
                if (string.IsNullOrWhiteSpace(name.Text))
                {
                    name.Text = Path.GetFileNameWithoutExtension(full);
                }
                following = false;
            }
            Follow();
            ImportFile chosen = new(full, format.SelectedIndex == 1, DatabaseExportDialog.Separators[Math.Max(0, separator.SelectedIndex)].Separator, header.IsChecked == true)
            {
                Encoding = encodingOf?.Invoke(full),
            };
            ImportPreview first = await BackgroundWork.Run(() => RowImport.PreviewAsync(chosen, Previewed, now.Token), now.Token);
            if (now != reading)
            {
                return;
            }
            read = first;
            Tell(null, wrong: true);
            preview.Table = new TextRows(first.Columns, first.Rows);
            Fill();
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or FormatException or NotSupportedException
            or OperationCanceledException)
        {
            following = false;
            if (now == reading && unread is not OperationCanceledException)
            {
                read = null;
                preview.Table = null;
                columns.Say(Why(unread));
            }
        }
        finally
        {
            if (now == reading)
            {
                fileReading = false;
            }
        }
    }

    /// <summary>The table chosen read for its columns, a new one needing none; a read an earlier choice began is let go of,
    /// its answer, however late it comes, never taken for the table chosen since.</summary>
    private async Task TargetAsync()
    {
        Follow();
        target = null;
        targeting?.Cancel();
        CancellationTokenSource now = targeting = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        tableReading = false;
        if (!IsNew && into.SelectedIndex - 1 < tables.Count)
        {
            DatabaseTable table = tables[into.SelectedIndex - 1];
            tableReading = true;
            try
            {
                DatabaseSchema columnsRead = await columnsOf(table, now.Token);
                if (now != targeting)
                {
                    return;
                }
                target = columnsRead;
            }
            catch (Exception unread) when (unread is System.Data.Common.DbException or IOException or InvalidOperationException or OperationCanceledException
                or TimeoutException or System.Net.Sockets.SocketException)
            {
                if (now != targeting)
                {
                    return;
                }
                Tell(DatabaseController.Failure(unread, null), wrong: true);
            }
            finally
            {
                if (now == targeting)
                {
                    tableReading = false;
                }
            }
        }
        Fill();
    }

    /// <summary>The columns' rows for the file read and the table chosen.</summary>
    private void Fill()
    {
        if (read is not { } first)
        {
            return;
        }
        if (IsNew)
        {
            columns.SetNew(first.Columns, [.. first.Samples.Select(values => ImportTypes.Proposed(values, kind))]);
        }
        else if (target is { } table)
        {
            string[] names = [.. table.Columns.Select(c => c.Name)];
            columns.SetExisting(first.Columns, names, ImportTypes.Mapped(first.Columns, names, header.IsChecked == true || format.SelectedIndex == 1));
        }
        MarkUnfit();
    }

    /// <summary>The file's columns as chosen, each going into a table's own with that column's type.</summary>
    private IReadOnlyList<ImportColumn> Chosen() => IsNew ? columns.Columns
        : [.. columns.Columns.Select(c => c with { Type = target?.Columns.FirstOrDefault(t => t.Name == c.Into)?.Type ?? string.Empty })];

    /// <summary>The first rows shown with each value that doesn't fit the column it goes into marked.</summary>
    private void MarkUnfit()
    {
        if (read is { } first)
        {
            IEnumerable<string> dropped = Chosen().Select((column, i) => (Column: column, Values: first.Samples[i]))
                .Where(c => c.Column.Into is not null && kind.Engine.DropsOffset(c.Column.Type) && c.Values.Any(ImportTypes.HasOffset))
                .Select(c => $"{ContainerSecrets.InSaid(c.Column.Into!)} ({c.Column.Type}) leaves out UTC offsets, keeping the clock time as written.");
            holds.SetValue(TextBlock.TextProperty, string.Join("\n", ["An empty field of a CSV is NULL and \"\" empty text; JSON's null is NULL. A binary column takes Base64 or 0x-hex; dates and times are read as ISO 8601 (2024-05-01 13:45:00). The rows are written in one transaction: the first the database refuses stops the import, and nothing is written.", .. dropped]));
            preview.Table = new TextRows(first.Columns, first.Rows) { WhyNot = RowImport.Fits(kind, Chosen()).ToDictionary(c => c.Place, c => (Func<string?, string?>)c.Fit.WhyNot) };
        }
    }

    /// <summary>Why it can't import as it stands; null where it can.</summary>
    private string? WhyNotImport() => File.Trim().Length == 0 ? Refusals.NoImportFile
        : read is null || !IsNew && target?.Table != tables[into.SelectedIndex - 1] ? Refusals.ImportNotRead
        : IsNew && string.IsNullOrWhiteSpace(name.Text) ? Refusals.NoNewTableNamed
        : columns.Columns.All(c => c.Into is null) ? Refusals.NoColumnImported : null;

    private ImportChoice Choice()
    {
        DatabaseTable table = IsNew ? new DatabaseTable(schema, name.Text!.Trim()) : tables[into.SelectedIndex - 1];
        string full = Path.GetFullPath(File.Trim(), folder);
        ImportFile chosen = new(full, format.SelectedIndex == 1, DatabaseExportDialog.Separators[Math.Max(0, separator.SelectedIndex)].Separator,
            header.IsChecked == true)
        {
            Encoding = encodingOf?.Invoke(full),
        };
        return new ImportChoice(chosen, table, IsNew, Chosen());
    }

    /// <summary>Import: the dialog closed with the choice made, once every row of the file is checked against it and the person
    /// said what is done with those that don't fit; why it can't is said in it, and it stays where they stop there.</summary>
    public async Task ImportAsync()
    {
        if (checking)
        {
            return;
        }
        ImportChoice choice;
        UnfitRows unfit;
        do
        {
            if (WhyNotImport() is { } why)
            {
                Tell(why, wrong: true);
                return;
            }
            choice = Choice();
            Tell("Checking the file's rows…", wrong: false);
            checking = true;
            try
            {
                unfit = await CheckedAsync(choice);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (RefusedException moved)
            {
                // The file as it is now, for the person to look over.
                await ReadAsync(choice.File.Path, fromName: false);
                Tell(moved.Why, wrong: true);
                return;
            }
            catch (Exception unread) when (unread is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or FormatException or NotSupportedException)
            {
                Tell(Why(unread), wrong: true);
                return;
            }
            finally
            {
                checking = false;
            }
            Tell(null, wrong: true);
        }
        // What was chosen otherwise meanwhile is checked again as it stands.
        while (WhyNotImport() is not null || !Choice().Writes(choice));
        if (await OrderedAsync(choice, unfit.Dates) is not { } ordered)
        {
            return;
        }
        choice = ordered;
        if (unfit.Count > 0)
        {
            string leave = DatabaseText.LeaveRowsOut(unfit.Count);
            string? answer = await new ChoiceDialog("Values That Don't Fit",
                DatabaseText.ImportUnfitAsked(unfit.Count, Path.GetFileName(choice.File.Path), kind.Engine.KeepsUnfitValues, kind.Engine.Title),
                [leave, DatabaseText.WriteAsTheyAre(unfit.Count)], null, detail: Named(unfit)).ShowDialog<string?>(this);
            if (answer is null)
            {
                return;
            }
            choice = choice with { Unfit = answer == leave ? UnfitRow.LeftOut : UnfitRow.Written };
        }
        Close(choice);
    }

    /// <summary>The choice with the order each column's days and months are written in: as its rows tell, and for those of which none does as the person says,
    /// asked once for the file, which is written in one; null where they say neither.</summary>
    private async Task<ImportChoice?> OrderedAsync(ImportChoice choice, IReadOnlyDictionary<int, DateOrder> dates)
    {
        bool? said = null;
        if (dates.Where(d => d.Value.IsAsked).OrderBy(d => d.Key).ToArray() is [(_, { TwoWays: { } day }), ..] asked)
        {
            string dayFirst = $"Day first ({Day(day, true)})";
            string monthFirst = $"Month first ({Day(day, false)})";
            string named = string.Join(", ", asked.Select(a => ContainerSecrets.InSaid(choice.Columns[a.Key].Name)));
            if (await new ChoiceDialog("Date Order",
                $"Column{(asked.Length == 1 ? string.Empty : "s")} {named} hold dates written with the year last, such as {ContainerSecrets.InSaid(day)}. Should they be read day first or month first?",
                [dayFirst, monthFirst], null).ShowDialog<string?>(this) is not { } answer)
            {
                return null;
            }
            said = answer == dayFirst;
        }
        return choice with
        {
            MixedDates = [.. dates.Where(d => d.Value.IsMixed).OrderBy(d => d.Key).Select(d => choice.Columns[d.Key].Name)],
            Columns = [.. choice.Columns.Select((c, i) => dates.TryGetValue(i, out DateOrder? order) ? c with { DayFirst = order.IsAsked ? said : order.DayFirst } : c)],
        };

        static string Day(string text, bool dayFirst) => Moments.Read(DateOnly.ParseExact(DatedText.YearBefore(text, dayFirst)![..10], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).Shown;
    }

    /// <summary>Why a file isn't read, in Wayfarer's own words where it has them.</summary>
    private static string Why(Exception unread) => unread is IWordedFailure worded ? worded.Why.English
        : unread is ISaidFailure said ? said.Why
        : ContainerSecrets.InSaid(unread.Message);

    private Task<UnfitRows> CheckedAsync(ImportChoice choice) =>
        BackgroundWork.Run(() => RowImport.CheckAsync(kind, choice.File, choice.Columns, NamedUnfit, closing.Token), closing.Token);

    /// <summary>The first rows that don't fit, each with why, said to be the first where there are more.</summary>
    private static IReadOnlyList<Control> Named(UnfitRows unfit)
    {
        StackPanel rows = FormRows.Asked(unfit.First.Select(row => new AskedRow($"Row {Numbers.Said(row.Row)}", row.Why)));
        return unfit.Count > unfit.First.Count ? [DialogFooter.Paragraph("The first of them:"), rows] : [rows];
    }

    /// <summary>Says something beside Import: what is <paramref name="wrong"/> as a problem, else muted; null for nothing.</summary>
    private void Tell(string? said, bool wrong)
    {
        problem.Classes.Set(StyleClasses.Error, wrong);
        problem.Classes.Set(StyleClasses.Muted, !wrong);
        problem.SetValue(TextBlock.TextProperty, said);
    }

    private async Task BrowseAsync()
    {
        if (await Pickers.FileAsync(this, "Import Data", folder,
            [Pickers.Type("CSV and JSON files", ["*.csv", "*.tsv", "*.txt", "*.json", "*.jsonl", "*.ndjson"])]) is { } path)
        {
            File = path;
        }
    }
}
