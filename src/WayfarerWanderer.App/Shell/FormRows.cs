// From Passenger 8a1df7e4 src/Passenger.App/FormRows.cs, MIT (notices/Passenger/LICENSE).
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;

namespace WayfarerWanderer.App.Shell;

/// <summary>A form's rows of a label and what it names (Run Configurations, Clone, a breakpoint, a refactoring), written
/// one way: the labels in one column at the rows' left, as wide as the form's longest and wrapping past
/// <see cref="LabelWidth"/>, each with no colon, and each field filling the rest, named by its label for a screen reader,
/// its notes under it; a label beside a tall field (a list, a table, several lines) stands at its top. The form is the
/// control <see cref="Scope"/> marks, whose rows share the column.</summary>
public static class FormRows
{
    /// <summary>The widest a label grows before it wraps, a form's and a Settings row's alike.</summary>
    public const double LabelWidth = 220;

    /// <summary>The room between a form's rows, a fold's rows too.</summary>
    public const double Between = Gaps.Wide;

    /// <summary>The labels' column, shared by every row in the form.</summary>
    private const string Labels = "FormLabels";

    /// <summary>Marks a control as a form, whose rows' labels share one column.</summary>
    public static void Scope(Control form) => Grid.SetIsSharedSizeScope(form, true);

    public static Grid Of(string? label, Control field, bool top = false) => Of(label, field, [], out _, top);

    /// <summary>A row with notes under its field (<see cref="Note"/>), each a little below what is above it.</summary>
    public static Grid Of(string? label, Control field, IReadOnlyList<TextBlock> notes, bool top = false) => Of(label, field, notes, out _, top);

    /// <summary>A row, and its label (left out of a row with none), which a form may mark.</summary>
    public static Grid Of(string? label, Control field, out TextBlock name, bool top = false) => Of(label, field, [], out name, top);

    private static Grid Of(string? label, Control field, IReadOnlyList<TextBlock> notes, out TextBlock name, bool top)
    {
        name = new TextBlock
        {
            Text = label ?? string.Empty,
            MaxWidth = LabelWidth,
            Margin = new Thickness(0, top ? Gaps.Tight : 0, Gaps.Wide, 0),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Center,
        };
        Grid row = new() { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = Labels }, new ColumnDefinition(GridLength.Star) } };
        // The field's row takes what height the row is given past its notes, so a list a page fills with fills it.
        row.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        if (!string.IsNullOrEmpty(label))
        {
            row.Children.Add(name);
            Label(field, name);
        }
        Grid.SetColumn(field, 1);
        row.Children.Add(field);
        foreach (TextBlock note in notes)
        {
            row.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            note.Margin = new Thickness(0, Gaps.Tight, 0, 0);
            Grid.SetColumn(note, 1);
            Grid.SetRow(note, row.RowDefinitions.Count - 1);
            row.Children.Add(note);
        }
        return row;
    }

    /// <summary>Has a row's label name its field to a screen reader, and each part of a field of several that takes a value
    /// (a check box before the number it turns on, a drop-down beside its button), but one labelled or named already.</summary>
    public static void Label(Control field, TextBlock name)
    {
        Control whole = field is BrowseRow browse ? browse.Field : field;
        foreach (Control part in field.GetLogicalDescendants().OfType<Control>().Where(TakesValue).Prepend(whole))
        {
            if (AutomationProperties.GetLabeledBy(part) is null && (part == whole || AutomationProperties.GetName(part) is null or ""))
            {
                AutomationProperties.SetLabeledBy(part, name);
            }
        }
    }

    /// <summary>Whether a control takes a value it has no words of its own to say what of: a field, a drop-down, a bare box.</summary>
    public static bool TakesValue(Control control) => control is TextBox or NumericUpDown or ComboBox or CheckBox { Content: null };

    /// <summary>A row of words to read where a form has a field (the source a comparison reads), whole, wrapping to the room,
    /// there to select and copy; a <paramref name="look"/> (a style class) gives them a look of their own.</summary>
    public static Grid Read(string label, string words, string? look = null)
    {
        SelectableWords value = new(breaksAtParts: true) { Text = words, TextWrapping = TextWrapping.Wrap };
        if (look is not null)
        {
            value.Classes.Add(look);
        }
        Grid row = Of(label, value, out TextBlock name);
        name.VerticalAlignment = VerticalAlignment.Top;
        return row;
    }

    /// <summary>A question's rows of what it is about (the servers a sign-in goes to): <see cref="Read"/> rows whose labels
    /// share their column, close together, as they are read as one.</summary>
    public static StackPanel Asked(params IEnumerable<AskedRow> rows)
    {
        StackPanel form = new() { Spacing = Gaps.Tight };
        Scope(form);
        foreach (AskedRow row in rows)
        {
            form.Children.Add(Read(row.Label, row.Words, row.Look));
        }
        return form;
    }

    /// <summary>What <see cref="Asked"/>'s rows say, each its label and its words, for a screen reader to read with the question.</summary>
    public static IEnumerable<string> Said(Panel form) =>
        form.Children.OfType<Grid>().Select(row => string.Join(": ", row.Children.OfType<TextBlock>().Select(words => words.Text))).Where(words => words.Length > 0);

    /// <summary>A field's note, under it in its row: muted, at the caption's size, wrapping, or for a path
    /// (<paramref name="path"/>) on one line, cut short by its folders.</summary>
    public static TextBlock Note(string? words = null, bool path = false) => new()
    {
        Classes = { StyleClasses.Muted, StyleClasses.Caption },
        Text = words,
        TextWrapping = path ? TextWrapping.NoWrap : TextWrapping.Wrap,
        TextTrimming = path ? PathTrimming.LastNames : TextTrimming.None,
    };
}

/// <summary>A row of what a question is about: its label, its words and the look they take.</summary>
public sealed record AskedRow(string Label, string Words, string? Look = null);
