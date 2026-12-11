using Avalonia.Controls;
using Avalonia.Layout;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App;

/// <summary>The Run tool window, as IntelliJ's: Rerun and Stop down its left side, and the console the program runs in,
/// where its output shows and its input is typed. While no program has written anything it says so over an empty
/// place, offering Run, and shows no caret line of a console nothing runs in.</summary>
public sealed class RunToolWindow : DockPanel
{
    private readonly StackPanel tools = new() { Orientation = Orientation.Vertical, Spacing = 2, Margin = new(2, 4) };
    private readonly EmptyState empty = new("No output yet");

    public RunToolWindow()
    {
        SetDock(tools, Dock.Left);
        Children.Add(tools);
        Children.Add(new Panel { Children = { Console, empty } });
        empty.Offer(AppActions.RunProgram, "Run");
        empty.ActionRequested += (_, action) => ActionRequested?.Invoke(this, action);
        Console.View.LinesChanged += (_, _) => RefreshEmpty();
        Console.Started += (_, _) => RefreshEmpty();
        RefreshEmpty();
    }

    public ProgramConsole Console { get; } = new();

    /// <summary>What the window says while its console holds nothing, or null while a program's output shows.</summary>
    public string? Placeholder => empty.IsVisible ? empty.Text : null;

    /// <summary>The action its empty state's link asks the window for (Run, while nothing has run).</summary>
    public event EventHandler<string>? ActionRequested;

    /// <summary>Shows the empty place while nothing has been written, and the console alone once a program runs or
    /// has written: called as its output comes and goes. The console beneath draws no caret line while empty (no
    /// session, no cursor), and stays focusable for the keys its Find takes ahead of it.</summary>
    public void RefreshEmpty()
    {
        bool has = Console.IsRunning || Console.Text.Length > 0;
        empty.IsVisible = !has;
    }

    /// <summary>The run's buttons, down the window's left side.</summary>
    public void SetTools(IEnumerable<Control> buttons)
    {
        tools.Children.Clear();
        foreach (Control button in buttons) tools.Children.Add(button);
    }
}
