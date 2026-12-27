using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;

namespace WayfarerWanderer.Tests;

/// <summary>SSH tunnels that do not open: a host that never answers holds up no other and is let go with its connection, and a
/// sign-in says what is wrong and gives its password to a password's prompt alone.</summary>
public sealed class SshTunnelTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static DatabaseSource Through(int port, string? key = null) => new("shop", DatabaseKind.Postgres, "")
    {
        ConnectionString = "Host=db",
        Tunnel = new SshTunnel("127.0.0.1", port, "nobody") { KeyFile = key },
        TunnelSecret = "a-made-up-secret",
    };

    [Fact]
    public async Task ASilentHostHoldsUpNoOtherTunnel()
    {
        using TcpListener silent = Listening(out int port);
        using TcpListener closing = Listening(out int other);
        DatabaseSource waiting = Through(port);
        Task<int> held = SshTunnels.PortAsync(waiting, waiting.Tunnel!, "db", 5432, Cancel);
        using TcpClient reached = await silent.AcceptTcpClientAsync(Cancel);
        DatabaseSource second = Through(other);
        Task<int> refused = SshTunnels.PortAsync(second, second.Tunnel!, "db", 5432, Cancel);
        using (TcpClient hungUp = await closing.AcceptTcpClientAsync(Cancel))
        {
        }
        await Assert.ThrowsAsync<DatabaseClientException>(() => refused);
        Assert.False(held.IsCompleted);

        // Its connection let go, the one still waiting ends and leaves no tunnel.
        SshTunnels.Close([waiting.Id]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => held);
        Assert.False(SshTunnels.Holds(waiting.Id));
    }

    [Fact]
    public async Task OneWhoStopsWaitingLeavesTheOtherItsTunnel()
    {
        using TcpListener silent = Listening(out int port);
        DatabaseSource source = Through(port);
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        Task<int> first = SshTunnels.PortAsync(source, source.Tunnel!, "db", 5432, stop.Token);
        using TcpClient reached = await silent.AcceptTcpClientAsync(Cancel);
        Task<int> second = SshTunnels.PortAsync(source, source.Tunnel!, "db", 5432, Cancel);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        // The second takes its turn and tries the host itself.
        using TcpClient again = await silent.AcceptTcpClientAsync(Cancel);
        Assert.False(second.IsCompleted);
        SshTunnels.Close([source.Id]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
    }

    [Theory]
    [InlineData("another", Refusals.SshPassphraseWrong)]
    [InlineData(null, Refusals.SshPassphraseNeeded)]
    public async Task AKeysPassphraseIsSaidWrongOrMissing(string? given, string says)
    {
        string file = Path.Combine(TestFolders.Create("wayfarer-key-"), "id_test");
        using (RSA key = RSA.Create(2048))
        {
            File.WriteAllText(file, key.ExportEncryptedPkcs8PrivateKeyPem("the-right-one", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000)));
        }
        DatabaseSource source = Through(1, file) with { TunnelSecret = given ?? string.Empty };
        DatabaseClientException refused = await Assert.ThrowsAsync<DatabaseClientException>(() => SshTunnels.PortAsync(source, source.Tunnel!, "db", 5432, Cancel));
        Assert.EndsWith($"id_test: {says}", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Password: ", false, true)]
    [InlineData("(tunnel@bastion) Password for tunnel: ", false, true)]
    [InlineData("Password: ", true, false)]
    [InlineData("Verification code: ", false, false)]
    [InlineData("One-time password (OATH) for tunnel: ", false, false)]
    [InlineData("Password + token: ", false, false)]
    [InlineData("New password: ", false, false)]
    [InlineData("Passcode or option (1-3): ", false, false)]
    [InlineData("", false, false)]
    public void ThePasswordAnswersOnlyItsOwnPrompt(string prompt, bool echoed, bool asks) => Assert.Equal(asks, SshTunnels.AsksPassword(prompt, echoed));

    [Fact]
    public void ARefusedForwardSaysWhichSideRefused()
    {
        Assert.Contains("does not allow a tunnel to db:5432", Refusals.SshForwardRefused("bastion", "db:5432", 1, "open failed"), StringComparison.Ordinal);
        Assert.Contains("could not reach db:5432 (Connection refused)", Refusals.SshForwardRefused("bastion", "db:5432", 2, "Connection refused"), StringComparison.Ordinal);
    }

    private static TcpListener Listening(out int port)
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return listener;
    }
}
