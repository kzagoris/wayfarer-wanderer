using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>A downloadable language server archive: which language it serves, where to fetch it, its checksum, and
/// where Wayfarer unpacks it.</summary>
public sealed record LanguageServerSpec(
    string Language,
    string Name,
    string Version,
    string FileName,
    Uri ArchiveUri,
    Uri? ChecksumUri,
    string? ExpectedSha256,
    string ArchiveType,
    string InstallFolder,
    Uri? MirrorRoot = null);

/// <summary>How far a language-server download has come: bytes received of the whole (0 when unknown), and the current
/// stage.</summary>
public sealed record LanguageServerDownloadProgress(long Received, long Total, string Stage);

/// <summary>A language-server download did not produce a usable install: the reason, phrased for the user.</summary>
public sealed class LanguageServerDownloadFailed(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Verified download specs for Eclipse JDT LS (Java) and JetBrains kotlin-lsp (Kotlin).
/// <c>WAYFARER_JDTLS_MIRROR</c> and <c>WAYFARER_KOTLIN_LSP_MIRROR</c> override the base URLs for internal mirrors.</summary>
public static class LanguageServerCatalogue
{
    public const string JdtlsVersion = "1.64.0";
    public const string JdtlsFileName = "jdt-language-server-1.64.0-202612071418.tar.gz";
    public const string JdtlsSha256 = "3621cbc4649c676873676bfde8bcf07bf3ed08da19e04bd98ab8aff5debdf6fd";
    public static Uri DefaultJdtlsBaseUri { get; } = new($"https://download.eclipse.org/jdtls/milestones/{JdtlsVersion}/");

    public const string KotlinVersion = "271.4960.0";
    private const string KotlinDownloadRoot = "https://download.jetbrains.com/language-server/kotlin-server/";
    public static Uri DefaultKotlinBaseUri { get; } = new($"{KotlinDownloadRoot}{KotlinVersion}/");
    private static readonly Uri KotlinLatestRelease = new("https://api.github.com/repos/Kotlin/kotlin-lsp/releases/latest");

    /// <summary>The human-readable name of the server for <paramref name="language"/>.</summary>
    public static string DisplayName(string language) => language switch
    {
        "java" => "Eclipse JDT LS",
        "kotlin" => "JetBrains kotlin-lsp",
        _ => $"{language} language server",
    };

    /// <summary>The pinned download spec for <paramref name="language"/> on <paramref name="platform"/> (defaults to
    /// the current machine).</summary>
    public static LanguageServerSpec For(string language, JdkPlatform? platform = null, string? installFolder = null) => language switch
    {
        "java" => ForJava(installFolder),
        "kotlin" => ForKotlin(KotlinVersion, platform ?? JdkPlatform.Current(), installFolder),
        _ => throw new LanguageServerDownloadFailed($"Wayfarer has no automatic download for '{language}'."),
    };

    private static LanguageServerSpec ForJava(string? installFolder)
    {
        Uri? mirror = Mirror("WAYFARER_JDTLS_MIRROR");
        Uri root = mirror ?? DefaultJdtlsBaseUri;
        Uri archive = new(root, JdtlsFileName);
        Uri checksum = new(root, JdtlsFileName + ".sha256");
        return new LanguageServerSpec(
            Language: "java",
            Name: DisplayName("java"),
            Version: JdtlsVersion,
            FileName: JdtlsFileName,
            ArchiveUri: archive,
            ChecksumUri: checksum,
            ExpectedSha256: mirror is null ? JdtlsSha256 : null,
            ArchiveType: "tar.gz",
            InstallFolder: installFolder ?? JdtlsInstalls.Folder,
            MirrorRoot: mirror);
    }

    /// <summary>Resolves the latest published Kotlin version. Archive and checksum URLs are derived from the version.</summary>
    public static async Task<LanguageServerSpec> LatestKotlinAsync(HttpClient http, string? expiredHome = null,
        JdkPlatform? platform = null, string? installFolder = null, CancellationToken cancel = default)
    {
        const string prefix = "kotlin-lsp/v";
        using CancellationTokenSource lookup = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        lookup.CancelAfter(TimeSpan.FromSeconds(20));
        string? tag;
        try
        {
            using HttpResponseMessage response = await http.GetAsync(KotlinLatestRelease, lookup.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using Stream content = await response.Content.ReadAsStreamAsync(lookup.Token).ConfigureAwait(false);
            using JsonDocument release = await JsonDocument.ParseAsync(content, cancellationToken: lookup.Token).ConfigureAwait(false);
            tag = release.RootElement.ValueKind == JsonValueKind.Object
                && release.RootElement.TryGetProperty("tag_name", out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
        }
        catch (Exception error) when (!cancel.IsCancellationRequested
            && error is HttpRequestException or JsonException or IOException or OperationCanceledException)
        {
            throw new LanguageServerDownloadFailed($"Could not check the latest JetBrains Kotlin language server release. {error.Message}", error);
        }
        if (tag is null || !tag.StartsWith(prefix, StringComparison.Ordinal)
            || !Version.TryParse(tag.AsSpan(prefix.Length), out Version? version) || version.Build < 0
            || version.Revision >= 0 || !tag.AsSpan(prefix.Length).SequenceEqual(version.ToString()))
        {
            throw new LanguageServerDownloadFailed("JetBrains' Kotlin language server release tag has an unexpected format.");
        }

        installFolder ??= KotlinServerInstalls.Folder;
        if (expiredHome is not null && InstalledKotlinVersion(expiredHome, installFolder) is { } expiredVersion
            && version <= expiredVersion)
        {
            throw new LanguageServerDownloadFailed($"JetBrains has not published a Kotlin language server newer than {expiredVersion} yet.");
        }

        return ForKotlin(version.ToString(), platform ?? JdkPlatform.Current(), installFolder);
    }

    internal static Version? InstalledKotlinVersion(string home, string installFolder)
    {
        if (Path.GetDirectoryName(home) is { } parent && PathNames.Same(parent, installFolder)
            && Version.TryParse(Path.GetFileName(home), out Version? version))
        {
            return version;
        }

        // A server from another editor can have a non-versioned directory name.
        try
        {
            string? build = File.ReadLines(Path.Combine(home, "build.txt")).FirstOrDefault()?.Trim();
            return build is not null && build.StartsWith("ILS-", StringComparison.Ordinal)
                && Version.TryParse(build.AsSpan(4), out Version? bundled) ? bundled : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static LanguageServerSpec ForKotlin(string version, JdkPlatform platform, string? installFolder)
    {
        (string fileName, string archiveType) = (platform.OperatingSystem, platform.Architecture) switch
        {
            ("linux", "x64") => ($"kotlin-server-{version}.tar.gz", "tar.gz"),
            ("linux", "aarch64") => ($"kotlin-server-{version}-aarch64.tar.gz", "tar.gz"),
            ("macos", "x64") => ($"kotlin-server-{version}.sit", "zip"),
            ("macos", "aarch64") => ($"kotlin-server-{version}-aarch64.sit", "zip"),
            ("windows", "x64") => ($"kotlin-server-{version}.win.zip", "zip"),
            ("windows", "aarch64") => ($"kotlin-server-{version}-aarch64.win.zip", "zip"),
            _ => throw new LanguageServerDownloadFailed(
                $"JetBrains kotlin-lsp has no standalone archive for {platform.OperatingSystem} {platform.Architecture}."),
        };
        Uri? mirror = Mirror("WAYFARER_KOTLIN_LSP_MIRROR");
        Uri root = mirror ?? new Uri($"{KotlinDownloadRoot}{version}/");
        Uri archive = new(root, fileName);
        Uri checksum = new(root, fileName + ".sha256");
        return new LanguageServerSpec(
            Language: "kotlin",
            Name: DisplayName("kotlin"),
            Version: version,
            FileName: fileName,
            ArchiveUri: archive,
            ChecksumUri: checksum,
            ExpectedSha256: null,
            ArchiveType: archiveType,
            InstallFolder: installFolder ?? KotlinServerInstalls.Folder,
            MirrorRoot: mirror);
    }

    private static Uri? Mirror(string variable)
    {
        if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 } raw)
        {
            return null;
        }
        string text = raw.TrimEnd('/') + "/";
        return Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) ? uri : null;
    }
}

/// <summary>Downloads, SHA-256 verifies, and atomically unpacks a language server into Wayfarer's managed folder.
/// Shared by Eclipse JDT LS and JetBrains kotlin-lsp.</summary>
public sealed class LanguageServerDownloader
{
    private const int MaxRedirects = 5;

    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "download.eclipse.org",
        "download.jetbrains.com",
        "download-cdn.jetbrains.com",
    };

    private static readonly Lock RunningSync = new();
    private static readonly Dictionary<string, SharedDownload> Running = new(StringComparer.OrdinalIgnoreCase);

    private readonly HttpClient http;
    private readonly string downloads;

    public LanguageServerDownloader(HttpClient http, string? downloadsFolder = null)
    {
        this.http = http;
        downloads = downloadsFolder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "wayfarer", "downloads");
    }

    /// <summary>Creates an <see cref="HttpClient"/> with automatic redirects disabled so every redirect target is
    /// validated against <see cref="IsAllowedLink"/> before following.</summary>
    public static HttpClient CreateHttpClient()
    {
        SocketsHttpHandler handler = new()
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };
        HttpClient client = new(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WayfarerWanderer");
        return client;
    }

    /// <summary>Whether <paramref name="link"/> points at an expected vendor host or the configured mirror.</summary>
    public static bool IsAllowedLink(Uri link, Uri? mirrorRoot = null)
    {
        bool matchesMirror = mirrorRoot is not null
            && string.Equals(link.Host, mirrorRoot.Host, StringComparison.OrdinalIgnoreCase);
        bool schemeOk = link.Scheme == Uri.UriSchemeHttps
            || (matchesMirror && string.Equals(link.Scheme, mirrorRoot!.Scheme, StringComparison.OrdinalIgnoreCase));
        if (!schemeOk)
        {
            return false;
        }
        if (Hosts.Contains(link.Host) || matchesMirror)
        {
            return true;
        }
        if (Environment.GetEnvironmentVariable("WAYFARER_LSP_HOSTS") is { Length: > 0 } extra)
        {
            foreach (string host in extra.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (string.Equals(link.Host, host, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>Extracts the 64-hex-character SHA-256 digest from an Eclipse or JetBrains <c>.sha256</c> file.</summary>
    public static string? ParseSha256(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        foreach (string token in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Length == 64 && token.All(Uri.IsHexDigit))
            {
                return token.ToLowerInvariant();
            }
        }
        return null;
    }

    /// <summary>The destination folder for <paramref name="spec"/>: <c>&lt;InstallFolder&gt;/&lt;Version&gt;</c>.</summary>
    public static string TargetOf(LanguageServerSpec spec) => Path.Combine(spec.InstallFolder, spec.Version);

    /// <summary>Downloads, verifies, and unpacks <paramref name="spec"/>, returning its installed home directory.
    /// Concurrent callers for the same target share one transfer; cancelling one caller ends only its own wait and
    /// cancels the underlying transfer only once no callers remain.</summary>
    public async Task<string> DownloadAsync(LanguageServerSpec spec, IProgress<LanguageServerDownloadProgress>? progress = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        cancel.ThrowIfCancellationRequested();
        string target = TargetOf(spec);
        SharedDownload shared;
        lock (RunningSync)
        {
            if (!Running.TryGetValue(target, out shared!) || shared.Task.IsCompleted)
            {
                shared = new SharedDownload();
                Running[target] = shared;
                shared.Task = Task.Run(() => DownloadCoreAsync(spec, target, shared, shared.Cts.Token), CancellationToken.None);
                _ = shared.Task.ContinueWith(_ =>
                {
                    lock (RunningSync)
                    {
                        if (Running.TryGetValue(target, out SharedDownload? current) && ReferenceEquals(current, shared))
                        {
                            Running.Remove(target);
                        }
                    }
                    shared.Cts.Dispose();
                }, TaskScheduler.Default);
            }
            shared.AddWaiter(progress);
        }
        try
        {
            return await shared.Task.WaitAsync(cancel).ConfigureAwait(false);
        }
        finally
        {
            bool cancelTransfer = false;
            lock (RunningSync)
            {
                cancelTransfer = shared.RemoveWaiter(progress) && !shared.Task.IsCompleted;
                // A retry must start a fresh transfer while this one winds down under the install lock.
                if (cancelTransfer) Running.Remove(target);
            }
            if (cancelTransfer)
            {
                try { shared.Cts.Cancel(); } catch (ObjectDisposedException) { }
            }
        }
    }

    private async Task<string> DownloadCoreAsync(LanguageServerSpec spec, string target, IProgress<LanguageServerDownloadProgress>? progress, CancellationToken cancel)
    {
        if (!IsAllowedLink(spec.ArchiveUri, spec.MirrorRoot))
        {
            throw new LanguageServerDownloadFailed(
                $"{spec.Name}'s link is on {spec.ArchiveUri.Host}, which is not an allowed host. Nothing was downloaded.");
        }
        string staging = Path.Combine(spec.InstallFolder, ".stage-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(downloads);
            Directory.CreateDirectory(spec.InstallFolder);
            string key = $"{spec.Language}-{spec.Version}";
            string part = Path.Combine(downloads, Safe(key) + ".part");
            await using FileStream held = await LockAsync(Path.Combine(downloads, Safe(key) + ".lock"), cancel).ConfigureAwait(false);
            try
            {
                if (IsValidInstall(spec.Language, target))
                {
                    return target;
                }
                if (Directory.Exists(target) || File.Exists(target))
                {
                    TryDeleteFolder(target);
                }
                string? expectedSha256 = spec.ExpectedSha256;
                if (expectedSha256 is null && spec.ChecksumUri is { } checksumUri)
                {
                    if (!IsAllowedLink(checksumUri, spec.MirrorRoot))
                    {
                        throw new LanguageServerDownloadFailed(
                            $"{spec.Name}'s checksum link is on {checksumUri.Host}, which is not an allowed host. Nothing was downloaded.");
                    }
                    progress?.Report(new LanguageServerDownloadProgress(0, 0, "Checking checksum"));
                    expectedSha256 = await FetchSha256Async(checksumUri, spec.MirrorRoot, spec.Name, cancel).ConfigureAwait(false);
                }
                long size = await FetchAsync(spec.ArchiveUri, spec.MirrorRoot, spec.Name, part, expectedSha256, progress, cancel).ConfigureAwait(false);
                progress?.Report(new LanguageServerDownloadProgress(size, size, "Unpacking"));
                Directory.CreateDirectory(staging);
                try
                {
                    JdkDownloader.Unpack(part, spec.ArchiveType, staging, cancel);
                }
                catch (JdkDownloadFailed unpackFailed)
                {
                    throw new LanguageServerDownloadFailed(unpackFailed.Message, unpackFailed);
                }
                string top = FindInstallRoot(spec.Language, staging)
                    ?? throw new LanguageServerDownloadFailed(
                        $"{spec.FileName} did not contain a valid {spec.Name} installation.");
                EnsureExecutable(spec.Language, top);
                Directory.Move(top, target);
                return target;
            }
            finally
            {
                // Always clean up partial archives while the lock is held, whether the transfer succeeded, failed, or was cancelled.
                TryDelete(part);
                TryDeleteFolder(staging);
            }
        }
        catch (Exception failed) when (failed is not LanguageServerDownloadFailed and not OperationCanceledException)
        {
            throw new LanguageServerDownloadFailed($"{spec.Name} could not be downloaded: {failed.Message}", failed);
        }
    }

    private async Task<HttpResponseMessage> GetWithValidatedRedirectsAsync(Uri uri, Uri? mirrorRoot, string name,
        HttpCompletionOption completionOption, CancellationToken cancel)
    {
        Uri current = uri;
        for (int hops = 0; hops <= MaxRedirects; hops++)
        {
            if (!IsAllowedLink(current, mirrorRoot))
            {
                throw new LanguageServerDownloadFailed(
                    $"{name} redirected to {current.Host}, which is not an allowed host. Nothing was downloaded.");
            }
            HttpResponseMessage response = await http.GetAsync(current, completionOption, cancel).ConfigureAwait(false);
            if (response.RequestMessage?.RequestUri is { } resolved && !IsAllowedLink(resolved, mirrorRoot))
            {
                response.Dispose();
                throw new LanguageServerDownloadFailed(
                    $"{name} redirected to {resolved.Host}, which is not an allowed host. Nothing was downloaded.");
            }
            if (IsRedirect(response.StatusCode))
            {
                Uri? location = response.Headers.Location;
                response.Dispose();
                if (location is null)
                {
                    throw new LanguageServerDownloadFailed($"{current.Host} returned a redirect with no Location header for {name}.");
                }
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }
            return response;
        }
        throw new LanguageServerDownloadFailed($"{name} redirected too many times (more than {MaxRedirects}).");
    }

    private static bool IsRedirect(HttpStatusCode status) => status is
        HttpStatusCode.MovedPermanently or
        HttpStatusCode.Found or
        HttpStatusCode.SeeOther or
        HttpStatusCode.TemporaryRedirect or
        HttpStatusCode.PermanentRedirect;

    private async Task<string> FetchSha256Async(Uri checksumUri, Uri? mirrorRoot, string name, CancellationToken cancel)
    {
        using HttpResponseMessage response = await GetWithValidatedRedirectsAsync(checksumUri, mirrorRoot, $"{name}'s SHA-256 checksum", HttpCompletionOption.ResponseContentRead, cancel).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new LanguageServerDownloadFailed(
                $"{checksumUri.Host} answered {(int)response.StatusCode} {response.ReasonPhrase} for {name}'s SHA-256 checksum.");
        }
        string text = await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
        return ParseSha256(text)
            ?? throw new LanguageServerDownloadFailed($"{name}'s SHA-256 checksum file did not contain a valid SHA-256 hash.");
    }

    private async Task<long> FetchAsync(Uri uri, Uri? mirrorRoot, string name, string part, string? expectedSha256,
        IProgress<LanguageServerDownloadProgress>? progress, CancellationToken cancel)
    {
        using HttpResponseMessage response = await GetWithValidatedRedirectsAsync(uri, mirrorRoot, name, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new LanguageServerDownloadFailed(
                $"{uri.Host} answered {(int)response.StatusCode} {response.ReasonPhrase} for {name}.");
        }
        long total = response.Content.Headers.ContentLength ?? 0;
        long received = 0;
        using IncrementalHash sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (Stream body = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false))
        await using (FileStream file = new(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            byte[] buffer = new byte[81920];
            int read;
            var reporting = System.Diagnostics.Stopwatch.StartNew();
            while ((read = await body.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                sha.AppendData(buffer, 0, read);
                received += read;
                if (received == read || received == total || reporting.ElapsedMilliseconds >= 150)
                {
                    progress?.Report(new LanguageServerDownloadProgress(received, total, "Downloading"));
                    reporting.Restart();
                }
            }
            if (total > 0 && received < total)
            {
                throw new LanguageServerDownloadFailed($"The download ended after {received} of {total} bytes. Try again.");
            }
        }
        string actual = Convert.ToHexStringLower(sha.GetHashAndReset());
        if (expectedSha256 is not null && !string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new LanguageServerDownloadFailed(
                $"The downloaded archive's SHA-256 is {actual}, expected {expectedSha256}. It was deleted.");
        }
        return received;
    }

    private static bool IsValidInstall(string language, string folder) => language switch
    {
        "java" => JdtlsInstalls.IsInstall(folder),
        "kotlin" => KotlinServerInstalls.IsInstall(folder),
        _ => false,
    };

    private static string? FindInstallRoot(string language, string staging)
    {
        if (IsValidInstall(language, staging))
        {
            return staging;
        }
        foreach (string child in Directory.EnumerateDirectories(staging))
        {
            if (IsValidInstall(language, child))
            {
                return child;
            }
            foreach (string grandChild in Directory.EnumerateDirectories(child))
            {
                if (IsValidInstall(language, grandChild))
                {
                    return grandChild;
                }
            }
        }
        return null;
    }

    private static void EnsureExecutable(string language, string root)
    {
        if (OperatingSystem.IsWindows() || language != "kotlin")
        {
            return;
        }
        string launcher = KotlinServerInstalls.Launcher(root);
        if (File.Exists(launcher))
        {
            UnixFileMode mode = File.GetUnixFileMode(launcher);
            File.SetUnixFileMode(launcher, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
    }

    private static async Task<FileStream> LockAsync(string path, CancellationToken cancel)
    {
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException)
            {
                await Task.Delay(100, cancel).ConfigureAwait(false);
            }
        }
    }

    private static string Safe(string value) =>
        string.Concat(value.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_'));

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteFolder(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class SharedDownload : IProgress<LanguageServerDownloadProgress>
    {
        private readonly Lock listenersSync = new();
        private readonly List<IProgress<LanguageServerDownloadProgress>> listeners = [];
        private int waiters;

        public CancellationTokenSource Cts { get; } = new();
        public Task<string> Task { get; set; } = null!;

        public void AddWaiter(IProgress<LanguageServerDownloadProgress>? progress)
        {
            waiters++;
            if (progress is not null)
            {
                lock (listenersSync) { listeners.Add(progress); }
            }
        }

        public bool RemoveWaiter(IProgress<LanguageServerDownloadProgress>? progress)
        {
            if (progress is not null)
            {
                lock (listenersSync) { listeners.Remove(progress); }
            }
            return --waiters <= 0;
        }

        public void Report(LanguageServerDownloadProgress value)
        {
            IProgress<LanguageServerDownloadProgress>[] snapshot;
            lock (listenersSync) { snapshot = [.. listeners]; }
            foreach (IProgress<LanguageServerDownloadProgress> listener in snapshot)
            {
                listener.Report(value);
            }
        }
    }
}
