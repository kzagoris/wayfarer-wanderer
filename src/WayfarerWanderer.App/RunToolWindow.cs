using Avalonia.Controls;
using Avalonia.Layout;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App;

/// <summary>The Run tool window, as IntelliJ's: Rerun and Stop down its left side, and the console the program runs in,
/// where its output shows and its input is typed. Each copy run beside the first has a page of its own, under its tab in the
/// window's header (<see cref="Pages"/>). While no program has written anything a page says so over an empty
/// place, offering Run, and shows no caret line of a console nothing runs in.</summary>
public sealed class RunToolWindow : DockPanel
{
    private readonly StackPanel tools = new() { Orientation = Orientation.Vertical, Spacing = 2, Margin = new(2, 4) };

    public RunToolWindow()
        : this(null)
    {
    }

    /// <param name="furnish">What the window that holds it adds to each page as it is made.</param>
    internal RunToolWindow(Action<RunPage>? furnish)
    {
        Pages = new ProgramPages<RunPage>(() =>
        {
            RunPage page = new();
            page.ActionRequested += (_, action) => ActionRequested?.Invoke(this, action);
            furnish?.Invoke(page);
            return page;
        }, "Run");
        SetDock(tools, Dock.Left);
        Children.Add(tools);
        Children.Add(Pages);
    }

    /// <summary>The programs' pages: the one Run starts its program in, then each copy's.</summary>
    public ProgramPages<RunPage> Pages { get; }

    /// <summary>The console of the page shown.</summary>
    public ProgramConsole Console => Pages.Shown.Console;

    /// <summary>What the window says while the console shown holds nothing, or null while a program's output shows.</summary>
    public string? Placeholder => Pages.Shown.Placeholder;

    /// <summary>The action its empty state's link asks the window for (Run, while nothing has run).</summary>
    public event EventHandler<string>? ActionRequested;

    /// <summary>Shows the page's empty place while nothing has been written (<see cref="RunPage.RefreshEmpty"/>).</summary>
    public void RefreshEmpty() => Pages.Shown.RefreshEmpty();

    /// <summary>The run's buttons, down the window's left side.</summary>
    public void SetTools(IEnumerable<Control> buttons)
    {
        tools.Children.Clear();
        foreach (Control button in buttons) tools.Children.Add(button);
    }
}

/// <summary>A program's page of the Run window: its console, or the empty place while it has written nothing.</summary>
public sealed class RunPage : Panel
{
    private readonly EmptyState empty = new("No output yet");

    public RunPage()
    {
        Children.Add(Console);
        Children.Add(empty);
        empty.Offer(AppActions.RunProgram, "Run");
        empty.ActionRequested += (_, action) => ActionRequested?.Invoke(this, action);
        Console.View.LinesChanged += (_, _) => RefreshEmpty();
        Console.Started += (_, _) => RefreshEmpty();
        RefreshEmpty();
    }

    public ProgramConsole Console { get; } = new();

    /// <summary>What the page says while its console holds nothing, or null while a program's output shows.</summary>
    public string? Placeholder => empty.IsVisible ? empty.Text : null;

    /// <summary>The action its empty state's link asks the window for.</summary>
    public event EventHandler<string>? ActionRequested;

    /// <summary>Shows the empty place while nothing has been written, and the console alone once a program runs or
    /// has written: called as its output comes and goes. The console beneath draws no caret line while empty (no
    /// session, no cursor), and stays focusable for the keys its Find takes ahead of it.</summary>
    public void RefreshEmpty()
    {
        bool has = Console.IsRunning || Console.Text.Length > 0;
        empty.IsVisible = !has;
    }
}
