// After Passenger bec405d57 src/Passenger.App/Run/RunStepsEditor.cs, MIT (notices/Passenger/LICENSE): English literals, and steps kept by what tells them
// apart rather than by name.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App;

/// <summary>The configurations another runs before its program, or after it, in their order: a table edited in place, each a row with its place moved up or down and
/// a × taking it out, and Add Configuration after it, whose menu lists the folder's configurations, those that cannot be one greyed with why.</summary>
internal sealed class RunStepsEditor : StackPanel
{
    private readonly StepTable table;
    private readonly string nothing;

    /// <param name="called">What the list is called to a screen reader.</param>
    /// <param name="nothing">What stands in place of rows while it has none.</param>
    /// <param name="offered">The configurations that may be added, each with why it cannot be, or null.</param>
    public RunStepsEditor(string called, string nothing, Func<IReadOnlyList<(RunStepRef Step, string? WhyNot)>> offered)
    {
        this.nothing = nothing;
        Spacing = Gaps.Small;
        AutomationProperties.SetName(this, called);
        table = new StepTable();
        AddButton = new Button { Content = "Add Configuration", HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(AddButton, $"{called}: Add Configuration");
        AddButton.Click += (_, _) => Choose(offered());
        Children.Add(table);
        Children.Add(AddButton);
        table.Show([], nothing);
    }

    public Button AddButton { get; }

    /// <summary>Add Configuration's menu, while it is open.</summary>
    public ContextMenu? AddMenu { get; private set; }

    public IReadOnlyList<RunStepRef> Steps => table.Steps;

    /// <summary>The rows' Move Up, Move Down and ×.</summary>
    public IReadOnlyList<(Button Up, Button Down, Button Remove)> Rows => table.Rows;

    public void Set(IReadOnlyList<RunStepRef> steps) => table.Show(steps, nothing);

    private void Choose(IReadOnlyList<(RunStepRef Step, string? WhyNot)> offered)
    {
        ContextMenu menu = new();
        foreach ((RunStepRef step, string? whyNot) in offered)
        {
            // A name's underscore is no access key.
            MenuItem item = new() { Header = new TextBlock { Text = step.Name }, IsEnabled = whyNot is null };
            AutomationProperties.SetName(item, step.Name);
            if (whyNot is not null)
            {
                ToolTip.SetShowOnDisabled(item, true);
                ToolTip.SetTip(item, whyNot);
            }
            item.Click += (_, _) => table.Show([.. table.Steps, step], nothing);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "No other configurations", IsEnabled = false });
        menu.Closed += (_, _) => AddMenu = AddMenu == menu ? null : AddMenu;
        AddMenu = menu;
        menu.Open(AddButton);
    }

    private sealed class StepTable() : EditableTable("*,108", ["Configuration", string.Empty])
    {
        private readonly List<RunStepRef> steps = [];
        private readonly List<(Button Up, Button Down, Button Remove)> rows = [];

        public IReadOnlyList<RunStepRef> Steps => steps;

        public IReadOnlyList<(Button Up, Button Down, Button Remove)> Rows => rows;

        public void Show(IReadOnlyList<RunStepRef> shown, string nothing) => Setting(() =>
        {
            RunStepRef[] now = [.. shown];
            steps.Clear();
            rows.Clear();
            Table.Children.Clear();
            steps.AddRange(now);
            for (int i = 0; i < now.Length; i++) Add(i, nothing);
            SayInstead(now.Length == 0 ? nothing : null);
        });

        private void Add(int at, string nothing)
        {
            TextBlock name = new() { Text = steps[at].Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(Gaps.Normal, 0) };
            Button up = ToolButtons.Of(IconKeys.ArrowUp, "Start Earlier", () => Move(at, -1, nothing));
            Button down = ToolButtons.Of(IconKeys.ArrowDown, "Start Later", () => Move(at, 1, nothing));
            (up.Focusable, down.Focusable) = (true, true);
            up.IsEnabled = at > 0;
            down.IsEnabled = at < steps.Count - 1;
            Button remove = Remover("Take Out");
            remove.Click += (_, _) =>
            {
                Show([.. steps.Where((_, i) => i != at)], nothing);
                FocusRow(Math.Min(at, rows.Count - 1), row => row.Remove);
            };
            foreach (Button each in (Button[])[up, down, remove]) AutomationProperties.SetHelpText(each, steps[at].Name);
            rows.Add((up, down, remove));
            Table.Children.Add(Ruled(name, new StackPanel { Orientation = Orientation.Horizontal, Spacing = Gaps.Hair, Margin = new Thickness(Gaps.Tight, 0), Children = { up, down, remove } }));
        }

        /// <summary>A row changed places with the one beside it, the keys staying on it.</summary>
        private void Move(int at, int by, string nothing)
        {
            RunStepRef[] moved = [.. steps];
            (moved[at], moved[at + by]) = (moved[at + by], moved[at]);
            Show(moved, nothing);
            FocusRow(at + by, row => by < 0 && row.Up.IsEnabled || !row.Down.IsEnabled ? row.Up : row.Down);
        }

        private void FocusRow(int at, Func<(Button Up, Button Down, Button Remove), Button> which)
        {
            if (at >= 0 && at < rows.Count) which(rows[at]).Focus();
        }
    }
}

/// <summary>What a configuration runs before and after itself, as a dialog edits it: the two lists, and when those after run.</summary>
internal sealed class RunStepsFields
{
    private readonly RunStepsKept kept;

    public RunStepsFields(RunStepsKept kept, Func<IReadOnlyList<(RunStepRef Step, string? WhyNot)>> offered)
    {
        this.kept = kept;
        // What a step is called now, where it is still here.
        Dictionary<string, string> names = offered().DistinctBy(one => one.Step.Key).ToDictionary(one => one.Step.Key, one => one.Step.Name, StringComparer.Ordinal);
        IReadOnlyList<RunStepRef> Called(IReadOnlyList<RunStepRef> steps) => [.. steps.Select(step => names.TryGetValue(step.Key, out string? name) ? step with { Name = name } : step)];
        Before = new("Run before", "Nothing runs before it", offered);
        After = new("Run after", "Nothing runs after it", offered);
        Before.Set(Called(kept.Before));
        After.Set(Called(kept.After));
        Rows =
        [
            FormRows.Of("Run before", Before, top: true),
            FormRows.Of("Run after", After, [FormRows.Note("They run once the program ends, by itself or by Stop. A second Stop, a restart or closing the folder leaves them out.")], top: true),
        ];
    }

    public RunStepsEditor Before { get; }

    public RunStepsEditor After { get; }

    public IReadOnlyList<Control> Rows { get; }

    public RunStepsKept Steps => kept with { Before = [.. Before.Steps], After = [.. After.Steps] };
}

/// <summary>Run Before and After: what the chosen configuration runs before its program starts and after it ends.</summary>
internal sealed class RunStepsDialog : IdeWindow
{
    public RunStepsDialog(string name, RunStepsKept kept, Func<IReadOnlyList<(RunStepRef Step, string? WhyNot)>> offered)
    {
        Title = "Run Before and After";
        Width = DialogWidths.Form;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 640;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Fields = new(kept, offered);
        OkButton = DialogFooter.Default();
        OkButton.Click += (_, _) => Close(true);
        StackPanel form = new() { Spacing = Gaps.Wide };
        form.Children.AddRange(Fields.Rows);
        FormRows.Scope(form);
        TextBlock about = MutedText.Wrapped($"What {name} runs before its program starts, one once the one before it has ended with exit code 0, and after it has ended.");
        Content = DialogFooter.Headed("Run Before and After", about, new ScrollViewer { Content = form }, DialogFooter.OkCancel(OkButton, () => Close(false)));
        FirstKeys = Fields.Before.AddButton;
    }

    public RunStepsFields Fields { get; }

    public Button OkButton { get; }

    public RunStepsKept Steps => Fields.Steps;
}
