using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Terminal;

namespace WayfarerWanderer.App;

/// <summary>A shell command configuration's form, after the rows of Passenger's Edit Configurations: what it runs, a script file or commands typed here, its shell, arguments, folder
/// and variables, and what runs before and after it. Closes with true where <see cref="Configuration"/> is to be kept.</summary>
internal sealed class ShellRunDialog : IdeWindow
{
    private readonly ShellRunConfiguration edited;
    private readonly string root;
    private readonly IReadOnlyList<string> taken;
    private readonly TextBlock problem = new() { Classes = { StyleClasses.Error }, TextWrapping = TextWrapping.Wrap, IsVisible = false };

    /// <param name="edited">The configuration, a new one's defaults included.</param>
    /// <param name="isNew">Whether it is not kept yet.</param>
    /// <param name="root">The open folder.</param>
    /// <param name="taken">The names other configurations have.</param>
    /// <param name="steps">What it runs before and after itself.</param>
    /// <param name="offered">What it may run there, by what it is called now.</param>
    public ShellRunDialog(ShellRunConfiguration edited, bool isNew, string root, IReadOnlyList<string> taken, RunStepsKept steps, Func<ShellRunConfiguration, IReadOnlyList<(RunStepRef Step, string? WhyNot)>> offered)
    {
        (this.edited, this.root, this.taken) = (edited, root, taken);
        Title = isNew ? "New Shell Command Configuration" : "Edit Shell Command Configuration";
        Width = DialogWidths.Form + 80;
        Height = 700;
        MinWidth = 460;
        MinHeight = 420;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        NameBox = new() { Classes = { StyleClasses.Form }, PlaceholderText = "Configuration name", Text = edited.Name };
        RunsBox = new FormDropDown { ItemsSource = (string[])["A script file", "Commands typed here"], SelectedIndex = edited.TypedInPlace ? 1 : 0 };
        ScriptBox = new() { Classes = { StyleClasses.Form }, Text = edited.ScriptFile };
        CommandsBox = new() { Classes = { StyleClasses.Code }, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 96, MaxHeight = 220, PlaceholderText = "One command a line, as in a terminal", Text = edited.Commands };
        ShellBox = new FormDropDown { IsEditable = true, Text = edited.Shell };
        ArgumentsBox = new() { Classes = { StyleClasses.Form }, PlaceholderText = "Given to the script", Text = edited.Arguments };
        FolderBox = new() { Classes = { StyleClasses.Form }, PlaceholderText = "The open folder", Text = edited.WorkingDirectory };
        VariablesBox = new()
        {
            Classes = { StyleClasses.Code }, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 56, MaxHeight = 160, PlaceholderText = "NAME=value, one a line",
            Text = string.Join(Environment.NewLine, edited.Environment.Select(one => $"{one.Key}={one.Value}")),
        };
        Fields = new(steps, () => offered(Now()));

        Grid script = FormRows.Of("Script file", BrowseRow.Of(ScriptBox, PickScriptAsync)), commands = FormRows.Of("Commands", CommandsBox, top: true);
        void ShowRuns()
        {
            bool typed = RunsBox.SelectedIndex == 1;
            (script.IsVisible, commands.IsVisible) = (!typed, typed);
            string system = Path.GetFileName(ShellScripts.DefaultShell);
            ShellBox.PlaceholderText = typed ? system : $"The one the script names, else {system}";
        }
        RunsBox.SelectionChanged += (_, _) => ShowRuns();
        ShowRuns();

        StackPanel form = new()
        {
            Spacing = Gaps.Wide,
            Margin = new Avalonia.Thickness(0, 0, Gaps.Wide, 0),
            Children =
            {
                FormRows.Of("Name", NameBox),
                FormRows.Of("Runs", RunsBox),
                script,
                commands,
                FormRows.Of("Shell", ShellBox),
                FormRows.Of("Arguments", ArgumentsBox),
                FormRows.Of("Working directory", BrowseRow.Of(FolderBox, PickFolderAsync)),
                FormRows.Of("Environment variables", VariablesBox, top: true),
            },
        };
        form.Children.AddRange(Fields.Rows);
        FormRows.Scope(form);
        OkButton = DialogFooter.Default();
        OkButton.Click += (_, _) => Ok();
        Content = DialogFooter.Headed(Title, MutedText.Wrapped("Runs beside whatever else does, in a tab of its own of the Run window."), new ScrollViewer { Content = form },
            DialogFooter.OkCancel(OkButton, () => Close(false), left: problem));
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Polite);
        FirstKeys = NameBox;
        Opened += (_, _) => IdeErrors.Observe(OfferShellsAsync());
    }

    public TextBox NameBox { get; }

    public ComboBox RunsBox { get; }

    public TextBox ScriptBox { get; }

    public TextBox CommandsBox { get; }

    public ComboBox ShellBox { get; }

    public TextBox ArgumentsBox { get; }

    public TextBox FolderBox { get; }

    public TextBox VariablesBox { get; }

    public RunStepsFields Fields { get; }

    public Button OkButton { get; }

    /// <summary>What keeps it from being kept, as shown; null while nothing does.</summary>
    public string? Problem => problem.IsVisible ? problem.Text : null;

    /// <summary>The configuration as it was kept with OK.</summary>
    public ShellRunConfiguration Configuration { get; private set; } = null!;

    public RunStepsKept Steps => Fields.Steps;

    /// <summary>The form as it stands, its variables left out.</summary>
    private ShellRunConfiguration Now() => edited with
    {
        Name = NameBox.Text?.Trim() ?? string.Empty, TypedInPlace = RunsBox.SelectedIndex == 1, ScriptFile = Kept(ScriptBox.Text), Commands = (CommandsBox.Text ?? string.Empty).ReplaceLineEndings("\n"),
        Shell = ShellBox.Text?.Trim() ?? string.Empty, Arguments = ArgumentsBox.Text?.Trim() ?? string.Empty, WorkingDirectory = Kept(FolderBox.Text),
    };

    /// <summary>A path typed, kept from the open folder where it lies inside.</summary>
    private string Kept(string? typed) => typed?.Trim() is { Length: > 0 } path ? Path.IsPathRooted(path) ? ShellCommands.Shown(path, root) : path : string.Empty;

    private void Ok()
    {
        ShellRunConfiguration now = Now();
        (IReadOnlyDictionary<string, string> variables, string? wrong) = Variables(VariablesBox.Text);
        string? why = now.Name.Length == 0 ? "Give it a name"
            : taken.Contains(now.Name, StringComparer.OrdinalIgnoreCase) ? $"Another configuration is called {now.Name}"
            : now.RunsNothing ? $"{now.Name} has no script file and no commands to run"
            : CommandLine.NamesNoProgram(now.Shell) ? "The shell names no program"
            : wrong;
        problem.Text = why;
        problem.IsVisible = why is not null;
        if (why is not null) return;
        Configuration = now with { Environment = variables };
        Close(true);
    }

    /// <summary>Variables as they are typed, NAME=value a line; and which line is none.</summary>
    internal static (IReadOnlyDictionary<string, string> Variables, string? Problem) Variables(string? typed)
    {
        Dictionary<string, string> variables = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string line in (typed ?? string.Empty).ReplaceLineEndings("\n").Split('\n').Where(line => !string.IsNullOrWhiteSpace(line)))
        {
            int equals = line.IndexOf('=', StringComparison.Ordinal);
            string name = equals > 0 ? line[..equals].Trim() : string.Empty;
            if (name.Length == 0 || line.Contains('\0', StringComparison.Ordinal)) return (variables, $"'{line.Trim()}' is no variable: write NAME=value");
            variables[name] = line[(equals + 1)..];
        }
        return (variables, null);
    }

    private async Task PickScriptAsync()
    {
        if (await Pickers.FileAsync(this, "Script file", root) is { } picked) ScriptBox.Text = Kept(PathNames.Canonical(picked));
    }

    private async Task PickFolderAsync()
    {
        if (await Pickers.FolderAsync(this, "Working directory", root) is { } picked) FolderBox.Text = Kept(PathNames.Canonical(picked));
    }

    /// <summary>The machine's shells offered in the shell's box, what is typed there kept.</summary>
    private async Task OfferShellsAsync()
    {
        IReadOnlyList<string> here = await Task.Run(ShellCommands.Here);
        string? typed = ShellBox.Text;
        ShellBox.ItemsSource = here;
        ShellBox.Text = typed;
    }
}
