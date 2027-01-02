// From Passenger 914d39e52 src/Passenger.App/MainWindow.ConnectAgents.cs, MIT (notices/Passenger/LICENSE): EditorWindow,
// English words in the status bar, the offers kept in the person's state (none for a window that keeps no state, unless a
// test gives one), project files written as an agent's own are.
using Passenger.Core;
using WayfarerWanderer.App.Agents;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App;

/// <summary>The window's connecting of the agents installed on this computer (<see cref="AgentConnector"/>), which Settings'
/// Agents page lists; and its offer, made once as a trusted folder with projects opens: the agents installed that are not
/// connected, or whose settings name a Wayfarer that is gone, each named once for Wayfarer's whole state, unless Settings
/// turn the looking off or the person answered Don't Ask Again. Never in a window nobody sees, nor while an agent works in
/// it.</summary>
public partial class EditorWindow
{
    private AgentConnector? connector;

    /// <summary>The folder the agents were last looked for with, so a folder is looked at once a window.</summary>
    private string? agentsLookedFor;

    /// <summary>The offer showing now, which is not made again while it shows.</summary>
    private AgentsFoundDialog? agentsOffered;

    /// <summary>The machine the agents are looked for on: this one, or a test's stand-in home.</summary>
    internal Func<AgentMachine> AgentMachineOf { get; set; } = AgentMachine.Here;

    /// <summary>What the offer keeps (<see cref="StateStore.AgentOffers"/>): the person's state, or a test's document; none
    /// for a window that keeps no state, which makes no offer.</summary>
    internal StateDocument<AgentOffersState>? AgentOffersKept
    {
        get => agentOffersKept ?? EditorApplication.State?.AgentOffers;
        set => agentOffersKept = value;
    }

    private StateDocument<AgentOffersState>? agentOffersKept;

    /// <summary>The window's connecting of agents.</summary>
    public AgentConnector Connector => connector ??= new(() => Folder, () => SettingsKept.Value.TerminalShell, () => AgentMachineOf());

    /// <summary>The offer to connect the agents found, while it shows.</summary>
    public AgentsFoundDialog? AgentsOffered => agentsOffered;

    /// <summary>The last look for agents to offer, done once it has offered them or found none to.</summary>
    public Task AgentsLooked { get; private set; } = Task.CompletedTask;

    /// <summary>Looks for agents to offer once the window's folder is trusted and has projects, off the window's thread,
    /// once a folder.</summary>
    private void OfferAgents()
    {
        if (!OffersAgents(trustAsked: true) || AgentOffersKept is null || Folder is not { } folder || agentsLookedFor == folder)
        {
            return;
        }
        agentsLookedFor = folder;
        AgentsLooked = OfferAgentsAsync(folder, anew: false, again: () => OffersAgents(trustAsked: true));
        Shell.IdeErrors.Observe(AgentsLooked);
    }

    /// <summary>Looks for agents and shows the offer whatever it named before (a picture's, a test's).</summary>
    public void ShowAgentsOffer()
    {
        AgentsLooked = OfferAgentsAsync(Folder, anew: true);
        Shell.IdeErrors.Observe(AgentsLooked);
    }

    /// <summary>The offer a trusted folder with projects makes as it opens, whatever folder is open, for a test.</summary>
    internal Task OfferAgentsForTestAsync() => AgentsLooked = OfferAgentsAsync(Folder, anew: false, again: () => OffersAgents(trustAsked: false));

    /// <summary>Whether the window offers agents now: a person sees it, Settings look for agents, no agent is on it or waits
    /// on its question, and (with <paramref name="trustAsked"/>) its folder is trusted and has modules.</summary>
    private bool OffersAgents(bool trustAsked) =>
        !AgentsUnattended && SettingsKept.Value.OfferAgents && agents == 0 && agentQuestions.Count == 0
        && (!trustAsked || Session is { IsTrusted: true, Snapshot.Modules.Count: > 0 });

    /// <summary>Offers the agents installed and not connected that no offer has named as they are now
    /// (<see cref="AgentOffers.Asks"/>), or each of them where <paramref name="anew"/> asks whatever was named;
    /// <paramref name="again"/> asked once the agents are read, as the window may have been distrusted, or an agent come onto
    /// it, meanwhile.</summary>
    private async Task OfferAgentsAsync(string? folder, bool anew, Func<bool>? again = null)
    {
        StateDocument<AgentOffersState>? state = AgentOffersKept;
        AgentOffersState kept = state is null ? new() : await state.ValueAsync();
        if (kept.Never && !anew)
        {
            return;
        }
        IReadOnlyList<AgentOffer> found = await Connector.ReadAsync();
        if (state is not null && AgentOffers.Missing(kept.Offered, found.Select(offer => offer.State)) is { Count: > 0 } missing)
        {
            state.Set(state.Value with { Offered = [.. state.Value.Offered.Union(missing, StringComparer.Ordinal)] });
        }
        AgentOffer[] offers = [.. found.Where(offer => offer.Offered && (anew || AgentOffers.Asks(kept.Offered, offer.State)))];
        if (Folder != folder || agentsOffered is not null || offers.Length == 0 || again?.Invoke() == false || (!anew && !SettingsKept.Value.OfferAgents))
        {
            return;
        }
        AgentsFoundDialog asking = new(offers);
        agentsOffered = asking;
        asking.Closed += (_, _) =>
        {
            agentsOffered = null;
            if (state is not null)
            {
                state.Set(state.Value with
                {
                    Offered = [.. state.Value.Offered.Union(offers.Select(offer => AgentOffers.KeyOf(offer.State)), StringComparer.Ordinal)],
                    Never = state.Value.Never || asking.Answered == AgentsAnswer.Never,
                });
            }
            if (asking.Answered == AgentsAnswer.Connect)
            {
                AgentsConnected = ConnectAgentsAsync(asking.Chosen);
                Shell.IdeErrors.Observe(AgentsConnected);
            }
        };
        // It comes as the person works, so the keys stay where they are and no key meant for the editor answers it.
        asking.ShowActivated = false;
        if (IsVisible)
        {
            asking.Show(this);
        }
        else
        {
            asking.Show();
        }
    }

    /// <summary>The last Connect the offer's answer started, done once each agent is connected or one failed.</summary>
    public Task AgentsConnected { get; private set; } = Task.CompletedTask;

    /// <summary>Connects each agent as its plan says, in turn, and says what it came to: those connected, or the first that
    /// failed with why.</summary>
    private async Task ConnectAgentsAsync(IReadOnlyList<AgentPlan> plans)
    {
        List<string> connected = [];
        string? failed = null;
        foreach (AgentPlan plan in plans)
        {
            AgentPlan doing = plan;
            if (plan.Asks is not null)
            {
                // Its entry waited on the agent's version, asked now: what it writes is shown and asked before it is written.
                (AgentPlan? settled, string? refused) = await Connector.SettledAsync(plan);
                if (settled is null)
                {
                    failed ??= $"{plan.Surface.Name} was not changed: {refused}";
                    continue;
                }
                if (!await AgentConnector.ConfirmAsync(settled, this))
                {
                    continue;
                }
                doing = settled;
            }
            if (await Connector.ApplyAsync(doing, this) is { } why)
            {
                failed ??= $"{plan.Surface.Name} was not changed: {why}";
            }
            else
            {
                connected.Add(plan.Surface.Name);
            }
        }
        if (failed is not null)
        {
            StatusText = failed;
        }
        else if (connected.Count > 0)
        {
            StatusText = $"Connected {string.Join(", ", connected)}: {Product.Name}'s tools are there from an agent's next session";
        }
    }
}
