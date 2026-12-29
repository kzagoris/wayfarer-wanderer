// From Passenger 32c967849 src/Passenger.App/Database/SchemaCompareDialog.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words.
using Avalonia.Controls;
using Passenger.Core;
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>Asks which schema to make as the chosen one is: a connection of the same database kind, its database and its
/// schema (MySQL's schema is its database; SQLite's file is its one schema).</summary>
public sealed class SchemaCompareDialog : IdeWindow
{
    /// <summary>The schema chosen to be made as the source is.</summary>
    public sealed record Answer(DatabaseSource Target, string Database, string Schema);

    private readonly FormDropDown target = new() { Name = "CompareTarget" };
    private readonly TextBox database = new() { Name = "CompareDatabase" };
    private readonly TextBox schema = new() { Name = "CompareSchema" };

    public SchemaCompareDialog(DatabaseSource source, string sourceDatabase, string sourceSchema, IReadOnlyList<DatabaseSource> targets)
    {
        Title = "Compare Schemas";
        DialogWidths.Fix(this, DialogWidths.Form);
        target.ItemsSource = DropDown.Choices(targets.Select(t => t.Choice));
        StackPanel fields = new() { Spacing = FormRows.Between };
        FormRows.Scope(fields);
        string from = sourceSchema.Length > 0 && sourceSchema != sourceDatabase ? $"{ContainerSecrets.InSaid(sourceDatabase)} · {sourceSchema}"
            : ContainerSecrets.InSaid(sourceDatabase);
        fields.Children.Add(FormRows.Read("Source", $"{from} of {source.Named}"));
        fields.Children.Add(FormRows.Of("Target", target));
        Grid databaseRow = FormRows.Of("Database", database);
        databaseRow.IsVisible = !source.Engine.IsFile;
        fields.Children.Add(databaseRow);
        Grid schemaRow = FormRows.Of("Schema", schema);
        schemaRow.IsVisible = source.Engine is { NamesSchemas: true, SchemaIsDatabase: false };
        fields.Children.Add(schemaRow);
        target.SelectionChanged += (_, _) =>
        {
            if (target.SelectedIndex >= 0)
            {
                database.Text = targets[target.SelectedIndex].Database;
            }
        };
        schema.Text = sourceSchema;
        target.SelectedIndex = targets.Count > 1 && targets[0].Id == source.Id ? 1 : 0;
        Button compare = DialogFooter.Default("Compare");
        compare.Name = "CompareSchemas";
        compare.Click += (_, _) =>
        {
            if (target.SelectedIndex >= 0 && database.Text?.Trim() is { Length: > 0 } named)
            {
                string chosenSchema = source.Engine.SchemaIsDatabase ? named : !source.Engine.NamesSchemas ? string.Empty : schema.Text?.Trim() ?? string.Empty;
                Close(new Answer(targets[target.SelectedIndex], named, chosenSchema));
            }
        };
        Content = DialogFooter.Page(new StackPanel
        {
            [DialogFooter.InsetProperty] = true,
            Spacing = FormRows.Between,
            Children =
            {
                fields,
                MutedText.Wrapped("The differences are written as a script into the target's console, which runs nothing until you run it."),
            },
        }, DialogFooter.OkCancel(compare, () => Close(null)));
        Opened += (_, _) => compare.Focus();
    }
}
