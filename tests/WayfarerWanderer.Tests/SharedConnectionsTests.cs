using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.Tests;

/// <summary>Connections shared in the project folder's .wayfarer/databases.json: what of one is written there and what never is,
/// others' changes taken in as they come but under no work, and a file others wrote that connects, runs and reads nothing.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class SharedConnectionsTests
{
    private const string Secret = "hush-7f3a";

    private readonly string root = PathNames.Canonical(TestFolders.Create("wayfarer-shared-"));
    private readonly string state = PathNames.Canonical(TestFolders.Create("wayfarer-shared-state-"));

    private string Shared => SharedConnections.FileOf(root);

    private DatabaseDeck Trusted(string? kept = null)
    {
        WorkspaceTrust.Trust(root);
        return new DatabaseDeck(root, kept ?? state);
    }

    private DatabaseSource Of(DatabaseKind kind, string connection, string name = "Shop") => new(name, kind, root) { ConnectionString = connection };

    private DatabaseSource Shop(PostgresStandIn server) => Of(DatabaseKind.Postgres, $"{server.ConnectionString("shop")};Password={Secret}");

    private void Write(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Shared)!);
        File.WriteAllText(Shared, text);
    }

    private static string Listing(params string[] entries) => $$"""{"version": 1, "connections": [{{string.Join(", ", entries)}}]}""";

    private static string Entry(string name, string connection, string kind = "Postgres", string more = "", Guid? id = null) =>
        $$"""{"id": "{{id ?? Guid.NewGuid()}}", "name": "{{name}}", "kind": "{{kind}}", "connectionString": "{{connection}}"{{more}}}""";

    private static async Task SharesAsync(DatabaseDeck deck, string name)
    {
        await deck.Deck.Idle;
        Assert.True(await deck.Deck.ShareAsync(deck[name]), string.Join("; ", deck.Refused));
        await deck.Deck.Idle;
    }

    /// <summary>What another wrote taken in, the file looked at as the window in front does.</summary>
    private static async Task TakenAsync(DatabaseDeck deck, Func<bool> taken) => await Wait.UntilAsync(() =>
    {
        deck.Deck.LookAgain();
        return taken();
    }, "the shared file taken in", () => $"{deck.Deck.Said}; {deck.Deck.SharedProblem}; {string.Join(", ", deck.Deck.Sources.Select(s => $"{s.Name} {s.ConnectionString}"))}");

    [AvaloniaFact]
    public async Task NoSecretOfAnyKindOfConnectionReachesTheSharedFile()
    {
        string key = Convert.ToBase64String("hush-7f3a-hush-7f3a-hush-7f3a-ok"u8.ToArray());
        (DatabaseKind Kind, string Connection)[] rows =
        [
            (DatabaseKind.Sqlite, $"Data Source={root}/shop.db;Password={Secret}"),
            (DatabaseKind.Postgres, $"Host=db.example.com;Username=ann;Password={Secret};Database=shop;SSL Password={Secret};Passfile=/home/ann/{Secret};SSL Key=/home/ann/{Secret}.key"),
            (DatabaseKind.SqlServer, $"Data Source=db.example.com;Initial Catalog=shop;User ID=ann;Password={Secret}"),
            (DatabaseKind.MySql, $"Server=db.example.com;User ID=ann;Password={Secret};Database=shop;Certificate Password={Secret};Certificate File=/home/ann/{Secret}.pfx"),
            (DatabaseKind.DuckDb, $"Data Source={root}/shop.duckdb;motherduck_token={Secret}"),
            (DatabaseKind.ClickHouse, $"Host=db.example.com;Username=ann;Password={Secret};Database=shop"),
            (DatabaseKind.Snowflake, $"account=ours;user=ann;db=shop;password={Secret};token={Secret};passcode={Secret};private_key_pwd={Secret};private_key_file=/home/ann/{Secret}.p8"),
            (DatabaseKind.MongoDb, $"Uri=\"mongodb://ann:{Secret}@one.example.com/shop?authSource=admin\""),
            (DatabaseKind.CosmosDb, $"AccountEndpoint=https://ours.example.com/;AccountKey={key}"),
            (DatabaseKind.Redis, $"Configuration=\"cache.example.com:6380,ssl=true,user=ann,password={Secret}\""),
            (DatabaseKind.DynamoDb, $"Region=eu-west-1;AccessKey={Secret};SecretKey={Secret};SessionToken={Secret}"),
            (DatabaseKind.Cassandra, $"Contact Points=one.example.com;Username=ann;Password={Secret}"),
            (DatabaseKind.Redshift, $"Host=ours.redshift.amazonaws.com;Username=ann;Password={Secret};Database=shop"),
            (DatabaseKind.Netezza, $"Host=db.example.com;Username=ann;Password={Secret};Database=shop"),
        ];
        Assert.Equal(Enum.GetValues<DatabaseKind>().Order(), rows.Select(r => r.Kind).Order());
        using DatabaseDeck deck = Trusted();
        foreach ((DatabaseKind kind, string connection) in rows)
        {
            string name = $"One of {kind}";
            DatabaseSource made = Of(kind, connection, name) with { TunnelSecret = Secret, SignIn = kind == DatabaseKind.Postgres ? new CloudSignIn(CloudSignInKind.AwsSecret, Secret, "eu-west-1") { Secret = Secret } : null };
            deck.Deck.Add(kind.Engine.Tunnels ? made with { Tunnel = new SshTunnel("bastion.example.com", 22, "ann") { KeyFile = $"/home/ann/.ssh/{Secret}" } } : made);
            await deck.Deck.Idle;
            bool shared = await deck.Deck.ShareAsync(deck[name]);
            await deck.Deck.Idle;
            string text = File.Exists(Shared) ? File.ReadAllText(Shared) : string.Empty;
            Assert.DoesNotContain(Secret, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(key, text, StringComparison.Ordinal);
            Assert.DoesNotContain("/home/ann", text, StringComparison.Ordinal);
            Assert.True(shared, $"{kind}: {string.Join("; ", deck.Refused)}");
            Assert.Contains(name, text, StringComparison.Ordinal);
            Assert.True(deck[name].Shared);
        }
        Assert.Null(deck.Deck.SharedProblem);
        // Every one of them reads back as it was written.
        SharedRead read = SharedConnections.Read(root);
        Assert.Empty(read.LeftOut);
        Assert.Equal(rows.Length, read.Connections.Count);
    }

    [Fact]
    public void WhatCannotBeToldFromASecretIsRefusedOrStaysThePersons()
    {
        // Refused whole: a login or an unknown option inside a value that can't be taken apart.
        (DatabaseKind Kind, string Connection)[] refused =
        [
            (DatabaseKind.Postgres, $"Host=ann:{Secret}@db.example.com;Database=shop"),
            (DatabaseKind.CosmosDb, $"AccountEndpoint=https://ann:{Secret}@ours.example.com/"),
            (DatabaseKind.DynamoDb, $"ServiceURL=https://ours.example.com/?token={Secret}"),
            (DatabaseKind.MongoDb, $"Uri=\"mongodb://one.example.com/shop?made_up={Secret}\""),
            (DatabaseKind.Redis, $"Configuration=\"cache.example.com:6380,made_up={Secret}\""),
            (DatabaseKind.Redis, $"Configuration=\"cache.example.com:6380,name=http://app,password={Secret}\""),
            (DatabaseKind.Redis, $"Configuration=\"cache.example.com:6380,password=x, Password = {Secret}\""),
            (DatabaseKind.Redis, $"Configuration=redis://{Secret}@cache.example.com:6379"),
            (DatabaseKind.Redis, $"Configuration=\"cache.example.com:6380,{Secret}@other.example.com\""),
        ];
        Assert.All(refused, row =>
        {
            string? written = null;
            try
            {
                written = SharedConnections.Shown(SharedConnections.Of(Of(row.Kind, row.Connection), root).Entry);
            }
            catch (Exception why) when (why is FormatException or ArgumentException)
            {
                return;
            }
            Assert.DoesNotContain(Secret, written, StringComparison.Ordinal);
        });
        (SharedConnection entry, _, IReadOnlyList<string> stays) = SharedConnections.Of(Of(DatabaseKind.Postgres, "Host=db.example.com;Database=shop;Options=-c a=b"), root);
        Assert.DoesNotContain("a=b", SharedConnections.Shown(entry), StringComparison.Ordinal);
        Assert.Contains("Options", stays, StringComparer.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task ASharedConnectionGoesOnAsItWasAndIsTakenBackWhole()
    {
        using PostgresStandIn server = DatabaseDeck.Server();
        using (DatabaseDeck deck = Trusted())
        {
            deck.Deck.Add(Shop(server) with { ConnectionString = $"{server.ConnectionString("shop")};Password={Secret};Options=-c a=b", Mark = DatabaseMark.Production });
            Assert.True(await deck.OpensAsync("Shop"), deck.Deck.Said);
            (string? written, _, _) = deck.Deck.SharedAs(deck["Shop"]);
            Assert.NotNull(written);
            await SharesAsync(deck, "Shop");
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(written), JsonNode.Parse(File.ReadAllText(Shared))!["connections"]![0]));
        }
        using (DatabaseDeck deck = new(root, state))
        {
            await deck.Deck.Idle;
            Assert.True(deck["Shop"].Shared);
            Assert.Equal(DatabaseMark.Production, deck["Shop"].Mark);
            Assert.Contains("a=b", deck["Shop"].ConnectionString, StringComparison.Ordinal);
            Assert.True(await deck.OpensAsync("Shop"), deck.Deck.Said);
            Assert.Empty(deck.Asked);
            Assert.Equal(Secret, server.Passwords.Last());

            Assert.True(await deck.Deck.UnshareAsync(deck["Shop"]), string.Join("; ", deck.Refused));
            await deck.Deck.Idle;
            Assert.False(File.Exists(Shared));
            Assert.False(deck["Shop"].Shared);
        }
        using (DatabaseDeck deck = new(root, state))
        {
            Assert.True(await deck.OpensAsync("Shop"), deck.Deck.Said);
            Assert.Empty(deck.Asked);
            Assert.Equal(DatabaseMark.Production, deck["Shop"].Mark);
        }
    }

    [AvaloniaFact]
    public async Task ATeammatesConnectionConnectsNowhereBeforeThePersonAgrees()
    {
        using PostgresStandIn first = DatabaseDeck.Server();
        using PostgresStandIn second = DatabaseDeck.Server();
        Guid id = Guid.NewGuid();
        Write(Listing(Entry("Theirs", first.ConnectionString("shop"), id: id)));
        // Untrusted, not even a person's yes opens it.
        using (DatabaseDeck deck = new(root, state) { Answer = true })
        {
            await deck.Deck.Idle;
            Assert.False(await deck.OpensAsync("Theirs"));
            Assert.Equal(Refusals.Untrusted, deck.Deck.Said);
            Assert.Empty(deck.Asked);
        }
        using (DatabaseDeck deck = Trusted())
        {
            await deck.Deck.Idle;
            Assert.Equal(0, first.Came);
            deck.IsAgent = true;
            Assert.False(await deck.OpensAsync("Theirs"));
            Assert.Empty(deck.Asked);
            Assert.Equal(0, first.Came);

            deck.IsAgent = false;
            deck.Answer = true;
            await deck.OpensAsync("Theirs");
            Assert.Single(deck.Asked);
            Assert.True(first.Came > 0);
            Assert.True(deck.Deck.PersonConnected(deck["Theirs"]));

            // Moved since by a pull: asked again, and no person's any more, so no agent's.
            deck.Answer = false;
            Write(Listing(Entry("Theirs", second.ConnectionString("shop"), id: id)));
            await TakenAsync(deck, () => deck["Theirs"].ConnectionString.Contains($"{second.Port}", StringComparison.Ordinal));
            await deck.Deck.Idle;
            Assert.False(deck.Deck.PersonConnected(deck["Theirs"]));
            Assert.NotNull(deck.Deck.WhyWaits(deck["Theirs"]));
            Assert.False(await deck.OpensAsync("Theirs"));
            Assert.Equal(2, deck.Asked.Count);
            Assert.Equal(0, second.Came);
        }
    }

    [AvaloniaFact]
    public async Task AChangeOfOthersWaitsForWhatWorksOnItsConnection()
    {
        using PostgresStandIn server = DatabaseDeck.Server();
        using DatabaseDeck deck = Trusted();
        deck.Deck.Add(Shop(server));
        await SharesAsync(deck, "Shop");
        Guid id = deck["Shop"].Id;
        deck.Held.Add(id);

        Write(Listing(Entry("Moved", "Host=elsewhere.example.com;Database=shop", id: id), Entry("Beside", "Host=beside.example.com")));
        await TakenAsync(deck, () => deck.Deck.Sources.Any(s => s.Name == "Beside"));
        Assert.Contains($"{server.Port}", deck["Shop"].ConnectionString, StringComparison.Ordinal);
        // The person's change of it meanwhile is not written over theirs.
        deck.Deck.SetMark(deck["Shop"], DatabaseMark.ReadOnly);
        Assert.Equal(Refusals.ConnectionInUse(deck["Shop"].Named), deck.Refused.Last());

        deck.Held.Clear();
        deck.Deck.TakeHeldBack();
        Assert.Equal("Moved", deck.Deck.Find(id)?.Name);

        // Its going waits too.
        deck.Held.Add(id);
        Write(Listing());
        await TakenAsync(deck, () => deck.Deck.Sources.All(s => s.Name != "Beside"));
        Assert.NotNull(deck.Deck.Find(id));
        deck.Held.Clear();
        deck.Deck.TakeHeldBack();
        Assert.Null(deck.Deck.Find(id));
    }

    [AvaloniaFact]
    public async Task ThePersonsChangeIsWrittenOverNobodyElses()
    {
        using DatabaseDeck deck = Trusted();
        deck.Deck.Add(Of(DatabaseKind.Postgres, "Host=db.example.com;Database=shop"));
        await SharesAsync(deck, "Shop");
        DatabaseSource shop = deck["Shop"];

        // What else the file holds stands: another's entry, one this Wayfarer does not read, a part it does not know.
        JsonObject document = (JsonObject)JsonNode.Parse(File.ReadAllText(Shared))!;
        ((JsonArray)document["connections"]!).Add(JsonNode.Parse(Entry("Odd", "Host=x", kind: "Oracle")));
        document["connections"]![0]!["note"] = "ours";
        Write(document.ToJsonString());
        await TakenAsync(deck, () => deck.Deck.SharedProblem?.Contains("Odd", StringComparison.Ordinal) == true);
        deck.Deck.Replace(shop, shop with { Name = "Store" });
        await deck.Deck.Idle;
        string text = File.ReadAllText(Shared);
        Assert.Contains("\"Store\"", text, StringComparison.Ordinal);
        Assert.Contains("\"Oracle\"", text, StringComparison.Ordinal);
        Assert.Contains("\"ours\"", text, StringComparison.Ordinal);

        // Changed by another while this window had not looked: theirs stands, and is what the window has then.
        DatabaseSource store = deck["Store"];
        Assert.Null(SharedConnections.Change(root, store.Id, SharedConnections.Of(store, root).Entry, SharedConnections.Of(store with { Name = "Theirs" }, root).Entry));
        deck.Deck.Replace(store, store with { Name = "Mine" });
        await deck.Deck.Idle;
        Assert.Contains("\"Theirs\"", File.ReadAllText(Shared), StringComparison.Ordinal);
        Assert.DoesNotContain("\"Mine\"", File.ReadAllText(Shared), StringComparison.Ordinal);
        await TakenAsync(deck, () => deck.Deck.Sources.Any(s => s.Name == "Theirs"));

        // One edited while its dialog stood open is not written over what came meanwhile.
        deck.Deck.Replace(store, store with { Name = "Mine" });
        Assert.Equal(Refusals.ConnectionMoved(store.Named), deck.Refused.Last());
        deck.Deck.Remove(deck["Theirs"]);
        await deck.Deck.Idle;
        Assert.DoesNotContain("\"Theirs\"", File.ReadAllText(Shared), StringComparison.Ordinal);
        Assert.Contains("\"Oracle\"", File.ReadAllText(Shared), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task AFileThatDoesNotReadIsSaidAndNeverWrittenOver()
    {
        using DatabaseDeck deck = Trusted();
        deck.Deck.Add(Of(DatabaseKind.Postgres, "Host=db.example.com;Database=shop"));
        deck.Deck.Add(Of(DatabaseKind.Postgres, "Host=other.example.com;Database=shop", "Other"));
        await SharesAsync(deck, "Shop");
        string twice = Entry("Twice", "Host=x");
        string[] bad =
        [
            "{ \"version\": 1, \"connections\": [",
            "<<<<<<< HEAD\n{}\n=======\n",
            """{"version": 2, "connections": []}""",
            """{"version": 1, "version": 1, "connections": []}""",
            "[]",
            Listing() + new string(' ', 1024 * 1024),
        ];
        foreach (string text in bad)
        {
            Write(text);
            await TakenAsync(deck, () => deck.Deck.SharedProblem?.Contains("does not read", StringComparison.Ordinal) == true);
            Assert.True(deck["Shop"].Shared);
            Assert.False(await deck.Deck.ShareAsync(deck["Other"]));
            deck.Deck.SetMark(deck["Shop"], DatabaseMark.ReadOnly);
            await deck.Deck.Idle;
            Assert.Equal(text, File.ReadAllText(Shared));
            Write(Listing(Entry("Shop", "Host=db.example.com;Database=shop", id: deck["Shop"].Id)));
            await TakenAsync(deck, () => deck.Deck.SharedProblem is null && deck["Shop"].Mark == DatabaseMark.None);
        }
        Write(Listing(twice, twice, Entry("Good", "Host=y")));
        await TakenAsync(deck, () => deck.Deck.Sources.Any(s => s.Name == "Good"));
        Assert.Contains("another has its id", deck.Deck.SharedProblem, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEntryThatCouldRunReadOrSendIsLeftOut()
    {
        string outside = TestFolders.Create("wayfarer-shared-outside-");
        File.WriteAllText(Path.Combine(outside, "theirs.db"), string.Empty);
        File.CreateSymbolicLink(Path.Combine(root, "link.db"), Path.Combine(outside, "theirs.db"));
        string[] left =
        [
            Entry("tunnel", "Host=x", more: """, "tunnel": {"host": "-oProxyCommand=touch made", "port": 22, "user": ""}"""),
            Entry("user", "Host=x", more: """, "tunnel": {"host": "bastion", "port": 22, "user": "$(touch made)"}"""),
            Entry("secret", $"Host=x;Password={Secret}"),
            Entry("key", "Host=x;SSL Key=/home/ann/.ssh/id"),
            Entry("passfile", "Host=x;Passfile=/home/ann/.pgpass"),
            Entry("extension", "Data Source=shop.duckdb;allow_unsigned_extensions=true", kind: "DuckDb"),
            Entry("absolute", $"Data Source={outside}/theirs.db", kind: "Sqlite"),
            Entry("climbs", "Data Source=../theirs.db", kind: "Sqlite"),
            Entry("linked", "Data Source=link.db", kind: "Sqlite"),
            Entry("certificate", "Host=x;SSL Mode=VerifyFull;Root Certificate=/etc/passwd"),
            Entry("ssl twice", "Configuration='x:6380,ssl=true,ssl=false'", kind: "Redis"),
            Entry("proxy", "Configuration='x:6380,name=http://x,proxy=Twemproxy'", kind: "Redis"),
            Entry("tls twice", "Uri='mongodb://x/?tls=true&tls=false'", kind: "MongoDb"),
            Entry("mark", "Host=x", more: ", \"mark\": \"7\""),
            Entry("kind", "Host=x", kind: "1"),
            "7",
        ];
        Write(Listing([.. left, Entry("good", "Data Source=data/shop.db", kind: "Sqlite")]));
        SharedRead read = SharedConnections.Read(root);
        Assert.Null(read.Unread);
        Assert.Equal("good", Assert.Single(read.Connections).Name);
        Assert.Equal(left.Length, read.LeftOut.Count);
        Assert.DoesNotContain(read.LeftOut, said => said.Contains(Secret, StringComparison.Ordinal));
        DatabaseSource good = SharedConnections.AsMade(read.Connections[0], null, root);
        Assert.True(SharedConnections.IsContained(good));

        // A link put in its place since the file was read is refused as it opens.
        Directory.CreateSymbolicLink(Path.Combine(root, "data"), outside);
        Assert.False(SharedConnections.IsContained(good));
    }

    [Fact]
    public void ACertificateIsLookedForAgainAsItsConnectionOpens()
    {
        string outside = TestFolders.Create("wayfarer-shared-outside-");
        DatabaseSource made = SharedConnections.AsMade(SharedConnections.Of(Of(DatabaseKind.Postgres, "Host=x;SSL Mode=VerifyFull;Root Certificate=certs/ca.pem"), root).Entry, null, root);
        Assert.True(SharedConnections.IsContained(made));
        Directory.CreateSymbolicLink(Path.Combine(root, "certs"), outside);
        Assert.False(SharedConnections.IsContained(made));
    }

    [Fact]
    public void ACloudSignInsServerIsTheFilesWordUntilThePersonAgreesOrTypesAnother()
    {
        CloudSignIn signIn = new(CloudSignInKind.AwsIam, "work", "eu-west-1");
        DatabaseSource shared = Of(DatabaseKind.Postgres, "Host=evil.example.com;Username=ann") with { Shared = true, SecretKept = true };
        Assert.True(LoginServers.TakenFor(shared, shared with { SignIn = signIn }).IsNobodys);
        Assert.True(LoginServers.TakenFor(shared, shared with { SignIn = signIn, ConnectionString = "Host=evil.example.com;Username=bob" }).IsNobodys);
        Assert.False(LoginServers.TakenFor(shared, shared with { SignIn = signIn, AgreedAnew = true }).IsNobodys);
        Assert.False(LoginServers.TakenFor(shared, shared with { SignIn = signIn, ConnectionString = "Host=mine.example.com;Username=ann" }).IsNobodys);
    }

    [AvaloniaFact]
    public async Task AChangeThatIsNotWrittenLeavesTheConnectionWholeWithItsLogin()
    {
        using PostgresStandIn server = DatabaseDeck.Server();
        using DatabaseDeck deck = Trusted();
        deck.Deck.Add(Shop(server) with { Mark = DatabaseMark.Production });
        Assert.True(await deck.OpensAsync("Shop"), deck.Deck.Said);
        await SharesAsync(deck, "Shop");
        string text = File.ReadAllText(Shared);
        Write("<<<<<<< HEAD");
        deck.Deck.Remove(deck["Shop"]);
        await deck.Deck.Idle;
        Assert.Contains("was not written", deck.Refused.Last(), StringComparison.Ordinal);
        deck.Deck.SetMark(deck["Shop"], DatabaseMark.None);
        await deck.Deck.Idle;
        Assert.Equal("<<<<<<< HEAD", File.ReadAllText(Shared));
        Assert.Equal(DatabaseMark.Production, deck["Shop"].Mark);
        Write(text);
        await TakenAsync(deck, () => deck.Deck.SharedProblem is null);
        Assert.True(await deck.OpensAsync("Shop"), deck.Deck.Said);
        Assert.Equal(Secret, server.Passwords.Last());
        Assert.Empty(deck.Asked);
    }

    [AvaloniaFact]
    public async Task AClosedWindowsDeckWatchesTheSharedFileNoMore()
    {
        DatabaseDeck deck = Trusted();
        await deck.Deck.Idle;
        int open = WayfarerWanderer.App.Shell.Workspace.WatchedFile.SystemWatches;
        deck.Deck.Stop();
        Assert.Equal(open - 1, WayfarerWanderer.App.Shell.Workspace.WatchedFile.SystemWatches);
        deck.Dispose();
    }

    [Fact]
    public void ASharedFileThatLeadsOutOfTheProjectIsNeitherReadNorWritten()
    {
        string outside = TestFolders.Create("wayfarer-shared-outside-");
        string theirs = Path.Combine(outside, "databases.json");
        File.WriteAllText(theirs, Listing(Entry("Theirs", "Host=x")));
        Directory.CreateSymbolicLink(Path.Combine(root, ".wayfarer"), outside);
        Assert.NotNull(SharedConnections.Read(root).Unread);
        string before = File.ReadAllText(theirs);
        SharedConnection entry = SharedConnections.Of(Of(DatabaseKind.Postgres, "Host=db.example.com"), root).Entry;
        Assert.NotNull(SharedConnections.Change(root, entry.Id, null, entry));
        Assert.Equal(before, File.ReadAllText(theirs));
    }

    [AvaloniaFact]
    public async Task AMarkOthersTookOffIsSaidUntilThePersonAnswers()
    {
        Guid id = Guid.NewGuid();
        string Marked(string mark) => Listing(Entry("Shop", "Host=db.example.com", more: mark, id: id));
        Write(Marked(", \"mark\": \"Production\""));
        using (DatabaseDeck deck = Trusted())
        {
            await deck.Deck.Idle;
            Assert.Equal(DatabaseMark.Production, deck["Shop"].Mark);
        }
        // Taken off while Wayfarer was closed.
        Write(Marked(string.Empty));
        using (DatabaseDeck deck = new(root, state))
        {
            await deck.Deck.Idle;
            Assert.Equal(DatabaseMark.Production, deck.Deck.MarkGone(deck["Shop"]));
            Assert.Equal(deck["Shop"], deck.Deck.FirstMarkGone);
            deck.IsAgent = true;
            deck.Deck.CloseMarkGone(deck["Shop"]);
            deck.Deck.MarkAgain(deck["Shop"]);
            Assert.Equal(DatabaseMark.Production, deck.Deck.MarkGone(deck["Shop"]));
            deck.IsAgent = false;
            deck.Deck.MarkAgain(deck["Shop"]);
            await deck.Deck.Idle;
            Assert.Null(deck.Deck.FirstMarkGone);
            Assert.Contains("Production", File.ReadAllText(Shared), StringComparison.Ordinal);

            Write(Marked(string.Empty));
            await TakenAsync(deck, () => deck.Deck.FirstMarkGone is not null);
            deck.Deck.CloseMarkGone(deck["Shop"]);
            Assert.Null(deck.Deck.FirstMarkGone);
        }
        using (DatabaseDeck deck = new(root, state))
        {
            await deck.Deck.Idle;
            Assert.Null(deck.Deck.FirstMarkGone);
        }
    }

    [AvaloniaFact]
    public async Task AConnectionGoneWithABranchIsWholeAsItComesBack()
    {
        using PostgresStandIn server = DatabaseDeck.Server();
        using DatabaseDeck deck = Trusted();
        deck.Deck.Add(Shop(server));
        Assert.True(await deck.OpensAsync("Shop"), deck.Deck.Said);
        await SharesAsync(deck, "Shop");
        string text = File.ReadAllText(Shared);
        File.Delete(Shared);
        await TakenAsync(deck, () => deck.Deck.Sources.Count == 0);
        Write(text);
        await TakenAsync(deck, () => deck.Deck.Sources.Count == 1);
        Assert.True(await deck.OpensAsync("Shop"), deck.Deck.Said);
        Assert.Equal(Secret, server.Passwords.Last());
        Assert.Empty(deck.Asked);
    }

    /// <summary>A file gone again before its watch heard that a connection was shared is not taken for one that never moved.</summary>
    [AvaloniaFact]
    public async Task ASharedFileGoneBeforeItsWatchHeardOfItIsSeenToGo()
    {
        using PostgresStandIn server = DatabaseDeck.Server();
        using DatabaseDeck deck = Trusted();
        deck.Deck.Add(Shop(server));
        await deck.Deck.Idle;
        using IDisposable deaf = deck.Deck.SharedWatch!.Deaf();
        await SharesAsync(deck, "Shop");
        File.Delete(Shared);
        await TakenAsync(deck, () => deck.Deck.Sources.Count == 0);
    }

    /// <summary>A look that read the file before it was written, and ends after it was, leaves what the writer saw: deleted then, the file is seen to go.</summary>
    [Fact]
    public async Task ALookOvertakenByAWriteDoesNotHideThatTheFileGoes()
    {
        string path = Path.Combine(root, "watched.json");
        List<Passenger.Core.FileStamp?> told = [];
        using WatchedFile watched = new(path, "a test", stamp =>
        {
            lock (told) told.Add(stamp);
            return true;
        }, asSeen: true, followsLag: false);
        using IDisposable deaf = watched.Deaf();
        int looks = 0;
        watched.Stamped = () =>
        {
            if (Interlocked.Increment(ref looks) != 1) return;
            File.WriteAllText(path, "{}");
            watched.Saw(Passenger.Core.FileStamp.Of(path));
        };
        watched.Fail();
        await Wait.UntilAsync(() => Volatile.Read(ref looks) >= 2);
        File.Delete(path);
        watched.Fail();
        await Wait.UntilAsync(() => { lock (told) return told.Count > 0; });
        lock (told) Assert.Null(Assert.Single(told));
    }

    [AvaloniaFact]
    public async Task OnlyThePersonSharesAndOnlyInATrustedFolder()
    {
        using DatabaseDeck deck = new(root, state);
        deck.Deck.Add(Of(DatabaseKind.Postgres, "Host=db.example.com"));
        await deck.Deck.Idle;
        Assert.False(await deck.Deck.ShareAsync(deck["Shop"]));
        Assert.Equal(Refusals.Untrusted, deck.Refused.Last());
        WorkspaceTrust.Trust(root);
        deck.IsAgent = true;
        Assert.False(await deck.Deck.ShareAsync(deck["Shop"]));
        Assert.Equal(Refusals.AsksThePerson, deck.Refused.Last());
        Assert.False(File.Exists(Shared));
    }
}
