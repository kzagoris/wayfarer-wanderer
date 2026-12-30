using Avalonia.Headless.XUnit;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;
using WayfarerWanderer.App.Shell.State;
using Passenger.Core;

namespace WayfarerWanderer.Tests;

/// <summary>Where a saved login goes: to the server it was saved for, and anywhere else only once the person agrees; and a
/// tunnel's names, held to what can be one before anything of ssh's sees them.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class DatabaseLoginTests
{
    private const string Password = "kept-for-the-first";

    private readonly string root = PathNames.Canonical(TestFolders.Create("wayfarer-login-"));
    private readonly string state = PathNames.Canonical(TestFolders.Create("wayfarer-login-state-"));

    private string Kept => Path.Combine(ProjectState.FolderOf(state, root), ProjectState.DatabaseFile);

    private DatabaseSource Shop(PostgresStandIn server) => new("Shop", DatabaseKind.Postgres, root) { ConnectionString = $"{server.ConnectionString("shop")};Password={Password}" };

    [AvaloniaFact]
    public async Task ASavedPasswordGoesElsewhereOnlyOnceThePersonAgrees()
    {
        using PostgresStandIn first = DatabaseDeck.Server();
        using PostgresStandIn second = DatabaseDeck.Server();
        using (DatabaseDeck deck = new(root, state))
        {
            deck.Deck.Add(Shop(first));
            Assert.True(await deck.OpensAsync("Shop"), deck.Deck.Said);
            Assert.Equal(Password, first.Passwords.First());
            Assert.Empty(deck.Asked);
            await deck.Deck.Idle;
        }
        Assert.DoesNotContain(Password, File.ReadAllText(Kept), StringComparison.Ordinal);
        Assert.DoesNotContain(Password, File.ReadAllText(Path.Combine(state, StateStore.DatabaseLoginsFile)), StringComparison.Ordinal);

        // What is kept says another server since: nothing reaches it until the person agrees.
        File.WriteAllText(Kept, File.ReadAllText(Kept).Replace($"Port={first.Port}", $"Port={second.Port}", StringComparison.Ordinal));
        using (DatabaseDeck deck = new(root, state))
        {
            await deck.Deck.Idle;
            string refusal = Refusals.SignInForAnotherServer("Shop", $"127.0.0.1:{second.Port}", $"127.0.0.1:{first.Port}");
            Assert.Equal(refusal, deck.Deck.WhyWaits(deck["Shop"]));
            deck.IsAgent = true;
            Assert.False(await deck.OpensAsync("Shop"));
            Assert.Empty(deck.Asked);
            deck.IsAgent = false;
            Assert.False(await deck.OpensAsync("Shop"));
            Assert.Equal(refusal, deck.Deck.Said);
            Assert.Single(deck.Asked);
            Assert.Equal(0, second.Came);

            deck.Answer = true;
            Assert.True(await deck.OpensAsync("Shop"), deck.Deck.Said);
            Assert.Equal(Password, second.Passwords.First());
            Assert.Null(deck.Deck.WhyWaits(deck["Shop"]));
        }
        using (DatabaseDeck deck = new(root, state))
        {
            Assert.True(await deck.OpensAsync("Shop"), deck.Deck.Said);
            Assert.Empty(deck.Asked);
        }
    }

    [AvaloniaFact]
    public async Task ALoginAnEarlierWayfarerSavedGoesOnAndIsRememberedFromThen()
    {
        using PostgresStandIn first = DatabaseDeck.Server();
        using PostgresStandIn second = DatabaseDeck.Server();
        using (DatabaseDeck deck = new(root, state))
        {
            deck.Deck.Add(Shop(first));
            await deck.Deck.Idle;
        }
        // An earlier Wayfarer kept no word of where a login belongs.
        File.Delete(Path.Combine(state, StateStore.DatabaseLoginsFile));
        using (DatabaseDeck deck = new(root, state))
        {
            await deck.Deck.Idle;
            Assert.True(await deck.OpensAsync("Shop"), deck.Deck.Said);
            Assert.Empty(deck.Asked);
        }
        Assert.Equal(Password, first.Passwords.First());
        File.WriteAllText(Kept, File.ReadAllText(Kept).Replace("Username=ada", "Username=mallory", StringComparison.Ordinal));
        using (DatabaseDeck deck = new(root, state))
        {
            int came = first.Came;
            Assert.False(await deck.OpensAsync("Shop"));
            Assert.Equal(Refusals.LoginChanged("Shop"), deck.Deck.Said);
            Assert.Equal(("User", "mallory", "ada"), Assert.Single(Assert.Single(deck.Asked) is { Was: { } was } asked ? was.Changes(asked.Now) : []));
            Assert.Equal(came, first.Came);
        }
    }

    [AvaloniaFact]
    public async Task ThePersonsOwnChangeOfAServerAsksNothing()
    {
        using PostgresStandIn first = DatabaseDeck.Server();
        using PostgresStandIn second = DatabaseDeck.Server();
        using DatabaseDeck deck = new(root, state);
        deck.Deck.Add(Shop(first));
        DatabaseSource shop = deck["Shop"];
        deck.Deck.Replace(shop, shop with { ConnectionString = second.ConnectionString("shop") });
        Assert.True(await deck.OpensAsync("Shop"), deck.Deck.Said);
        Assert.Empty(deck.Asked);
        Assert.Equal(Password, second.Passwords.First());
        Assert.Equal(0, first.Came);
    }

    [AvaloniaFact]
    public async Task ATunnelWhoseNamesCanBeNoneIsRefusedAndNeverGoneWithout()
    {
        using PostgresStandIn server = DatabaseDeck.Server();
        (SshTunnel Tunnel, string Why)[] rows =
        [
            (new SshTunnel("x;touch${IFS}made;:", 22, ""), Refusals.NotSshHost("x;touch${IFS}made;:")),
            (new SshTunnel("-oProxyCommand=x", 0, ""), Refusals.NotSshHost("-oProxyCommand=x")),
            (new SshTunnel("bastion", 99999, ""), Refusals.NotSshPort(99999)),
            (new SshTunnel("bastion", 22, "$(touch made)"), Refusals.NotSshUser("$(touch made)")),
        ];
        foreach ((SshTunnel tunnel, string why) in rows)
        {
            Assert.Equal(why, Assert.Throws<DatabaseClientException>(() => SshTunnels.Hops(tunnel)).Message);
        }
        using (DatabaseDeck deck = new(root, state))
        {
            deck.Deck.Add(Shop(server) with { Tunnel = rows[2].Tunnel });
        }
        using DatabaseDeck again = new(root, state);
        Assert.Equal(99999, again["Shop"].Tunnel?.Port);
        Assert.False(await again.OpensAsync("Shop"));
        Assert.Equal(rows[2].Why, again.Deck.Said);
        Assert.Equal(0, server.Came);
    }

    [Fact]
    public void AnSshHostAndUserAreToldFromWhatAShellTakesForMore()
    {
        Assert.All(["bastion.example.com", "bastion_1", "10.0.0.8", "::1", "fe80::1", "work/db", "bücher.example"], host => Assert.True(SshNames.IsHost(host), host));
        Assert.All(["", "-oProxyCommand=x", "/etc/passwd", "a b", "a;b", "$(b)", "`b`", "a|b", "a&b", "a\nb", "a%hb", "'a'", "ann@bastion", "a\\b", "a>b"], host => Assert.False(SshNames.IsHost(host), host));
        Assert.All(["ann", "ann.lee", "CORP\\ann lee", "ann@corp.example", "BUILD01$"], user => Assert.True(SshNames.IsUser(user), user));
        Assert.All(["", "-l", "$(b)", "a;b", "a`b`", "a\nb", "a$b", "a\"b"], user => Assert.False(SshNames.IsUser(user), user));
    }

    [Fact]
    public void AMySqlDriverPutsOffItsCertificateCheckOnlyWhereItIsTheOneChecking()
    {
        const string Whole = "Server=localhost;User ID=ann;Password=x;SslMode=VerifyFull;DeferCertificateValidation=true";
        SqlEngine engine = Assert.IsAssignableFrom<SqlEngine>(DatabaseKind.MySql.Engine);
        Assert.True(Defers(held: false));
        Assert.False(Defers(held: true));

        bool Defers(bool held)
        {
            using System.Data.Common.DbConnection made = engine.Connect(new SqlOpening(Whole, ReadOnly: false, Through: null, held, Transacted: false));
            return new MySqlConnector.MySqlConnectionStringBuilder(made.ConnectionString).DeferCertificateValidation;
        }
    }
}
