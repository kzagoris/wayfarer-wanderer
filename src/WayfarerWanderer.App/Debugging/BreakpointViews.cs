// From Passenger bf8e6c201 src/Passenger.App/Debugging/BreakpointViews.cs, MIT (notices/Passenger/LICENSE)
// Shared fields for Java and Kotlin, with completion from the stopped JVM.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Dap;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Debugging;

internal sealed class BreakpointProperties : StackPanel
{
    private CompletionPopup completion = null!;
    internal bool Completing => completion.IsOpen;
    internal TextBox Condition { get; } = new();
    private readonly TextBox log = new(), hit = new(), filter = new();
    private readonly CheckBox enabled = new() { Content = "Enabled" }, suspend = new() { Content = "Suspend" },
        once = new() { Content = "Remove once hit" }, caught = new() { Content = "Caught" },
        uncaught = new() { Content = "Uncaught" }, exit = new() { Content = "Also stop on exit" };
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Breakpoint point;
    private readonly AutoCompleteBox name = new() { MinimumPrefixLength = 0, FilterMode = AutoCompleteFilterMode.Contains };

    internal BreakpointProperties(EditorWindow owner, Breakpoint point)
    {
        this.point = point;
        Spacing = Gaps.Small;
        enabled.IsChecked = point.Enabled;
        suspend.IsChecked = point.Suspend;
        Condition.Text = point.Condition;
        log.Text = point.LogMessage;
        bool chooseSuspend = string.IsNullOrWhiteSpace(point.LogMessage);
        suspend.Click += (_, _) => chooseSuspend = false;
        log.TextChanged += (_, _) =>
        {
            if (chooseSuspend) suspend.IsChecked = string.IsNullOrWhiteSpace(log.Text) && point.Suspend;
        };
        hit.Text = point.HitCondition;
        Children.Add(Row(enabled, suspend));
        if (point is LineBreakpoint line)
        {
            once.IsChecked = line.Temporary;
            Children.Add(once);
            if (line.Path.EndsWith(".kt", StringComparison.OrdinalIgnoreCase) || line.Path.EndsWith(".kts", StringComparison.OrdinalIgnoreCase))
                Children.Add(DialogFooter.Paragraph("Kotlin conditions and log expressions use Java syntax."));
        }
        else if (point is ExceptionBreakpoint thrown)
        {
            name.Text = thrown.Name;
            name.AsyncPopulator = owner.ExceptionNamesAsync;
            Field("Java exception type", name);
            caught.IsChecked = thrown.Caught;
            uncaught.IsChecked = thrown.Uncaught;
            Children.Add(Row(caught, uncaught));
            filter.Text = thrown.ClassFilter;
            Field("Throwing class filter (e.g. com.example.*)", filter);
        }
        else if (point is MethodBreakpoint method)
        {
            name.Text = method.Name;
            Field("Method (package.Type.method or package.Type.method(int))", name);
            exit.IsChecked = method.Exit;
            Children.Add(exit);
            if (owner.SettingsKept.Value.WarnMethodBreakpointsCanBeSlow)
            {
                Children.Add(DialogFooter.Paragraph("Method entry events can slow down HotSpot."));
            }
        }
        Field("Condition", Condition);
        Field("Log message (use {expression})", log);
        Field("Hit count (N, ==N, >=N or %N)", hit);
        Children.Add(error);
        CompleteCondition(owner);

        void Field(string label, Control field)
        {
            TextBlock words = new() { Text = label, TextWrapping = TextWrapping.Wrap };
            Avalonia.Automation.AutomationProperties.SetLabeledBy(field, words);
            Children.Add(words);
            Children.Add(field);
        }
    }

    private void CompleteCondition(EditorWindow owner)
    {
        CompletionPopup popup = completion = new(Condition);
        IReadOnlyList<JvmDebugCompletion> items = [];
        popup.Chosen += choice =>
        {
            var item = items[choice.Index];
            string text = Condition.Text ?? "";
            int start = Math.Clamp(item.Start, 0, text.Length);
            Condition.Text = text[..start] + item.Text + text[Math.Clamp(start + item.Length, start, text.Length)..];
            Condition.CaretIndex = start + item.Text.Length;
        };
        Condition.LostFocus += (_, _) => popup.Close();
        Condition.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (popup.IsOpen && popup.TakeKey(e.Key, e.KeyModifiers)) e.Handled = true;
            else if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control)
            {
                e.Handled = true;
                _ = AskAsync();
            }
        }, RoutingStrategies.Tunnel);
        Condition.TextChanged += (_, _) =>
        {
            if (popup.IsOpen || Condition.Text?.EndsWith('.') == true) _ = AskAsync();
        };
        async Task AskAsync()
        {
            if (owner.Session?.Debugger is not { } session || owner.DebugTool.SelectedFrame is not { } frame) return;
            string text = Condition.Text ?? "";
            int caret = Condition.CaretIndex;
            try
            {
                var found = await session.CompletionsAsync(text, caret, frame.Id);
                if (!Condition.IsFocused || Condition.Text != text || caret != Condition.CaretIndex) return;
                if (found.Count == 0) { popup.Close(); return; }
                items = found;
                popup.Show([.. items.Select((item, i) => new CompletionChoice(default, item.Label, item.Detail,
                    item.Label, i.ToString("D4"), DebugToolWindow.Kind(item.Kind), i))], new Point(0, 0), Condition.Bounds.Height);
            }
            catch (Exception ex) when (ex is DapException or IOException or InvalidOperationException or OperationCanceledException)
            {
                popup.Close();
            }
        }
    }

    internal static StackPanel Row(params Control[] controls)
    {
        StackPanel row = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal };
        foreach (var control in controls) row.Children.Add(control);
        return row;
    }

    internal void UpdateEnabled() => enabled.IsChecked = point.Enabled;

    internal bool Apply(Breakpoints model)
    {
        string type = name.Text?.Trim() ?? "";
        if (point is MethodBreakpoint && (!type.Split('(')[0].Contains('.') || type.EndsWith('.')))
            return Invalid("Enter the full class and method name.");
        if (point is ExceptionBreakpoint && (type.Length == 0 || caught.IsChecked != true && uncaught.IsChecked != true))
            return Invalid("Enter the type and select Caught or Uncaught.");
        if (!string.IsNullOrWhiteSpace(hit.Text) && !System.Text.RegularExpressions.Regex.IsMatch(hit.Text.Trim(), @"^(==|>=|%)?\s*[1-9]\d*$"))
            return Invalid("Use a positive hit count such as 3, ==3, >=3 or %3.");
        var before = point.Capture();
        if (point is LineBreakpoint line) line.Temporary = once.IsChecked == true;
        if (point is MethodBreakpoint method) { method.Name = type; method.Exit = exit.IsChecked == true; }
        if (point is ExceptionBreakpoint thrown)
        {
            thrown.Name = type;
            thrown.Caught = caught.IsChecked == true;
            thrown.Uncaught = uncaught.IsChecked == true;
            thrown.ClassFilter = filter.Text?.Trim();
        }
        point.Apply(point.Capture() with { Condition = Condition.Text, HitCondition = hit.Text, LogMessage = log.Text,
            Enabled = enabled.IsChecked == true, Suspend = suspend.IsChecked == true });
        if (point.Capture() != before) point.Binding = null;
        if (model.All.Contains(point)) model.Change();
        else model.Add(point);
        return true;

        bool Invalid(string reason) { error.Text = reason; return false; }
    }
}

internal sealed class BreakpointPopup : UserControl, IAnswers<bool>
{
    public event EventHandler<bool>? Done;
    internal BreakpointProperties Properties { get; }
    internal BreakpointPopup(EditorWindow owner, LineBreakpoint point)
    {
        var model = owner.Breakpoints.Model;
        Properties = new(owner, point);
        Width = PopupFrame.Medium;
        Button apply = DialogFooter.Default("Done");
        apply.Click += (_, _) => Submit(false);
        string? shortcut = owner.Actions.Registry.Shortcut(AppActions.ViewBreakpoints);
        Button more = new() { Content = shortcut == null ? "More…" : $"More…  {shortcut}" };
        more.Click += (_, _) => Submit(true);
        Button remove = new() { Content = "Remove" };
        remove.Click += (_, _) => { model.Remove(point); Done?.Invoke(this, false); };
        Content = new Border
        {
            Classes = { StyleClasses.Popup }, Padding = PopupFrame.Inset,
            Child = new StackPanel
            {
                Spacing = Gaps.Normal,
                Children =
                {
                    new TextBlock { Text = $"{Path.GetFileName(point.Path)}:{point.Line + 1}   ·   {point.Status}", Classes = { StyleClasses.PaneTitle } },
                    Properties, DialogFooter.Row(DialogFooter.Listed(more, apply), remove),
                },
            },
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (Properties.Completing || e.Source is Button && e.Key == Key.Enter) return;
            if (e.Key == Key.Escape) Done?.Invoke(this, false);
            else if (AppActions.Presses(AppActions.EditBreakpoint, e) || AppActions.Presses(AppActions.ViewBreakpoints, e)) Submit(true);
            else if (e.Key == Key.Enter) Submit(false);
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        void Submit(bool more)
        {
            if (!model.All.Contains(point)) { Done?.Invoke(this, false); return; }
            if (Properties.Apply(model)) Done?.Invoke(this, more);
        }
    }
}

internal sealed class BreakpointsWindow : IdeWindow
{
    private readonly StackPanel rows = new() { Spacing = Gaps.Small };
    private readonly ContentControl detail = new();
    private readonly EditorWindow editor;
    private readonly Breakpoints model;
    private readonly Button remove = new() { Content = "Remove" }, go = new() { Content = "Go to Source" };
    private Breakpoint? selected;
    private JvmBreakpoint? displayed;
    private readonly Dictionary<Breakpoint, Button> buttons = [];

    internal BreakpointsWindow(EditorWindow editor, Breakpoint? point)
    {
        this.editor = editor;
        model = editor.Breakpoints.Model;
        Title = "Breakpoints";
        Width = 850;
        Height = 620;
        MinWidth = 640;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Button method = new() { Content = "+ Method…" }, exception = new() { Content = "+ Java Exception…" };
        method.Click += (_, _) => Select(new MethodBreakpoint(""));
        exception.Click += (_, _) => Select(new ExceptionBreakpoint("Any exception"));
        remove.Click += (_, _) =>
        {
            if (selected != null) model.Remove(selected);
        };
        go.Click += (_, _) =>
        {
            if (selected is LineBreakpoint line) { Close(); editor.GoToBreakpoint(line); }
        };
        CheckBox mute = new() { Content = "Mute", IsChecked = model.Muted };
        mute.Click += (_, _) => model.Muted = mute.IsChecked == true;
        Button apply = DialogFooter.Default("Apply");
        apply.Click += (_, _) =>
        {
            if (detail.Content is BreakpointProperties fields) fields.Apply(model);
        };
        Grid body = new() { ColumnDefinitions = new("2*,3*"), ColumnSpacing = Gaps.Wide, Margin = PopupFrame.Inset };
        body.Children.Add(new ScrollViewer { Content = rows });
        body.Children.Add(new ScrollViewer { Content = detail, [Grid.ColumnProperty] = 1 });
        var tools = BreakpointProperties.Row(method, exception, remove, go, mute);
        tools.Margin = PopupFrame.Inset;
        DockPanel.SetDock(tools, Dock.Top);
        Content = DialogFooter.Page(new DockPanel { Children = { tools, body } },
            DialogFooter.Bar(DialogFooter.Of(apply, DialogFooter.Cancel(Close, "Close"))));
        Refresh(point ?? model.All.FirstOrDefault());
        model.Changed += ModelChanged;
        model.Redraw += StatusChanged;
        Closed += (_, _) =>
        {
            model.Changed -= ModelChanged;
            model.Redraw -= StatusChanged;
        };
    }

    private void ModelChanged()
    {
        // A mute or another point changing must not discard unfinished edits.
        bool draft = selected != null && !buttons.ContainsKey(selected) && !model.All.Contains(selected);
        var chosen = draft || selected != null && model.All.Contains(selected) ? selected : model.All.FirstOrDefault();
        bool keepFields = chosen != null && (draft || chosen.Capture() == displayed);
        Refresh(chosen, keepFields);
    }

    private void StatusChanged()
    {
        foreach (var (point, button) in buttons) ToolTip.SetTip(button, point.Status);
    }

    private void Refresh(Breakpoint? chosen, bool keepFields = false)
    {
        rows.Children.Clear();
        buttons.Clear();
        foreach (var group in model.All.GroupBy(p => p is LineBreakpoint ? "Line" : p is MethodBreakpoint ? "Method" : "Exception"))
        {
            rows.Children.Add(new TextBlock { Text = group.Key, Classes = { StyleClasses.PaneTitle } });
            foreach (var point in group)
            {
                CheckBox check = new() { IsChecked = point.Enabled };
                check.Click += (_, _) =>
                {
                    point.Enabled = check.IsChecked == true;
                    point.Binding = null;
                    if (point == selected && detail.Content is BreakpointProperties fields)
                    {
                        fields.UpdateEnabled();
                        displayed = point.Capture();
                    }
                    model.Change();
                };
                Button button = PopupFrame.Action(point.Display, _ => Select(point));
                buttons[point] = button;
                ToolTip.SetTip(button, point.Status);
                rows.Children.Add(BreakpointProperties.Row(check, button));
            }
        }
        Select(chosen, keepFields);
    }

    private void Select(Breakpoint? point, bool keepFields = false)
    {
        foreach (var (item, button) in buttons) button.FontWeight = item == point ? FontWeight.Bold : FontWeight.Normal;
        selected = point;
        remove.IsEnabled = point != null && model.All.Contains(point);
        go.IsEnabled = point is LineBreakpoint;
        if (keepFields) return;
        displayed = point?.Capture();
        detail.Content = point == null ? DialogFooter.Paragraph("Set a line breakpoint in the gutter or add a method or exception above.")
            : new BreakpointProperties(editor, point);
    }
}
