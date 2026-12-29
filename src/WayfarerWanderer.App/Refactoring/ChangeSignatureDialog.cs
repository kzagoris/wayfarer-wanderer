// From Passenger 7894717d5 src/Passenger.App/CSharp/ChangeSignatureDialog.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of Words, Java's visibility beside the name and return type, and no modifiers, kept defaults or GDScript.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Refactoring;

/// <summary>Change Signature: the method's name, visibility and return type, its parameters in a table of their type, name and default value, which Add, Remove, Move Up and Move Down
/// change, and the signature as it will read. A new parameter's default value is what every call passes for it.</summary>
internal sealed class ChangeSignatureDialog : RefactoringDialog
{
    private const string Columns = "*,*,*";

    /// <summary>The parameters' columns' titles, which name their cells for a screen reader too.</summary>
    private static readonly string[] Titles = ["Type", "Name", "Default value"];

    private readonly JavaRefactoringSubject subject;
    private readonly JavaRefactoringRequest at;
    private readonly StackPanel table = new();
    private readonly List<ParameterRow> rows = [];
    private readonly TextBlock preview = new() { Classes = { StyleClasses.Code }, TextWrapping = TextWrapping.Wrap };
    private ParameterRow? chosen;

    public ChangeSignatureDialog(JavaRefactoringSubject subject, JavaRefactoringRequest at, RefactoringWork work)
        : base("Change Signature", "Define the signature's changes",
            $"Change {subject.Text}, its overrides and every call of it. A new parameter's default value is what each call passes for it." + (subject.Note is { } note ? " " + note : string.Empty),
            work, DialogWidths.Wide)
    {
        this.subject = subject;
        this.at = at;
        bool method = !subject.IsConstructor;
        NameBox = Field(subject.Name);
        NameBox.IsEnabled = method;
        ReturnTypeBox = Field(method ? subject.ReturnType : string.Empty);
        ReturnTypeBox.IsEnabled = method;
        VisibilityBox = new FormDropDown { ItemsSource = DropDown.Choices(subject.Visibilities ?? []) };
        VisibilityBox.SelectedIndex = (subject.Visibilities ?? []).ToList().IndexOf(subject.Visibility ?? string.Empty);
        VisibilityBox.IsEnabled = subject.Visibilities is { Count: > 1 };
        VisibilityBox.SelectionChanged += (_, _) => Update();
        TypedText.Hear(NameBox, Update);
        TypedText.Hear(ReturnTypeBox, Update);

        AddButton = ToolButtons.Of(IconKeys.Add, "Add Parameter", Add);
        RemoveButton = ToolButtons.Of(IconKeys.Minimize, "Remove Parameter", Remove);
        UpButton = ToolButtons.Of(IconKeys.ArrowUp, "Move Up", () => Shift(-1));
        DownButton = ToolButtons.Of(IconKeys.ArrowDown, "Move Down", () => Shift(1));

        Border tableFrame = new()
        {
            Classes = { StyleClasses.Framed },
            ClipToBounds = true,
            Child = new DockPanel { Children = { ColumnTitles.Of(Columns, Titles), new ScrollViewer { Content = table, MaxHeight = 220, MinHeight = 120 } } },
        };
        Border previewFrame = new() { Classes = { StyleClasses.Framed }, Padding = new Thickness(Gaps.Wide, Gaps.Normal), Child = preview };
        previewFrame.Bind(Border.BackgroundProperty, previewFrame.GetResourceObservable(TokenKeys.Editor_Background));

        foreach (JavaParameter parameter in subject.Parameters ?? [])
        {
            rows.Add(MakeRow(parameter.From, parameter.Type, parameter.Name));
        }
        Options = new StackPanel
        {
            Spacing = FormRows.Between,
            Children =
            {
                Row("Name", NameBox),
                Row("Visibility", VisibilityBox),
                Row("Return type", ReturnTypeBox),
                Row("Parameters", new StackPanel
                {
                    Spacing = Gaps.Tight,
                    Children =
                    {
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = Gaps.Hair, HorizontalAlignment = HorizontalAlignment.Right, Children = { AddButton, RemoveButton, UpButton, DownButton } },
                        tableFrame,
                    },
                }, top: true),
                Row("Signature preview", previewFrame, top: true),
            },
        };
        Lay();
        Choose(rows.FirstOrDefault());
        FirstKeys = method ? NameBox : (Control?)rows.FirstOrDefault()?.TypeBox ?? AddButton;
    }

    public TextBox NameBox { get; }

    public TextBox ReturnTypeBox { get; }

    public ComboBox VisibilityBox { get; }

    public Button AddButton { get; }

    public Button RemoveButton { get; }

    public Button UpButton { get; }

    public Button DownButton { get; }

    /// <summary>The table's rows, in order.</summary>
    public IReadOnlyList<ParameterRow> Parameters => rows;

    /// <summary>The row the buttons act on.</summary>
    public ParameterRow? Chosen => chosen;

    /// <summary>The signature as it will read.</summary>
    public string Signature => preview.Text ?? string.Empty;

    private string Visibility => subject.Visibilities is { } all && VisibilityBox.SelectedIndex is >= 0 and int at && at < all.Count ? all[at] : subject.Visibility ?? string.Empty;

    /// <summary>Makes a row the one the buttons act on, as a click or the keys in one of its cells do.</summary>
    public void Choose(ParameterRow? row)
    {
        chosen = row;
        foreach (ParameterRow each in rows)
        {
            each.View.Classes.Set(StyleClasses.Chosen, each == row);
        }
        Update();
    }

    protected override string? Check()
    {
        if (!subject.IsConstructor)
        {
            if (WhyNotName(Written(NameBox), "the method's name") is { } name)
            {
                return name;
            }
            if (Written(ReturnTypeBox).Length == 0)
            {
                return "Type what the method returns, void for nothing";
            }
        }
        HashSet<string> names = new(StringComparer.Ordinal);
        for (int i = 0; i < rows.Count; i++)
        {
            string type = Written(rows[i].TypeBox), name = Written(rows[i].NameBox);
            if (type.Length == 0)
            {
                return "Type the type of each parameter";
            }
            if (type == "void")
            {
                return "A parameter is not void";
            }
            if (WhyNotName(name, "the name of each parameter") is { } wrong)
            {
                return wrong;
            }
            if (!names.Add(name))
            {
                return $"Two parameters are called {name}";
            }
            if (type.EndsWith("...", StringComparison.Ordinal) && i < rows.Count - 1)
            {
                return $"{name} takes any number of values, so it goes last";
            }
            if (rows[i].From < 0 && Written(rows[i].DefaultBox).Length == 0)
            {
                return $"Type the default value of {name}: every call passes it";
            }
        }
        return null;
    }

    protected override JavaRefactoringRequest Asked() => at with
    {
        Id = subject.Id,
        Name = subject.IsConstructor ? subject.Name : Written(NameBox),
        ReturnType = subject.IsConstructor ? null : Written(ReturnTypeBox),
        Visibility = Visibility,
        Parameters = [.. rows.Select(row => new JavaParameter(row.From, Written(row.TypeBox), Written(row.NameBox), row.From < 0 ? Written(row.DefaultBox) : null))],
    };

    /// <summary>A new parameter after the chosen one, its type to type first.</summary>
    private void Add()
    {
        int at = chosen is null ? rows.Count : rows.IndexOf(chosen) + 1;
        ParameterRow row = MakeRow(-1, string.Empty, string.Empty);
        rows.Insert(at, row);
        Lay();
        Choose(row);
        row.TypeBox.Focus();
    }

    private void Remove()
    {
        if (chosen is not { } row)
        {
            return;
        }
        int at = rows.IndexOf(row);
        rows.Remove(row);
        Lay();
        Choose(rows.Count == 0 ? null : rows[Math.Min(at, rows.Count - 1)]);
    }

    private void Shift(int by)
    {
        if (chosen is not { } row)
        {
            return;
        }
        int at = rows.IndexOf(row);
        int to = at + by;
        if (to < 0 || to >= rows.Count)
        {
            return;
        }
        rows.RemoveAt(at);
        rows.Insert(to, row);
        Lay();
        Choose(row);
    }

    private void Lay()
    {
        table.Children.Clear();
        foreach (ParameterRow row in rows)
        {
            table.Children.Add(row.View);
        }
    }

    private void Update()
    {
        int at = chosen is null ? -1 : rows.IndexOf(chosen);
        RemoveButton.IsEnabled = chosen is not null;
        UpButton.IsEnabled = at > 0;
        DownButton.IsEnabled = at >= 0 && at < rows.Count - 1;
        string head = string.Join(' ', new[] { Visibility == "package-private" ? string.Empty : Visibility, Written(ReturnTypeBox), Written(NameBox) }.Where(part => part.Length > 0));
        preview.Text = $"{head}({string.Join(", ", rows.Select(row => $"{Written(row.TypeBox)} {Written(row.NameBox)}".Trim()))})";
        Changed();
    }

    private ParameterRow MakeRow(int from, string type, string name)
    {
        TextBox typeBox = Cell(type);
        TextBox nameBox = Cell(name);
        TextBox defaultBox = Cell(string.Empty);
        defaultBox.PlaceholderText = from < 0 ? "What every call passes" : null;
        ToolButtons.Grey(defaultBox, from < 0 ? null : "The calls pass this parameter already");
        Grid cells = new() { ColumnDefinitions = new ColumnDefinitions(Columns) };
        Control[] parts = [typeBox, nameBox, defaultBox];
        for (int i = 0; i < parts.Length; i++)
        {
            // A cell is heard by its column's title, the words a person sees over it.
            AutomationProperties.SetName(parts[i], Titles[i]);
            Grid.SetColumn(parts[i], i);
            cells.Children.Add(parts[i]);
        }
        Border view = new();
        ChosenMark.Hold(view, cells);
        ParameterRow row = new(from, typeBox, nameBox, defaultBox, view);
        view.AddHandler(GotFocusEvent, (_, _) =>
        {
            if (chosen != row)
            {
                Choose(row);
            }
        }, handledEventsToo: true);
        view.AddHandler(PointerPressedEvent, (_, _) => Choose(row), handledEventsToo: true);
        foreach (TextBox box in new[] { typeBox, nameBox, defaultBox })
        {
            TypedText.Hear(box, Update);
        }
        return row;
    }

    private static TextBox Cell(string text) => new() { Classes = { StyleClasses.Cell }, Text = text };

    /// <summary>A parameter's row: the one it was in the old signature (-1 for a new one) and its cells.</summary>
    internal sealed class ParameterRow(int from, TextBox typeBox, TextBox nameBox, TextBox defaultBox, Border view)
    {
        public int From { get; } = from;

        public TextBox TypeBox { get; } = typeBox;

        public TextBox NameBox { get; } = nameBox;

        /// <summary>A new parameter's value at every call.</summary>
        public TextBox DefaultBox { get; } = defaultBox;

        public Border View { get; } = view;
    }
}
