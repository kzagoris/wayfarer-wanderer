using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

public sealed class LanguageServerDownloadsTests
{
    [Fact]
    public void JdtlsInstallsNewestPicksHighestVersionWithLauncherJar()
    {
        string folder = Directory.CreateTempSubdirectory("wayfarer jdtls ").FullName;
        try
        {
            foreach (string version in new[] { "1.9.0", "1.63.0", "2.0.0", "not-a-version" })
            {
                string home = Path.Combine(folder, version);
                Directory.CreateDirectory(Path.Combine(home, "plugins"));
                // 2.0.0 is an incomplete unpack: no equinox launcher jar.
                if (version != "2.0.0")
                {
                    File.WriteAllText(Path.Combine(home, "plugins", "org.eclipse.equinox.launcher_1.7.0.jar"), "");
                }
            }
            Assert.Equal(Path.Combine(folder, "1.63.0"), JdtlsInstalls.Newest(folder));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void JdtlsInstallsNewestIsNullWithoutAnInstall() =>
        Assert.Null(JdtlsInstalls.Newest(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));

    [Fact]
    public void ParseSha256HandlesEclipseAndJetBrainsFormats()
    {
        const string hash = "b1f2abe0b3cccb462cf64fb4a5587c7d09df60cf8be7748b152cbd89d018bdc4";
        Assert.Equal(hash, LanguageServerDownloader.ParseSha256(hash));
        Assert.Equal(hash, LanguageServerDownloader.ParseSha256(hash.ToUpperInvariant() + " *kotlin-server-271.3588.0.tar.gz\n"));
        Assert.Null(LanguageServerDownloader.ParseSha256("not-a-hash"));
        Assert.Null(LanguageServerDownloader.ParseSha256(""));
    }

    [Fact]
    public void IsAllowedLinkChecksVendorHostsAndMirrors()
    {
        Assert.True(LanguageServerDownloader.IsAllowedLink(new Uri("https://download.eclipse.org/jdtls/milestones/1.63.0/test.tar.gz")));
        Assert.True(LanguageServerDownloader.IsAllowedLink(new Uri("https://download.jetbrains.com/language-server/kotlin-server/271.3588.0/test.tar.gz")));
        Assert.False(LanguageServerDownloader.IsAllowedLink(new Uri("http://download.eclipse.org/jdtls/test.tar.gz")));
        Assert.False(LanguageServerDownloader.IsAllowedLink(new Uri("https://evil.example.com/jdtls.tar.gz")));
        Uri mirror = new("http://mirror.internal:8080/lsp/");
        Assert.True(LanguageServerDownloader.IsAllowedLink(new Uri(mirror, "test.tar.gz"), mirror));
    }

    [Theory]
    [InlineData("linux", "x64", ".tar.gz", "tar.gz")]
    [InlineData("linux", "aarch64", "-aarch64.tar.gz", "tar.gz")]
    [InlineData("macos", "x64", ".sit", "zip")]
    [InlineData("macos", "aarch64", "-aarch64.sit", "zip")]
    [InlineData("windows", "x64", ".win.zip", "zip")]
    [InlineData("windows", "aarch64", "-aarch64.win.zip", "zip")]
    public void KotlinCatalogueSelectsPlatformArchive(string os, string arch, string suffix, string archiveType)
    {
        LanguageServerSpec spec = LanguageServerCatalogue.For("kotlin", new JdkPlatform(os, arch, null));
        Assert.EndsWith(suffix, spec.FileName, StringComparison.Ordinal);
        Assert.Equal(archiveType, spec.ArchiveType);
        Assert.NotNull(spec.ChecksumUri);
    }

    [Fact]
    public async Task KotlinCatalogueUsesThePublishedVersionAndVendorChecksum()
    {
        Uri release = new("https://api.github.com/repos/Kotlin/kotlin-lsp/releases/latest");
        using HttpClient http = new(new FakeHandler(new Dictionary<Uri, byte[]>
        {
            [release] = """{"tag_name":"kotlin-lsp/v271.4000.0","assets":[{"browser_download_url":"https://example.com/archive"}]}"""u8.ToArray(),
        }));

        LanguageServerSpec spec = await LanguageServerCatalogue.LatestKotlinAsync(http,
            platform: new JdkPlatform("linux", "aarch64", null), cancel: TestContext.Current.CancellationToken);

        Assert.Equal("271.4000.0", spec.Version);
        Assert.Equal("kotlin-server-271.4000.0-aarch64.tar.gz", spec.FileName);
        Assert.Equal(new Uri("https://download.jetbrains.com/language-server/kotlin-server/271.4000.0/" + spec.FileName), spec.ArchiveUri);
        Assert.Equal(new Uri(spec.ArchiveUri + ".sha256"), spec.ChecksumUri);
    }

    [Theory]
    [InlineData("kotlin-lsp/v271.2085.0", "newer")]
    [InlineData("kotlin-lsp/v271.1000.0", "newer")]
    [InlineData("kotlin-lsp/v../271.4000.0", "release tag")]
    public async Task KotlinUpdateRejectsExpiredOlderAndMalformedReleases(string tag, string message)
    {
        Uri release = new("https://api.github.com/repos/Kotlin/kotlin-lsp/releases/latest");
        using HttpClient http = new(new FakeHandler(new Dictionary<Uri, byte[]>
        {
            [release] = Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new { tag_name = tag })),
        }));
        string installFolder = Path.Combine(Path.GetTempPath(), "kotlin-lsp");

        var error = await Assert.ThrowsAsync<LanguageServerDownloadFailed>(() =>
            LanguageServerCatalogue.LatestKotlinAsync(http, expiredHome: Path.Combine(installFolder, "271.2085.0"),
                platform: new JdkPlatform("linux", "x64", null), installFolder: installFolder, cancel: TestContext.Current.CancellationToken));
        Assert.Contains(message, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task KotlinUpdateAlsoChecksTheBuildNumberOfAnExternalInstall()
    {
        string home = Directory.CreateTempSubdirectory("wayfarer external kotlin ").FullName;
        try
        {
            File.WriteAllText(Path.Combine(home, "build.txt"), "ILS-271.3588.0\n");
            Uri release = new("https://api.github.com/repos/Kotlin/kotlin-lsp/releases/latest");
            using HttpClient http = new(new FakeHandler(new Dictionary<Uri, byte[]>
            {
                [release] = """{"tag_name":"kotlin-lsp/v271.3588.0"}"""u8.ToArray(),
            }));

            var error = await Assert.ThrowsAsync<LanguageServerDownloadFailed>(() =>
                LanguageServerCatalogue.LatestKotlinAsync(http, expiredHome: home, cancel: TestContext.Current.CancellationToken));
            Assert.Contains("newer than 271.3588.0", error.Message, StringComparison.Ordinal);
        }
        finally { Directory.Delete(home, recursive: true); }
    }

    [Fact]
    public async Task DownloadAsyncVerifiesAndUnpacksJdtlsTarGz()
    {
        string temp = Directory.CreateTempSubdirectory("wayfarer lsp dl ").FullName;
        try
        {
            byte[] archive = BuildTarGz([("plugins/org.eclipse.equinox.launcher_1.7.0.jar", "jar-bytes")]);
            string sha = Convert.ToHexStringLower(SHA256.HashData(archive));
            Uri baseUri = new("https://download.eclipse.org/jdtls/milestones/1.63.0/");
            Uri archiveUri = new(baseUri, "jdtls.tar.gz");
            LanguageServerSpec spec = new("java", "Eclipse JDT LS", "1.63.0", "jdtls.tar.gz", archiveUri, null, sha, "tar.gz", Path.Combine(temp, "jdtls"));

            using HttpClient http = new(new FakeHandler(new Dictionary<Uri, byte[]> { [archiveUri] = archive }));
            LanguageServerDownloader downloader = new(http, Path.Combine(temp, "downloads"));
            string installed = await downloader.DownloadAsync(spec, cancel: TestContext.Current.CancellationToken);

            Assert.Equal(Path.Combine(temp, "jdtls", "1.63.0"), installed);
            Assert.True(JdtlsInstalls.IsInstall(installed));
            Assert.Equal(installed, JdtlsInstalls.Newest(Path.Combine(temp, "jdtls")));
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public async Task DownloadAsyncFetchesChecksumAndUnpacksKotlinZip()
    {
        string temp = Directory.CreateTempSubdirectory("wayfarer kotlin dl ").FullName;
        try
        {
            string launcherRel = OperatingSystem.IsWindows() ? "kotlin-server/bin/intellij-server.exe" : "kotlin-server/bin/intellij-server";
            byte[] archive = BuildZip([(launcherRel, "#!/bin/sh\n")]);
            string sha = Convert.ToHexStringLower(SHA256.HashData(archive));
            Uri baseUri = new("https://download.jetbrains.com/language-server/kotlin-server/271.3588.0/");
            Uri archiveUri = new(baseUri, "kotlin.zip");
            Uri checksumUri = new(baseUri, "kotlin.zip.sha256");
            LanguageServerSpec spec = new("kotlin", "JetBrains kotlin-lsp", "271.3588.0", "kotlin.zip", archiveUri, checksumUri, null, "zip", Path.Combine(temp, "kotlin-lsp"));

            using HttpClient http = new(new FakeHandler(new Dictionary<Uri, byte[]>
            {
                [archiveUri] = archive,
                [checksumUri] = Encoding.UTF8.GetBytes($"{sha} *kotlin.zip\n"),
            }));
            LanguageServerDownloader downloader = new(http, Path.Combine(temp, "downloads"));
            string installed = await downloader.DownloadAsync(spec, cancel: TestContext.Current.CancellationToken);

            Assert.Equal(Path.Combine(temp, "kotlin-lsp", "271.3588.0"), installed);
            Assert.True(File.Exists(KotlinServerInstalls.Launcher(installed)));
            Assert.Equal(installed, KotlinServerInstalls.Newest(Path.Combine(temp, "kotlin-lsp")));
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public async Task DownloadAsyncRejectsSha256Mismatch()
    {
        string temp = Directory.CreateTempSubdirectory("wayfarer lsp badsha ").FullName;
        try
        {
            byte[] archive = BuildTarGz([("plugins/org.eclipse.equinox.launcher_1.7.0.jar", "jar-bytes")]);
            Uri archiveUri = new("https://download.eclipse.org/jdtls/milestones/1.63.0/jdtls.tar.gz");
            LanguageServerSpec spec = new("java", "Eclipse JDT LS", "1.63.0", "jdtls.tar.gz", archiveUri, null,
                new string('0', 64), "tar.gz", Path.Combine(temp, "jdtls"));

            using HttpClient http = new(new FakeHandler(new Dictionary<Uri, byte[]> { [archiveUri] = archive }));
            LanguageServerDownloader downloader = new(http, Path.Combine(temp, "downloads"));

            await Assert.ThrowsAsync<LanguageServerDownloadFailed>(() =>
                downloader.DownloadAsync(spec, cancel: TestContext.Current.CancellationToken));
            Assert.Null(JdtlsInstalls.Newest(Path.Combine(temp, "jdtls")));
            Assert.Empty(Directory.GetFiles(Path.Combine(temp, "downloads"), "*.part"));
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public async Task DownloadAsyncFollowsAllowedRedirectAndRejectsUnlistedRedirectHost()
    {
        string temp = Directory.CreateTempSubdirectory("wayfarer lsp redir ").FullName;
        try
        {
            string launcherRel = OperatingSystem.IsWindows() ? "bin/intellij-server.exe" : "bin/intellij-server";
            byte[] archive = BuildZip([(launcherRel, "#!/bin/sh\n")]);
            string sha = Convert.ToHexStringLower(SHA256.HashData(archive));
            Uri initial = new("https://download.jetbrains.com/language-server/kotlin-server/271.3588.0/kotlin.zip");
            Uri allowedTarget = new("https://download-cdn.jetbrains.com/language-server/kotlin-server/271.3588.0/kotlin.zip");
            Uri evilTarget = new("https://evil.example.com/kotlin.zip");

            // 1. Allowed redirect (download.jetbrains.com -> download-cdn.jetbrains.com) succeeds.
            using (HttpClient http = new(new RedirectHandler(initial, allowedTarget, archive)))
            {
                LanguageServerSpec spec = new("kotlin", "JetBrains kotlin-lsp", "271.3588.0", "kotlin.zip", initial, null, sha, "zip", Path.Combine(temp, "ok"));
                LanguageServerDownloader downloader = new(http, Path.Combine(temp, "dl-ok"));
                string installed = await downloader.DownloadAsync(spec, cancel: TestContext.Current.CancellationToken);
                Assert.True(KotlinServerInstalls.IsInstall(installed));
            }

            // 2. Disallowed redirect (download.jetbrains.com -> evil.example.com) is blocked before requesting evilTarget.
            RedirectHandler evilHandler = new(initial, evilTarget, archive);
            using (HttpClient http = new(evilHandler))
            {
                LanguageServerSpec spec = new("kotlin", "JetBrains kotlin-lsp", "271.3588.0", "kotlin.zip", initial, null, sha, "zip", Path.Combine(temp, "bad"));
                LanguageServerDownloader downloader = new(http, Path.Combine(temp, "dl-bad"));
                await Assert.ThrowsAsync<LanguageServerDownloadFailed>(() =>
                    downloader.DownloadAsync(spec, cancel: TestContext.Current.CancellationToken));
                Assert.DoesNotContain(evilTarget, evilHandler.Requested);
            }
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public async Task DownloadAsyncWrapsChecksumNetworkFailureInLanguageServerDownloadFailed()
    {
        string temp = Directory.CreateTempSubdirectory("wayfarer lsp offline ").FullName;
        try
        {
            Uri archiveUri = new("https://download.jetbrains.com/language-server/kotlin-server/271.3588.0/kotlin.zip");
            Uri checksumUri = new("https://download.jetbrains.com/language-server/kotlin-server/271.3588.0/kotlin.zip.sha256");
            LanguageServerSpec spec = new("kotlin", "JetBrains kotlin-lsp", "271.3588.0", "kotlin.zip", archiveUri, checksumUri, null, "zip", Path.Combine(temp, "kotlin-lsp"));

            using HttpClient http = new(new ThrowingHandler(() => new HttpRequestException("No network")));
            LanguageServerDownloader downloader = new(http, Path.Combine(temp, "downloads"));
            await Assert.ThrowsAsync<LanguageServerDownloadFailed>(() =>
                downloader.DownloadAsync(spec, cancel: TestContext.Current.CancellationToken));
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public async Task CancellingFirstCallerDoesNotAbortSecondCallerSharingDownload()
    {
        string temp = Directory.CreateTempSubdirectory("wayfarer lsp shared ").FullName;
        try
        {
            byte[] archive = BuildTarGz([("plugins/org.eclipse.equinox.launcher_1.7.0.jar", "jar-bytes")]);
            string sha = Convert.ToHexStringLower(SHA256.HashData(archive));
            Uri archiveUri = new("https://download.eclipse.org/jdtls/milestones/1.63.0/jdtls.tar.gz");
            LanguageServerSpec spec = new("java", "Eclipse JDT LS", "1.63.0", "jdtls.tar.gz", archiveUri, null, sha, "tar.gz", Path.Combine(temp, "jdtls"));

            TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using HttpClient http = new(new GatedHandler(archive, started, release));
            LanguageServerDownloader downloader = new(http, Path.Combine(temp, "downloads"));

            using CancellationTokenSource firstCancel = new();
            Task<string> first = downloader.DownloadAsync(spec, cancel: firstCancel.Token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Task<string> second = downloader.DownloadAsync(spec, cancel: TestContext.Current.CancellationToken);

            // Cancel the first caller only: second caller must still succeed once the response completes.
            firstCancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

            release.SetResult();
            string installed = await second;
            Assert.True(JdtlsInstalls.IsInstall(installed));
            Assert.Empty(Directory.GetFiles(Path.Combine(temp, "downloads"), "*.part"));
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public void TryFindHomeIgnoresInvalidConfiguredOverride()
    {
        string? before = Environment.GetEnvironmentVariable(JdtlsInstalls.Variable);
        string missing = Path.Combine(Path.GetTempPath(), "wayfarer-nonexistent-jdtls-" + Guid.NewGuid().ToString("N"));
        try
        {
            Environment.SetEnvironmentVariable(JdtlsInstalls.Variable, missing);
            string? found = JvmLanguageServers.TryFindHome("java");
            Assert.NotEqual(Path.GetFullPath(missing), found);
        }
        finally
        {
            Environment.SetEnvironmentVariable(JdtlsInstalls.Variable, before);
        }
    }

    private static byte[] BuildTarGz(IReadOnlyList<(string Path, string Content)> files)
    {
        using MemoryStream output = new();
        using (GZipStream gzip = new(output, CompressionMode.Compress, leaveOpen: true))
        using (TarWriter tar = new(gzip, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach ((string path, string content) in files)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(content);
                PaxTarEntry entry = new(TarEntryType.RegularFile, path)
                {
                    DataStream = new MemoryStream(bytes),
                };
                tar.WriteEntry(entry);
            }
        }
        return output.ToArray();
    }

    private static byte[] BuildZip(IReadOnlyList<(string Path, string Content)> files)
    {
        using MemoryStream output = new();
        using (ZipArchive zip = new(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string path, string content) in files)
            {
                ZipArchiveEntry entry = zip.CreateEntry(path);
                using Stream stream = entry.Open();
                byte[] bytes = Encoding.UTF8.GetBytes(content);
                stream.Write(bytes, 0, bytes.Length);
            }
        }
        return output.ToArray();
    }

    private sealed class FakeHandler(Dictionary<Uri, byte[]> responses) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is { } uri && responses.TryGetValue(uri, out byte[]? bytes))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bytes),
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class RedirectHandler(Uri from, Uri to, byte[] payload) : HttpMessageHandler
    {
        public List<Uri> Requested { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is { } uri)
            {
                Requested.Add(uri);
                if (uri == from)
                {
                    HttpResponseMessage redirect = new(HttpStatusCode.Found);
                    redirect.Headers.Location = to;
                    return Task.FromResult(redirect);
                }
                if (uri == to)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(payload),
                    });
                }
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class ThrowingHandler(Func<Exception> create) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(create());
    }

    private sealed class GatedHandler(byte[] payload, TaskCompletionSource started, TaskCompletionSource release) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            started.TrySetResult();
            await release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            };
        }
    }
}
