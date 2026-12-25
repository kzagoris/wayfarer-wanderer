using System.Reflection;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The window's Java server as the builds linked in the folder go.</summary>
public sealed partial class LinkedWindowTests
{
    private Dictionary<string, JvmLanguageClient> Clients =>
        (Dictionary<string, JvmLanguageClient>)typeof(EditorWindow).GetField("languageClients", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(Window)!;

    /// <summary>In a folder with no build of its own the server ends with the last build that has a model, though a link is still there: one not trusted, or one that never was read.</summary>
    [AvaloniaTheory]
    [InlineData("neither")]
    [InlineData("untrusted")]
    [InlineData("unlinked beside one never read")]
    public async Task TheJavaServerEndsWithTheLastModel(string how)
    {
        LinkedJavaServerTests.Server server = new(root);
        // The window lets the server go as it closes.
        try { await ClosedAfterAsync(() => EndsWithTheLastModelAsync(server, how)); }
        finally { server.Forget(); }
    }

    private async Task EndsWithTheLastModelAsync(LinkedJavaServerTests.Server server, string how)
    {
        await OpenAsync(false, "server");
        Build("broken");
        models.Failing = In("broken");
        Assert.Null((await Session.Linked.LinkAsync(In("broken"), null, Cancel)).Refusal?.Reason);
        await Wait.UntilAsync(() => models.Reads.ContainsKey(In("broken")), "the other to be tried");
        everything.Dispose();
        WorkspaceTrust.Trust(root);
        try
        {
            Clients["java"] = server.Client;
            await server.Client.ReloadModelAsync(Session.Linked.JavaModels!, Cancel);
            Assert.Contains("core.main@server", server.Names);
            if (how == "untrusted") WorkspaceTrust.Decline(In("server"));
            if (how == "unlinked beside one never read") Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links.Single(link => PathNames.Same(link.Build!.Root, In("server"))), Cancel));
            if (how == "neither")
            {
                await Session.Linked.ReloadAsync(Session.Linked.Links.Single(link => PathNames.Same(link.Build!.Root, In("server"))), Cancel);
                await Wait.UntilAsync(() => models.Reads[In("server")] > 1 && Session.Linked.JavaModels is { } all && server.Client.Has(all), "the reload to be given");
                Assert.Same(server.Client, Clients["java"]);
                return;
            }
            await Wait.UntilAsync(() => Session.Linked.JavaModels is null, "the model to go");
            Assert.True(Session.Linked.HasLinks);
            await Wait.UntilAsync(() => !Clients.ContainsKey("java"), "the server to end", null, TimeSpan.FromSeconds(10));
        }
        finally
        {
            WorkspaceTrust.Forget(In("server"));
        }
    }
}
