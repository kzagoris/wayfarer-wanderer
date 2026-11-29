using System.Net;
using System.Text;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Add Library from Maven's questions to a fake Maven Central: artifacts found by words or by group:artifact,
/// one artifact's versions newest first, a sources jar fetched into the local repository (once), one Maven Central lacks,
/// a search that can't be reached, and the local repository settings.xml names.</summary>
public sealed class MavenCentralTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("wayfarer-maven-").FullName;
    private readonly FakeCentral fake = new();
    private readonly MavenCentral central;

    public MavenCentralTests() => central = new MavenCentral(new HttpClient(fake), "https://search.test/select", "https://repo.test/maven2/");

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public async Task WordsFindArtifactsWithTheirNewestVersion()
    {
        IReadOnlyList<MavenArtifact> found = await central.SearchAsync("jackson databind", cancellation: TestContext.Current.CancellationToken);

        Assert.Equal([new MavenArtifact("com.fasterxml.jackson.core", "jackson-databind", "2.18.2"), new MavenArtifact("com.fasterxml.jackson.datatype", "jackson-datatype-jsr310", "2.18.2")], found);
        Assert.Equal("jackson databind", Query(fake.Requests[^1])["q"]);
        Assert.Equal("com.fasterxml.jackson.core:jackson-databind:2.18.2", found[0].Coordinates("2.18.2"));

        await central.SearchAsync("com.fasterxml.jackson.core:jackson-databind", cancellation: TestContext.Current.CancellationToken);
        Assert.Equal("g:\"com.fasterxml.jackson.core\" AND a:\"jackson-databind\"", Query(fake.Requests[^1])["q"]);
        Assert.Empty(await central.SearchAsync("   ", cancellation: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnArtifactsVersionsComeNewestFirst()
    {
        IReadOnlyList<string> versions = await central.VersionsAsync("com.fasterxml.jackson.core", "jackson-databind", cancellation: TestContext.Current.CancellationToken);

        Assert.Equal(["2.18.2", "2.18.1", "2.17.3"], versions);
        Assert.Equal("gav", Query(fake.Requests[^1])["core"]);
    }

    [Fact]
    public async Task ASourcesJarIsFetchedIntoTheLocalRepositoryOnce()
    {
        string local = Path.Combine(root, "repository");

        string jar = await central.FetchAsync("com.google.code.gson:gson:2.11.0", "sources", local, TestContext.Current.CancellationToken);
        await central.FetchAsync("com.google.code.gson:gson:2.11.0", "sources", local, TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(local, "com", "google", "code", "gson", "gson", "2.11.0", "gson-2.11.0-sources.jar"), jar);
        Assert.Equal("sources", File.ReadAllText(jar));
        Assert.Single(fake.Requests, uri => uri.Host == "repo.test");
        MavenSearchFailed missing = await Assert.ThrowsAsync<MavenSearchFailed>(() => central.FetchAsync("com.google.code.gson:gson:2.11.0", "javadoc", local, TestContext.Current.CancellationToken));
        Assert.Contains("has no javadoc jar", missing.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(local, "com", "google", "code", "gson", "gson", "2.11.0", "gson-2.11.0-javadoc.jar.part")));
    }

    [Fact]
    public async Task ASearchThatCantBeReachedSaysSo()
    {
        fake.Down = true;

        MavenSearchFailed failed = await Assert.ThrowsAsync<MavenSearchFailed>(() => central.SearchAsync("gson", cancellation: TestContext.Current.CancellationToken));
        Assert.Contains("could not be reached", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLocalRepositoryIsWhereSettingsXmlPutsIt()
    {
        string home = Directory.CreateDirectory(Path.Combine(root, "home")).FullName;
        Assert.Equal(Path.Combine(home, ".m2", "repository"), MavenCentral.LocalRepository(home));

        Directory.CreateDirectory(Path.Combine(home, ".m2"));
        File.WriteAllText(Path.Combine(home, ".m2", "settings.xml"), "<settings><localRepository> ${user.home}/m2repo </localRepository></settings>");
        Assert.Equal(Path.GetFullPath(Path.Combine(home, "m2repo")), MavenCentral.LocalRepository(home));
    }

    private static Dictionary<string, string> Query(Uri uri) =>
        uri.Query.TrimStart('?').Split('&').Select(pair => pair.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));

    /// <summary>Maven Central's search and repository in one.</summary>
    private sealed class FakeCentral : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        public bool Down { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri!;
            Requests.Add(uri);
            if (Down)
            {
                throw new HttpRequestException("No such host is known.");
            }
            if (uri.Host == "repo.test")
            {
                return Task.FromResult(uri.AbsolutePath.EndsWith("-sources.jar", StringComparison.Ordinal)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("sources") }
                    : new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            string json = uri.Query.Contains("core=gav", StringComparison.Ordinal)
                ? """{"response":{"docs":[{"v":"2.17.3","timestamp":1000},{"v":"2.18.2","timestamp":3000},{"v":"2.18.1","timestamp":2000}]}}"""
                : """{"response":{"docs":[{"g":"com.fasterxml.jackson.core","a":"jackson-databind","latestVersion":"2.18.2"},{"g":"com.fasterxml.jackson.datatype","a":"jackson-datatype-jsr310","latestVersion":"2.18.2"},{"g":"broken"}]}}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}
