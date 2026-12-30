using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;
using WayfarerWanderer.App.Shell.State;
using Passenger.Core;

namespace WayfarerWanderer.Tests;

/// <summary>DB Deck's connections over a folder and a state folder without a window: what it said and refused, each question
/// where a login goes, and what the person answers.</summary>
internal sealed class DatabaseDeck : IDisposable
{
    private readonly StateStore store;
    private readonly string folder;

    public DatabaseDeck(string folder, string state)
    {
        this.folder = folder;
        store = StateStore.Open(state);
        Deck = new DatabaseController(new ActionWork(), Said.Add, Refused.Add)
        {
            ByAgent = () => IsAgent,
            HoldsEdits = id => Held.Contains(id),
            AskServer = asked =>
            {
                Asked.Add(asked);
                return Task.FromResult(Answer);
            },
        };
        Session = new ProjectSession(folder, () => null!, () => null!, () => null!, cache: Path.Combine(state, "model.json"));
        Deck.Bind(Session, state);
        Deck.Keep(store.Hold(folder).Database, store.DatabaseLogins);
    }

    public ProjectSession Session { get; }
    public DatabaseController Deck { get; }
    public List<string> Said { get; } = [];
    public List<string> Refused { get; } = [];
    public List<LoginElsewhere> Asked { get; } = [];
    public HashSet<Guid> Held { get; } = [];
    public bool Answer { get; set; }
    public bool IsAgent { get; set; }

    public DatabaseSource this[string name] => Deck.Sources.Single(s => s.Name == name);

    /// <summary>Opens a connection as the person's press on its row does, and reads its databases' names; false where it did not open.</summary>
    public async Task<bool> OpensAsync(string name)
    {
        DatabaseSource source = this[name];
        return await Deck.ReadAsync(source, "Opening…", async cancel => await DatabaseClient.DatabasesAsync(source, cancel)) is not null;
    }

    public void Dispose()
    {
        Deck.Stop();
        Deck.Unbind();
        store.LetGo(folder);
        store.Release();
    }

    /// <summary>A stand-in server that asks for a password and names one database.</summary>
    public static PostgresStandIn Server() => new((_, _) => Task.FromResult<StandInAnswer?>(new StandInAnswer(["name"], [["shop"]])), asksPassword: true);
}
