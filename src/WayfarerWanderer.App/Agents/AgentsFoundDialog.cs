// From Passenger 914d39e52 src/Passenger.App/Agents/AgentsFoundDialog.cs, MIT (notices/Passenger/LICENSE): English words,
// Wayfarer's dialog parts (DialogFooter, FormDropDown), What Connect changes a toggle over its rows, and each file's change
// shown as its exact diff there.
using Avalonia.Controls;
using Avalonia.Layout;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Agents;

/// <summary>How the person answered the question offering to connect the agents found.</summary>
public enum AgentsAnswer
{
    Connect,
    NotNow,
    Never,
}

/// <summary>The question a window asks once when it finds agents installed that Wayfarer is not connected to: what an agent
/// gains, each agent found by its own name, ticked, with Everywhere or This project where it has both, what the two mean,
/// and Connect, Not Now or Don't Ask Again. Exactly what Connect would run or write for those ticked (each command line, each
/// file's diff), and the Wayfarer an agent's settings name where that one is gone, are folded under What Connect changes,
/// which opens and closes. It comes on its own, so no key answers Connect: Enter is no answer, Escape and closing are Not
/// Now; and only the person answers it, never an agent's input (<see cref="AgentConnector.PersonsAlone"/>).</summary>
public sealed class AgentsFoundDialog : IdeWindow
{
    public const string Asked = "Let Your AI Agents Use Wayfarer Wanderer?";

    private readonly List<(AgentOffer Offer, CheckBox Box, FormDropDown? Scope)> rows = [];

    public AgentsFoundDialog(IReadOnlyList<AgentOffer> offers)
    {
        Connect = new() { Content = "Connect", Classes = { StyleClasses.Primary } };
        Connect.Click += (_, _) => Answer(AgentsAnswer.Connect);
        NotNow = DialogFooter.Cancel(() => Answer(AgentsAnswer.NotNow), "Not Now");
        Never = new() { Content = "Don't Ask Again" };
        Never.Click += (_, _) => Answer(AgentsAnswer.Never);

        StackPanel agents = new() { Spacing = Gaps.Small };
        foreach (AgentOffer offer in offers)
        {
            CheckBox box = new() { Content = offer.State.Surface.Name, IsChecked = true };
            box.IsCheckedChanged += (_, _) => ShowChanges();
            FormDropDown? scope = offer is { Everywhere.Plan: not null, Project.Plan: not null }
                ? new() { ItemsSource = new[] { "Everywhere", "This project" }, SelectedIndex = 0, MinWidth = 140 } : null;
            DockPanel row = new();
            if (scope is not null)
            {
                Avalonia.Automation.AutomationProperties.SetName(scope, $"Where to connect {offer.State.Surface.Name}");
                scope.SelectionChanged += (_, _) => ShowChanges();
                DockPanel.SetDock(scope, Dock.Right);
                row.Children.Add(scope);
            }
            row.Children.Add(box);
            agents.Children.Add(row);
            rows.Add((offer, box, scope));
        }
        Opener = new Button { Content = "What Connect changes ▸", Classes = { StyleClasses.Link }, HorizontalAlignment = HorizontalAlignment.Left };
        Opener.Click += (_, _) =>
        {
            Changes.IsVisible = !Changes.IsVisible;
            Opener.Content = Changes.IsVisible ? "What Connect changes ▾" : "What Connect changes ▸";
        };
        ShowChanges();
        List<Control> said =
        [
            DialogFooter.Paragraph($"{Product.Name} found these on this computer. Connected, an agent can build your code, run its tests, debug it and try your app through {Product.Name}."),
            agents,
        ];
        if (rows.Any(row => row.Scope is not null))
        {
            said.Add(MutedText.Wrapped($"Everywhere: the agent has {Product.Name}'s tools in every session, wherever it runs. This project: {Product.Name} adds a file to the folder, which your team shares."));
        }
        said.Add(new StackPanel { Spacing = Gaps.Tight, Children = { Opener, Changes } });
        DialogFooter.Question(this, Asked, said, DialogFooter.Answers(Connect, NotNow, Never));
    }

    /// <summary>What Connect changes: for each agent ticked the command it runs or the diff of the file it writes, under it
    /// the Wayfarer its settings name where that one is gone, then where to connect and disconnect them later; shown while
    /// <see cref="Opener"/> has opened it.</summary>
    public StackPanel Changes { get; } = new() { Spacing = Gaps.Tight, IsVisible = false };

    /// <summary>The link that opens and closes <see cref="Changes"/>.</summary>
    public Button Opener { get; }

    /// <summary>The answers, as a test presses them.</summary>
    public Button Connect { get; }

    public Button NotNow { get; }

    public Button Never { get; }

    /// <summary>Each agent's box, by its id, as a test ticks or clears it.</summary>
    public IReadOnlyDictionary<string, CheckBox> Boxes => rows.ToDictionary(row => row.Offer.State.Surface.Id, row => row.Box, StringComparer.Ordinal);

    /// <summary>Each agent's Everywhere or This project, by its id, where it has both.</summary>
    public IReadOnlyDictionary<string, FormDropDown> Scopes => rows.Where(row => row.Scope is not null).ToDictionary(row => row.Offer.State.Surface.Id, row => row.Scope!, StringComparer.Ordinal);

    /// <summary>The agents offered, by their ids, in the dialog's order.</summary>
    public IReadOnlyList<string> Offered => [.. rows.Select(row => row.Offer.State.Surface.Id)];

    /// <summary>The person's answer, once they gave one: what the window, which shows the question without waiting on it,
    /// reads as it closes; none where it was closed otherwise.</summary>
    public AgentsAnswer? Answered { get; private set; }

    /// <summary>The plans of the agents ticked, each as its row's scope says.</summary>
    public IReadOnlyList<AgentPlan> Chosen => [.. rows.Where(row => row.Box.IsChecked == true).Select(row => PlanOf(row.Offer, row.Scope))];

    private static AgentPlan PlanOf(AgentOffer offer, FormDropDown? scope) =>
        (scope?.SelectedIndex == 1 ? offer.Project.Plan : offer.Everywhere.Plan ?? offer.Project.Plan)!;

    /// <summary>What Connect would do now, an agent ticked at a time.</summary>
    private void ShowChanges()
    {
        Changes.Children.Clear();
        foreach ((AgentOffer offer, CheckBox box, FormDropDown? scope) in rows)
        {
            if (box.IsChecked != true)
            {
                continue;
            }
            AgentPlan plan = PlanOf(offer, scope);
            string agent = plan.Surface.Name;
            Add(plan.Commands.Count > 0 ? $"{agent}: runs its own command" : plan.Asks is not null ? $"{agent}: writes {Product.Name}'s entry into {plan.FileShown}, as its version says"
                : $"{agent}: writes {Product.Name}'s entry into {plan.FileShown}");
            if (AgentConnector.Preview(plan) is { } shown)
            {
                Changes.Children.Add(shown);
            }
            if (offer.State.Stale is [{ } stale, ..])
            {
                Add($"Names a {Product.Name} that is gone: {offer.Machine.Shown(stale.Program, null)}");
            }
        }
        Add("Settings › Agents connects and disconnects them later.");

        void Add(string line) => Changes.Children.Add(MutedText.Wrapped(line));
    }

    private void Answer(AgentsAnswer said)
    {
        Answered = said;
        Close(said);
    }
}
