// From Passenger 72f86ac4 src/Passenger.App/Run/RunOffersPopup.cs and Vcs/ChoicePopup.cs (Narrowed, RowOf), MIT
// (notices/Passenger/LICENSE): Run Anything alone, without Choose and Run or Debug; Words as English literals.
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Navigation;

/// <summary>One thing Run Anything offers: a run configuration (by the id the window takes it by), or a command line for a
/// Terminal tab of the open folder, with what it says beside its name and, for a configuration that cannot launch here,
/// why.</summary>
public sealed record RunOffer(string Label, string Detail, string? Configuration = null, string? Command = null, string? Refused = null)
{
    /// <summary>Whether it is a command line run before, kept with the folder, which Delete forgets.</summary>
    public bool Recent { get; init; }

    /// <summary>An action of the window's to run where it is asked (Edit Configurations, last in Choose Run
    /// Configuration's list), instead of a configuration or a command line.</summary>
    public string? Action { get; init; }
}

/// <summary>Run Anything: a search box over what can be run, narrowed as words are typed (<see cref="FuzzyMatch.Narrowed"/>);
/// Enter or a double-click takes the one chosen, Shift+Enter takes a configuration the other way (debugs it,
/// <see cref="Otherwise"/>), Escape gives up, and Delete, with nothing typed, forgets a command line run before. What is
/// typed is offered as a command line of its own, after what it found. Enter and Shift+Enter are its own
/// (<see cref="IOwnKeys"/>), so no keymap runs them while it has the keys.</summary>
public sealed class RunOffersPopup : SearchPopup<RunOffer>
{
    private readonly List<RunOffer> choices;
    private readonly string nothing;
    private readonly bool commands;

    /// <param name="commands">Whether what is typed is offered as a command line (Run Anything); Choose Run
    /// Configuration's list offers configurations and the action at its end alone.</param>
    public RunOffersPopup(string title, string placeholder, IReadOnlyList<RunOffer> choices, string nothing, bool commands = true)
        : base(title, placeholder, PopupFrame.Medium)
    {
        this.choices = [.. choices];
        this.nothing = nothing;
        this.commands = commands;
        QueryChanged();
    }

    /// <summary>What a typed command line says beside it.</summary>
    public const string InTerminal = "Run in the Terminal";

    /// <summary>Whether the choice was taken the other way: a configuration debugged where Enter runs it.</summary>
    public bool Otherwise { get; private set; }

    /// <summary>A command line run before forgotten by Delete, which the folder lets go of too.</summary>
    public event EventHandler<string>? Forgot;

    /// <summary>What is typed, as the command line it offers: the query without the spaces around it.</summary>
    private string Typed => Query.Trim();

    protected override void QueryChanged()
    {
        if (choices is null)
        {
            return;
        }
        List<RunOffer> found = [.. FuzzyMatch.Narrowed(choices, Query, c => c.Label, c => c.Detail)];
        if (commands && Typed.Length > 0 && !found.Any(c => c.Command == Typed))
        {
            found.Add(new RunOffer(Typed, InTerminal, Command: Typed));
        }
        // Enter takes what is typed over a longer command line run before that it only begins (echo hello, never echo hello
        // world): a configuration found, else an entry of the same words, else the line typed; the others a Down away.
        int chosen = Typed.Length == 0 ? 0
            : found.FindIndex(c => c.Configuration is not null) is >= 0 and var configuration ? configuration
            : found.FindIndex(c => c.Command == Typed);
        Show(found, nothing, Math.Max(chosen, 0));
    }

    /// <summary>A command line run before forgotten, the row that came into its place chosen; a configuration or an action
    /// stays.</summary>
    protected override void Remove(RunOffer chosen)
    {
        if (chosen is not { Recent: true, Command: { } command })
        {
            return;
        }
        int at = Rows.ToList().IndexOf(chosen);
        choices.Remove(chosen);
        QueryChanged();
        ChooseAt(Math.Min(at, Rows.Count - 1));
        Forgot?.Invoke(this, command);
    }

    protected override bool TakesKey(KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.Shift)
        {
            return false;
        }
        Otherwise = true;
        Choose();
        return true;
    }

    protected override bool OwnsKey(KeyEventArgs e) => e.Key == Key.Enter;

    /// <summary>A choice's row: its name, greyed where it cannot run here, its tip saying why, and what it says beside that
    /// at the right, muted.</summary>
    protected override Control Row()
    {
        TextBlock beside = ListRow.DetailText();
        TextBlock named = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        // Transparent so the pointer anywhere along the row meets its tip.
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = ListRow.Inset, Background = Brushes.Transparent };
        row.Children.Add(named);
        row.Children.Add(beside);
        return row.Showing<RunOffer>(choice =>
        {
            beside.Text = choice.Detail;
            named.Text = choice.Label;
            named.Classes.Set(StyleClasses.Muted, choice.Refused is not null);
            ToolTip.SetTip(row, choice.Refused);
        });
    }
}
