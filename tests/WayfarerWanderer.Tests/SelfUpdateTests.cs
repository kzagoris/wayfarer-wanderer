using System.Collections.Concurrent;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Updates;

namespace WayfarerWanderer.Tests;

public sealed class SelfUpdateTests
{
    [Fact]
    public async Task FreshProfileAndFailedChecksAreDueWhileAnAnsweredCheckWaitsOneDay()
    {
        string folder = TestFolders.Create();
        try
        {
            var schedule = new UpdateSchedule(Path.Combine(folder, "new-profile"));
            CancellationToken cancel = TestContext.Current.CancellationToken;
            Assert.True(schedule.IsDue(DateTime.UtcNow));
            await schedule.RecordAsync(true, cancel);
            Assert.False(schedule.IsDue(DateTime.UtcNow.AddHours(1)));
            Assert.True(schedule.IsDue(DateTime.UtcNow.AddDays(1).AddMinutes(1)));
            await schedule.RecordAsync(false, cancel);
            Assert.True(schedule.IsDue(DateTime.UtcNow));
        }
        finally { TestFolders.Delete(folder); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LinuxArchiveIsInstalledOnlyAfterVerification(bool correctHash)
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("Exercises the Linux package installer");
            return;
        }
        string asset = Assert.IsType<string>(Releases.ThisSystemsAsset());
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create();
        await using GitHubStandIn github = new();
        try
        {
            string layout = Path.Combine(root, "archive");
            string app = Directory.CreateDirectory(Path.Combine(layout, "WayfarerWanderer")).FullName;
            File.WriteAllText(Path.Combine(layout, "install.sh"), "");
            string executable = Path.Combine(app, "WayfarerWanderer.App");
            File.WriteAllText(executable, "new");
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            File.WriteAllText(executable + ".deps.json", """{"libraries":{"WayfarerWanderer.App/2.0.0":{"type":"project"}}}""");
            using MemoryStream compressed = new();
            using (GZipStream gzip = new(compressed, CompressionLevel.Fastest, leaveOpen: true))
                TarFile.CreateFromDirectory(layout, gzip, includeBaseDirectory: false);
            byte[] archive = compressed.ToArray();
            string sum = correctHash ? Convert.ToHexStringLower(SHA256.HashData(archive)) : new string('0', 64);
            byte[] sumsBytes = Encoding.UTF8.GetBytes($"{sum}  {asset}\n");
            github.ServeFile("v2.0.0", asset, archive);
            github.ServeFile("v2.0.0", ReleaseSums.Name, sumsBytes);
            github.ServeManifest("v2.0.0", JsonSerializer.Serialize(new
            {
                format = Releases.OwnFormat,
                tag = "v2.0.0",
                files = new[]
                {
                    new { name = ReleaseSums.Name, size = (long)sumsBytes.Length },
                    new { name = asset, size = (long)archive.Length },
                },
                security = (object?)null,
            }));

            ReleaseCheck check = await Releases.AskAsync(github.Feed(), "1.0.0", GitHubListing.None, TimeProvider.System, cancel);
            ReleaseAnswer.Newer newer = Assert.IsType<ReleaseAnswer.Newer>(check.Answer);
            Assert.Equal(0, github.ApiRequests);
            string installed = Directory.CreateDirectory(Path.Combine(root, "installed")).FullName;
            File.WriteAllText(Path.Combine(installed, "old"), "");
            LinuxUpdater updater = new(installed, Path.Combine(root, "stage"));
            UpdateOutcome outcome = await updater.DownloadAsync(newer.Release, _ => { }, cancel);
            Assert.Equal(correctHash, outcome is UpdateOutcome.Ready);
            Assert.True(File.Exists(Path.Combine(installed, "old")));
            updater.Install(restart: false);
            Assert.Equal(correctHash, File.Exists(Path.Combine(installed, "WayfarerWanderer.App")));
            Assert.Equal(!correctHash, File.Exists(Path.Combine(installed, "old")));
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LinuxAppImageIsInstalledOnlyAfterVerification(bool correctHash)
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("Exercises the Linux AppImage updater");
            return;
        }
        string asset = Assert.IsType<string>(Releases.ThisSystemsAsset(portable: false, appImage: true));
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create();
        await using GitHubStandIn github = new();
        try
        {
            byte[] payload = [0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, 0, (byte)'A', (byte)'I', 2, 0, .. Encoding.UTF8.GetBytes("new-appimage")];
            string sum = correctHash ? Convert.ToHexStringLower(SHA256.HashData(payload)) : new string('0', 64);
            byte[] sumsBytes = Encoding.UTF8.GetBytes($"{sum}  {asset}\n");
            github.ServeFile("v2.0.0", asset, payload);
            github.ServeFile("v2.0.0", ReleaseSums.Name, sumsBytes);
            github.ServeManifest("v2.0.0", JsonSerializer.Serialize(new
            {
                format = Releases.OwnFormat,
                tag = "v2.0.0",
                files = new[]
                {
                    new { name = ReleaseSums.Name, size = (long)sumsBytes.Length },
                    new { name = asset, size = (long)payload.Length },
                },
                security = (object?)null,
            }));

            ReleaseCheck check = await Releases.AskAsync(github.Feed(), "1.0.0", GitHubListing.None, TimeProvider.System, cancel);
            ReleaseAnswer.Newer newer = Assert.IsType<ReleaseAnswer.Newer>(check.Answer);
            Assert.Equal(0, github.ApiRequests);
            string appDir = Directory.CreateDirectory(Path.Combine(root, "apps")).FullName;
            string installed = Path.Combine(appDir, "WayfarerWanderer-linux-x64.AppImage");
            await File.WriteAllTextAsync(installed, "old-appimage", cancel);
            File.SetUnixFileMode(installed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            AppImageUpdater updater = new(installed, Path.Combine(root, "stage"));
            UpdateOutcome outcome = await updater.DownloadAsync(newer.Release, _ => { }, cancel);
            Assert.Equal(correctHash, outcome is UpdateOutcome.Ready);
            Assert.Equal("old-appimage", await File.ReadAllTextAsync(installed, cancel));
            updater.Install(restart: false);
            if (correctHash)
            {
                Assert.Null(updater.NotInstalled);
                Assert.Equal(payload, await File.ReadAllBytesAsync(installed, cancel));
                Assert.True(File.GetUnixFileMode(installed).HasFlag(UnixFileMode.UserExecute));
            }
            else
            {
                Assert.Equal("old-appimage", await File.ReadAllTextAsync(installed, cancel));
            }
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task LinuxAppImageRefusesNonAppImagePayload()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("Exercises the Linux AppImage updater");
            return;
        }
        string asset = Assert.IsType<string>(Releases.ThisSystemsAsset(portable: false, appImage: true));
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create();
        await using GitHubStandIn github = new();
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes("not an appimage at all");
            string sum = Convert.ToHexStringLower(SHA256.HashData(payload));
            byte[] sumsBytes = Encoding.UTF8.GetBytes($"{sum}  {asset}\n");
            github.ServeFile("v2.0.0", asset, payload);
            github.ServeFile("v2.0.0", ReleaseSums.Name, sumsBytes);
            github.ServeManifest("v2.0.0", JsonSerializer.Serialize(new
            {
                format = Releases.OwnFormat,
                tag = "v2.0.0",
                files = new[]
                {
                    new { name = ReleaseSums.Name, size = (long)sumsBytes.Length },
                    new { name = asset, size = (long)payload.Length },
                },
                security = (object?)null,
            }));

            ReleaseCheck check = await Releases.AskAsync(github.Feed(), "1.0.0", GitHubListing.None, TimeProvider.System, cancel);
            ReleaseAnswer.Newer newer = Assert.IsType<ReleaseAnswer.Newer>(check.Answer);
            string installed = Path.Combine(root, "WayfarerWanderer-linux-x64.AppImage");
            await File.WriteAllTextAsync(installed, "old-appimage", cancel);
            AppImageUpdater updater = new(installed, Path.Combine(root, "stage"));
            UpdateOutcome outcome = await updater.DownloadAsync(newer.Release, _ => { }, cancel);
            Assert.IsType<UpdateOutcome.Refused>(outcome);
            Assert.Null(updater.Ready);
            Assert.Equal("old-appimage", await File.ReadAllTextAsync(installed, cancel));
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task ValidManifestMakesNoApiRequestAndSanitizesUntrustedFileNames()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string asset = Releases.ThisSystemsAsset(portable: false) ?? "WayfarerWanderer-linux-x64.tar.gz";
        await using GitHubStandIn github = new();
        github.ServeManifest("v2.3.0", JsonSerializer.Serialize(new
        {
            format = Releases.OwnFormat,
            tag = "v2.3.0",
            files = new object?[]
            {
                new { name = asset, size = 4096L },
                new { name = ReleaseSums.Name, size = 128L },
                new { name = "../evil.exe", size = 10L },
                new { name = "nested/evil.exe", size = 10L },
                new { name = @"nested\evil.exe", size = 10L },
                new { name = ".", size = 10L },
                new { name = "..", size = 10L },
                new { name = "", size = 10L },
                new { name = "negative.bin", size = -5L },
            },
            security = new
            {
                tag = "v2.2.0",
                notes = $"{ReleaseNotes.SecurityMarker}\n\n## Security\n\n- **Path check**: blocks symlink escape.\n",
            },
        }));

        ReleaseCheck check = await Releases.AskAsync(github.Feed(), "2.1.0", GitHubListing.None, TimeProvider.System, cancel);
        ReleaseAnswer.Newer newer = Assert.IsType<ReleaseAnswer.Newer>(check.Answer);
        Assert.Equal(1, github.ManifestChecks);
        Assert.Equal(0, github.ApiRequests);
        Assert.Equal("2.3.0", newer.Release.Version);
        Assert.Equal("v2.3.0", newer.Release.Tag);
        Assert.True(newer.Release.SecurityUpdate);
        Assert.Equal("Path check: blocks symlink escape", newer.Release.Security);
        Assert.Equal([asset, ReleaseSums.Name], newer.Release.Files.Select(f => f.Name));
        Assert.Equal(new Uri(github.Downloads, $"v2.3.0/{asset}"), newer.Release.File(asset)!.Url);
        Assert.Equal(GitHubListing.None, check.Kept);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("malformed")]
    [InlineData("null")]
    [InlineData("unknown-format")]
    [InlineData("prerelease-tag")]
    [InlineData("oversized")]
    public async Task MissingOrUnreadableManifestFallsBackToGitHubApi(string kind)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string asset = Releases.ThisSystemsAsset(portable: false) ?? "WayfarerWanderer-linux-x64.tar.gz";
        await using GitHubStandIn github = new();
        github.ManifestReply = kind switch
        {
            "missing" => new GitHubStandIn.Reply(404, "Not Found"),
            "malformed" => new GitHubStandIn.Reply(200, "{ not valid json"),
            "null" => new GitHubStandIn.Reply(200, "null"),
            "unknown-format" => new GitHubStandIn.Reply(200, """{"format":99,"tag":"v9.9.9","files":[]}"""),
            "prerelease-tag" => new GitHubStandIn.Reply(200, """{"format":1,"tag":"v9.9.9-rc.1","files":[]}"""),
            "oversized" => new GitHubStandIn.Reply(200, new string(' ', (1024 * 1024) + 64)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        github.ApiReply = ApiReleaseReply(github, "v2.4.0", asset, etag: "\"fallback-1\"");

        ReleaseCheck check = await Releases.AskAsync(github.Feed(), "1.0.0", GitHubListing.None, TimeProvider.System, cancel);
        ReleaseAnswer.Newer newer = Assert.IsType<ReleaseAnswer.Newer>(check.Answer);
        Assert.Equal(1, github.ManifestChecks);
        Assert.Equal(1, github.ApiRequests);
        Assert.Equal("2.4.0", newer.Release.Version);
        Assert.Equal("\"fallback-1\"", check.Kept.ETag);
        Assert.NotNull(check.Kept.Read);
    }

    [AvaloniaFact]
    public async Task ApiFallbackSendsETagAndUsesStoredListingOnNotModifiedAcrossRestart()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string asset = Releases.ThisSystemsAsset(portable: false) ?? "WayfarerWanderer-linux-x64.tar.gz";
        string stateDir = TestFolders.Create("wayfarer-update-etag-");
        await using GitHubStandIn github = new();
        github.ManifestReply = new GitHubStandIn.Reply(404, "Not Found");
        github.ApiReply = ApiReleaseReply(github, "v2.5.0", asset, etag: "\"listed-1\"");

        // First run: populates ETag and parsed ReleaseListing in UpdatesState, then flushes on shutdown.
        StateStore first = StateStore.Open(stateDir);
        try
        {
            ReleaseCheck initial = await Releases.AskAsync(github.Feed(), "1.0.0", first.Updates.Value.GitHub, TimeProvider.System, cancel);
            ReleaseAnswer.Newer offered = Assert.IsType<ReleaseAnswer.Newer>(initial.Answer);
            Assert.Equal("2.5.0", offered.Release.Version);
            Assert.Equal(1, github.ApiRequests);
            Assert.Null(github.ApiIfNoneMatch[0]);
            first.Updates.Set(first.Updates.Value with { GitHub = initial.Kept });
        }
        finally
        {
            first.Release();
        }

        // Simulated restart: fresh StateStore reads persisted ETag & ReleaseListing from updates.json.
        StateStore restarted = StateStore.Open(stateDir);
        try
        {
            GitHubListing kept = restarted.Updates.Value.GitHub!;
            Assert.NotNull(kept);
            Assert.Equal("\"listed-1\"", kept.ETag);

            // Stand-in returns 304 Not Modified when If-None-Match matches "\"listed-1\"".
            ReleaseCheck cached = await Releases.AskAsync(github.Feed(), "1.0.0", kept, TimeProvider.System, cancel);
            ReleaseAnswer.Newer fromCache = Assert.IsType<ReleaseAnswer.Newer>(cached.Answer);
            Assert.Equal("2.5.0", fromCache.Release.Version);
            Assert.Equal(2, github.ApiRequests);
            Assert.Equal("\"listed-1\"", github.ApiIfNoneMatch[1]);
            Assert.Contains("304", github.ApiStatuses[1].ToString(CultureInfo.InvariantCulture));
            Assert.Contains("as it was last read", fromCache.Said);

            // New release with a new ETag replaces the cached listing.
            github.ApiReply = ApiReleaseReply(github, "v2.6.0", asset, etag: "\"listed-2\"");
            ReleaseCheck updated = await Releases.AskAsync(github.Feed(), "1.0.0", cached.Kept, TimeProvider.System, cancel);
            ReleaseAnswer.Newer newer = Assert.IsType<ReleaseAnswer.Newer>(updated.Answer);
            Assert.Equal("2.6.0", newer.Release.Version);
            Assert.Equal("\"listed-2\"", updated.Kept.ETag);

            ReleaseCheck again = await Releases.AskAsync(github.Feed(), "1.0.0", updated.Kept, TimeProvider.System, cancel);
            Assert.Equal("2.6.0", Assert.IsType<ReleaseAnswer.Newer>(again.Answer).Release.Version);
            Assert.Equal("\"listed-2\"", github.ApiIfNoneMatch[^1]);
            Assert.Equal(304, github.ApiStatuses[^1]);
        }
        finally
        {
            restarted.Release();
        }
    }

    /// <summary>The last window's close ends update checks for the process, which goes with it; a test's process goes on, and the next test's check asks all the same.</summary>
    [AvaloniaFact]
    public async Task AWindowThatATestClosedAsTheLastOneEndsNoLaterTestsChecks()
    {
        string stateDir = TestFolders.Create("wayfarer-update-ended-");
        await using GitHubStandIn github = new();
        github.ManifestReply = new GitHubStandIn.Reply(404, "Not Found");
        PropertyInfo kept = typeof(EditorApplication).GetProperty(nameof(EditorApplication.State))!;
        object? before = kept.GetValue(null);
        StateStore state = StateStore.Open(stateDir);
        EditorWindow? window = null;
        try
        {
            kept.SetValue(null, state);
            EditorWindow last = EditorApplication.CreateWindow(null);
            last.Show();
            last.Close();
            await Wait.UntilAsync(() => !last.IsVisible);
            kept.SetValue(null, before);

            EditorWindow.ForgetUpdates();
            EditorWindow.UpdateFeed = github.Feed();
            EditorWindow.UpdateState = state;
            window = EditorApplication.CreateWindow(null);
            window.Show();
            await window.CheckUpdatesAsync(automatic: false);
            Assert.True(github.ManifestChecks == 1, $"{github.ManifestChecks} manifest checks; the window says: {window.StatusText}");
        }
        finally
        {
            window?.Close();
            kept.SetValue(null, before);
            EditorWindow.ForgetUpdates();
            state.Release();
            TestFolders.Delete(stateDir);
        }
    }

    [AvaloniaFact]
    public async Task RateLimitRefusalIsRememberedAcrossRestartAndManualCheckSaysWhenToTryAgain()
    {
        string asset = Releases.ThisSystemsAsset(portable: false) ?? "WayfarerWanderer-linux-x64.tar.gz";
        string stateDir = TestFolders.Create("wayfarer-update-ratelimit-");
        FakeClock clock = new(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
        await using GitHubStandIn github = new();
        github.ManifestReply = new GitHubStandIn.Reply(404, "Not Found");
        DateTimeOffset reset = clock.GetUtcNow() + TimeSpan.FromMinutes(30);
        github.ApiReply = new GitHubStandIn.Reply(
            403,
            """{"message":"API rate limit exceeded"}""",
            Headers: new Dictionary<string, string>
            {
                ["x-ratelimit-limit"] = "60",
                ["x-ratelimit-remaining"] = "0",
                ["x-ratelimit-reset"] = reset.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            });

        EditorWindow.ForgetUpdates();
        try
        {
            EditorWindow.UpdateFeed = github.Feed();
            EditorWindow.UpdateClock = clock;

            // Session 1: hits rate limit, persists AskAfter, and manual check says when it can try again.
            StateStore firstState = StateStore.Open(stateDir);
            EditorWindow.UpdateState = firstState;
            EditorWindow firstWindow = EditorApplication.CreateWindow(null);
            firstWindow.Show();
            try
            {
                await firstWindow.CheckUpdatesAsync(automatic: false);
                Assert.True(github.ManifestChecks == 1, $"{github.ManifestChecks} manifest checks; the window says: {firstWindow.StatusText}");
                Assert.Equal(1, github.ApiRequests);
                string expectedResetMessage = $"Could not check for updates: {Releases.RateLimitedMessage(reset + TimeSpan.FromSeconds(1))}";
                Assert.Equal(expectedResetMessage, firstWindow.StatusText);

                // Checking again before reset tries the manifest, skips the API, and still names the reset time.
                await firstWindow.CheckUpdatesAsync(automatic: false);
                Assert.Equal(2, github.ManifestChecks);
                Assert.Equal(1, github.ApiRequests);
                Assert.Equal(expectedResetMessage, firstWindow.StatusText);
            }
            finally
            {
                firstWindow.Close();
                Dispatcher.UIThread.RunJobs();
                firstState.Release();
                EditorWindow.UpdateState = null;
            }

            // Session 2 (restart): fresh StateStore loads AskAfter from updates.json and skips the API.
            StateStore secondState = StateStore.Open(stateDir);
            EditorWindow.UpdateState = secondState;
            EditorWindow secondWindow = EditorApplication.CreateWindow(null);
            secondWindow.Show();
            try
            {
                await secondWindow.CheckUpdatesAsync(automatic: false);
                Assert.Equal(3, github.ManifestChecks);
                Assert.Equal(1, github.ApiRequests);
                Assert.Equal($"Could not check for updates: {Releases.RateLimitedMessage(reset + TimeSpan.FromSeconds(1))}", secondWindow.StatusText);

                // Once the reset passes, the check asks the API again and finds the newer release.
                github.ApiReply = ApiReleaseReply(github, "v99.0.0", asset);
                clock.Advance(TimeSpan.FromMinutes(31));
                await secondWindow.CheckUpdatesAsync(automatic: false);
                Assert.Equal(2, github.ApiRequests);
                Assert.Equal("99.0.0", EditorWindow.Available?.Version);

                // Retry-After on a 429 takes precedence over x-ratelimit-reset an hour later.
                DateTimeOffset retryAt = clock.GetUtcNow() + TimeSpan.FromSeconds(120);
                github.ApiReply = new GitHubStandIn.Reply(
                    429,
                    """{"message":"You have exceeded a secondary rate limit"}""",
                    Headers: new Dictionary<string, string>
                    {
                        ["Retry-After"] = "120",
                        ["x-ratelimit-remaining"] = "0",
                        ["x-ratelimit-reset"] = (clock.GetUtcNow() + TimeSpan.FromHours(1)).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
                    });
                await secondWindow.CheckUpdatesAsync(automatic: false);
                Assert.Equal(3, github.ApiRequests);
                Assert.Equal($"Could not check for updates: {Releases.RateLimitedMessage(retryAt)}", secondWindow.StatusText);

                // Still blocked before Retry-After elapses.
                clock.Advance(TimeSpan.FromSeconds(60));
                await secondWindow.CheckUpdatesAsync(automatic: false);
                Assert.Equal(3, github.ApiRequests);

                // Allowed as soon as Retry-After passes, well before the 1-hour x-ratelimit-reset.
                github.ApiReply = ApiReleaseReply(github, "v99.1.0", asset);
                clock.Advance(TimeSpan.FromSeconds(61));
                await secondWindow.CheckUpdatesAsync(automatic: false);
                Assert.Equal(4, github.ApiRequests);
                Assert.Equal("99.1.0", EditorWindow.Available?.Version);

                // A Retry-After longer than a day is capped at one day (GitHubListing.Longest).
                DateTimeOffset cappedAt = clock.GetUtcNow() + GitHubListing.Longest;
                github.ApiReply = new GitHubStandIn.Reply(
                    429,
                    """{"message":"Too many requests"}""",
                    Headers: new Dictionary<string, string>
                    {
                        ["Retry-After"] = ((int)TimeSpan.FromDays(10).TotalSeconds).ToString(CultureInfo.InvariantCulture),
                    });
                await secondWindow.CheckUpdatesAsync(automatic: false);
                Assert.Equal(5, github.ApiRequests);
                Assert.Equal($"Could not check for updates: {Releases.RateLimitedMessage(cappedAt)}", secondWindow.StatusText);
            }
            finally
            {
                secondWindow.Close();
                Dispatcher.UIThread.RunJobs();
                secondState.Release();
            }
        }
        finally
        {
            EditorWindow.ForgetUpdates();
        }
    }

    [Fact]
    public async Task GeneratedReleaseManifestIsReadByUpdateCheckWithoutCallingApi()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("tools/release-file.py is invoked via python3 on Unix");
            return;
        }
        if (Programs.OnPath("python3") is null)
        {
            Assert.Skip("No python3 on PATH");
            return;
        }
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string top = TestFolders.Create("wayfarer-release-file-");
        string assets = Directory.CreateDirectory(Path.Combine(top, "assets")).FullName;
        string notes = Directory.CreateDirectory(Path.Combine(top, "notes")).FullName;
        string asset = Releases.ThisSystemsAsset(portable: false) ?? "WayfarerWanderer-linux-x64.tar.gz";
        File.WriteAllText(Path.Combine(assets, asset), "12345");
        File.WriteAllText(Path.Combine(assets, ReleaseSums.Name), $"{new string('0', 64)}  {asset}\n");
        string marker = ReleaseNotes.SecurityMarker;
        File.WriteAllText(Path.Combine(notes, "0.1.0.md"), $"{marker}\nWayfarer Wanderer 0.1.0 closes a hole.\n\n## Security\n\n- **Workspace trust**: refuses symlink escape.\n");
        File.WriteAllText(Path.Combine(notes, "0.1.5.md"), "Wayfarer Wanderer 0.1.5 fixes things.\n\n## Security\n\n- Not marked as a security release.\n");
        File.WriteAllText(Path.Combine(notes, "0.2.0.md"), "Wayfarer Wanderer 0.2.0 fixes things.\n");
        File.WriteAllText(Path.Combine(notes, "0.2.1-rc.1.md"), $"{marker}\n\n## Security\n\n- A pre-release fix.\n");
        File.WriteAllText(Path.Combine(notes, "0.3.0.md"), $"{marker}\n\n## Security\n\n- A future release fix.\n");

        string script = Repo.At("tools/release-file.py");
        ChildResult ran = await ChildProcesses.RunAsync(
            ChildProcesses.Command("python3", ["-I", "-B", script, "0.2.0", assets, notes], top),
            limit: TimeSpan.FromMinutes(1),
            cancel: cancel);
        Assert.True(ran.Succeeded, $"tools/release-file.py failed with exit {ran.ExitCode}:\n{ran.Output}{ran.Error}");

        string manifestPath = Path.Combine(assets, ReleaseFeed.OwnFile);
        Assert.True(File.Exists(manifestPath), $"Expected {manifestPath} to be created");

        await using GitHubStandIn github = new();
        github.ServeManifest("v0.2.0", await File.ReadAllTextAsync(manifestPath, cancel));

        ReleaseAnswer older = (await Releases.AskAsync(github.Feed(), "0.0.9", GitHubListing.None, TimeProvider.System, cancel)).Answer;
        ReleaseAnswer.Newer olderNewer = Assert.IsType<ReleaseAnswer.Newer>(older);
        Assert.Equal("0.2.0", olderNewer.Release.Version);
        Assert.Equal("v0.2.0", olderNewer.Release.Tag);
        Assert.True(olderNewer.Release.SecurityUpdate);
        Assert.Equal("Workspace trust: refuses symlink escape", olderNewer.Release.Security);
        Assert.Equal(5, olderNewer.Release.File(asset)?.Size);
        Assert.Equal(new Uri(github.Downloads, $"v0.2.0/{asset}"), olderNewer.Release.File(asset)?.Url);
        Assert.NotNull(olderNewer.Release.File(ReleaseSums.Name));
        Assert.Null(olderNewer.Release.File(ReleaseFeed.OwnFile));
        Assert.Equal("https://github.com/kzagoris/wayfarer-wanderer/releases/tag/v0.2.0", olderNewer.Release.Page.AbsoluteUri);

        ReleaseAnswer alreadyPatched = (await Releases.AskAsync(github.Feed(), "0.1.0", GitHubListing.None, TimeProvider.System, cancel)).Answer;
        ReleaseAnswer.Newer patchedNewer = Assert.IsType<ReleaseAnswer.Newer>(alreadyPatched);
        Assert.Equal("0.2.0", patchedNewer.Release.Version);
        Assert.False(patchedNewer.Release.SecurityUpdate);
        Assert.Null(patchedNewer.Release.Security);

        ReleaseAnswer current = (await Releases.AskAsync(github.Feed(), "0.2.0", GitHubListing.None, TimeProvider.System, cancel)).Answer;
        Assert.IsType<ReleaseAnswer.Current>(current);
        Assert.Equal(0, github.ApiRequests);

        // Symlink inside assets is refused.
        File.CreateSymbolicLink(Path.Combine(assets, "linked.txt"), Path.Combine(notes, "0.2.0.md"));
        ChildResult refused = await ChildProcesses.RunAsync(
            ChildProcesses.Command("python3", ["-I", "-B", script, "0.2.0", assets, notes], top),
            limit: TimeSpan.FromMinutes(1),
            cancel: cancel);
        Assert.False(refused.Succeeded);
        Assert.Contains("symbolic link", refused.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UpdatesStateClampsMalformedGitHubListing()
    {
        DateTimeOffset later = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        UpdatesState malformed = new()
        {
            GitHub = new GitHubListing(
                "\"e1\"",
                new ReleaseListing(new ListedRelease(" ", "v1.0.0", ReleaseFeed.GitHubReleases, []), null),
                later),
        };
        UpdatesState clamped = malformed.Clamped();
        Assert.NotNull(clamped.GitHub);
        Assert.Null(clamped.GitHub!.ETag);
        Assert.Null(clamped.GitHub.Read);
        Assert.Equal(later, clamped.GitHub.AskAfter);

        UpdatesState empty = new() { GitHub = new GitHubListing("  ", null, null) };
        Assert.Null(empty.Clamped().GitHub);
    }

    private static GitHubStandIn.Reply ApiReleaseReply(GitHubStandIn github, string tag, string asset, string? etag = null)
    {
        var assets = new[] { asset, ReleaseSums.Name }.Select(name => new
        {
            name,
            browser_download_url = new Uri(github.Downloads, $"{tag}/{name}"),
            size = 0,
        });
        var listing = new[] { new { tag_name = tag, html_url = $"https://github.com/kzagoris/wayfarer-wanderer/releases/tag/{tag}", draft = false, prerelease = false, assets, body = "" } };
        return new GitHubStandIn.Reply(200, JsonSerializer.Serialize(listing), ETag: etag);
    }

    private sealed class FakeClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan delta) => now += delta;
    }

    /// <summary>Local loopback stand-in for GitHub's release manifest redirect, API release listing (with ETag/304 and
    /// rate-limit headers), and release asset downloads.</summary>
    private sealed class GitHubStandIn : IAsyncDisposable
    {
        private const string LatestPath = "/kzagoris/wayfarer-wanderer/releases/latest/download/" + ReleaseFeed.OwnFile;
        private const string DownloadPrefix = "/kzagoris/wayfarer-wanderer/releases/download/";
        private const string ApiPath = "/repos/kzagoris/wayfarer-wanderer/releases";

        private readonly HttpListener listener = new();
        private readonly CancellationTokenSource stop = new();
        private readonly Task loop;
        private readonly ConcurrentDictionary<string, byte[]> files = new(StringComparer.Ordinal);
        private readonly List<string?> apiIfNoneMatch = [];
        private readonly List<int> apiStatuses = [];
        private readonly Lock sync = new();

        private string? manifestRedirectTag;
        private int manifestChecks;
        private int apiRequests;

        public GitHubStandIn()
        {
            int port = WebAddress.FreeLoopbackPort();
            Root = new Uri($"http://127.0.0.1:{port}/");
            Listing = new Uri(Root, ApiPath);
            Downloads = new Uri(Root, DownloadPrefix);
            listener.Prefixes.Add(Root.ToString());
            listener.Start();
            loop = Task.Run(ServeAsync);
        }

        public sealed record Reply(int Status, string Body, string? ETag = null, IReadOnlyDictionary<string, string>? Headers = null);

        public Uri Root { get; }
        public Uri Listing { get; }
        public Uri Downloads { get; }

        public Reply? ManifestReply { get; set; }
        public Reply? ApiReply { get; set; }

        public int ManifestChecks => Volatile.Read(ref manifestChecks);
        public int ApiRequests => Volatile.Read(ref apiRequests);

        public IReadOnlyList<string?> ApiIfNoneMatch
        {
            get { lock (sync) { return [.. apiIfNoneMatch]; } }
        }

        public IReadOnlyList<int> ApiStatuses
        {
            get { lock (sync) { return [.. apiStatuses]; } }
        }

        /// <summary>The feed, with a limit that only an answer that never comes reaches: no test here is of the limit.</summary>
        public ReleaseFeed Feed() => new(Listing, TimeSpan.FromSeconds(30) * TestRun.TimeScale);

        public void ServeFile(string tag, string name, byte[] content) =>
            files[$"{DownloadPrefix}{tag}/{name}"] = content;

        public void ServeManifest(string tag, string json)
        {
            ManifestReply = null;
            manifestRedirectTag = tag;
            ServeFile(tag, ReleaseFeed.OwnFile, Encoding.UTF8.GetBytes(json));
        }

        private async Task ServeAsync()
        {
            while (!stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync().WaitAsync(stop.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is OperationCanceledException or HttpListenerException or ObjectDisposedException)
                {
                    break;
                }
                await HandleAsync(context).ConfigureAwait(false);
            }
        }

        private async Task HandleAsync(HttpListenerContext context)
        {
            string path = context.Request.Url?.AbsolutePath ?? string.Empty;
            HttpListenerResponse response = context.Response;
            try
            {
                if (path == LatestPath)
                {
                    Interlocked.Increment(ref manifestChecks);
                    if (ManifestReply is { } direct)
                    {
                        await WriteReplyAsync(response, direct, "application/octet-stream").ConfigureAwait(false);
                    }
                    else if (manifestRedirectTag is { } tag)
                    {
                        response.StatusCode = 302;
                        response.RedirectLocation = new Uri(Downloads, $"{tag}/{ReleaseFeed.OwnFile}").AbsoluteUri;
                    }
                    else
                    {
                        response.StatusCode = 404;
                    }
                    return;
                }
                if (path == ApiPath)
                {
                    Interlocked.Increment(ref apiRequests);
                    string? ifNoneMatch = context.Request.Headers["If-None-Match"];
                    Reply reply = ApiReply ?? new Reply(404, "Not Found");
                    bool notModified = reply.Status == 200 && reply.ETag is { } etag && string.Equals(ifNoneMatch, etag, StringComparison.Ordinal);
                    int status = notModified ? 304 : reply.Status;
                    lock (sync)
                    {
                        apiIfNoneMatch.Add(ifNoneMatch);
                        apiStatuses.Add(status);
                    }
                    if (notModified)
                    {
                        response.StatusCode = 304;
                        response.Headers["ETag"] = reply.ETag!;
                        AddHeaders(response, reply.Headers);
                    }
                    else
                    {
                        await WriteReplyAsync(response, reply, "application/json; charset=utf-8").ConfigureAwait(false);
                    }
                    return;
                }
                if (files.TryGetValue(path, out byte[]? bytes))
                {
                    response.StatusCode = 200;
                    response.ContentType = "application/octet-stream";
                    response.ContentLength64 = bytes.Length;
                    await response.OutputStream.WriteAsync(bytes, stop.Token).ConfigureAwait(false);
                    return;
                }
                response.StatusCode = 404;
            }
            catch (HttpListenerException)
            {
                // The client reads no further than it allows and hangs up: the next request is still answered.
            }
            finally
            {
                try
                {
                    response.Close();
                }
                catch (HttpListenerException)
                {
                }
            }
        }

        private async Task WriteReplyAsync(HttpListenerResponse response, Reply reply, string contentType)
        {
            response.StatusCode = reply.Status;
            response.ContentType = contentType;
            if (reply.ETag is { } etag)
            {
                response.Headers["ETag"] = etag;
            }
            AddHeaders(response, reply.Headers);
            byte[] bytes = Encoding.UTF8.GetBytes(reply.Body);
            response.ContentLength64 = bytes.Length;
            await response.OutputStream.WriteAsync(bytes, stop.Token).ConfigureAwait(false);
        }

        private static void AddHeaders(HttpListenerResponse response, IReadOnlyDictionary<string, string>? headers)
        {
            if (headers is null)
            {
                return;
            }
            foreach ((string name, string value) in headers)
            {
                response.Headers[name] = value;
            }
        }

        public async ValueTask DisposeAsync()
        {
            stop.Cancel();
            listener.Close();
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            stop.Dispose();
        }
    }
}
