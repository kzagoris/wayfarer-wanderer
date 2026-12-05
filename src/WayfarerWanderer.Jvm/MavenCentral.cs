using System.Text.Json;
using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>An artifact Maven Central's search found: its group, its name and its newest version.</summary>
public sealed record MavenArtifact(string Group, string Artifact, string Latest)
{
    public string Coordinates(string version) => $"{Group}:{Artifact}:{version}";
}

/// <summary>Maven Central could not be asked, or did not answer as its search does.</summary>
public sealed class MavenSearchFailed(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Maven Central, as Add Library from Maven asks it: its search for artifacts by words (<c>jackson databind</c>) or by
/// <c>group:artifact</c>, the versions of one artifact newest first, and a jar of one version (its sources, its
/// Javadoc) fetched into the local repository where IntelliJ and the import look for it.
/// </summary>
public sealed partial class MavenCentral(HttpClient http, string search = MavenCentral.Search, string repository = MavenCentral.Repository)
{
    public const string Search = "https://search.maven.org/solrsearch/select";
    public const string Repository = "https://repo.maven.apache.org/maven2/";

    /// <summary>Up to <paramref name="rows"/> artifacts the words find, best match first.</summary>
    public async Task<IReadOnlyList<MavenArtifact>> SearchAsync(string words, int rows = 20, CancellationToken cancellation = default)
    {
        string query = words.Trim();
        if (query.Length == 0)
        {
            return [];
        }
        string[] parts = query.Split(':');
        string q = parts.Length >= 2 && parts[0].Length > 0 && parts[1].Length > 0
            ? $"g:\"{parts[0]}\" AND a:\"{parts[1]}\""
            : query;
        using JsonDocument answer = await AskAsync($"q={Uri.EscapeDataString(q)}&rows={rows}&wt=json", cancellation);
        List<MavenArtifact> found = [];
        foreach (JsonElement doc in Docs(answer))
        {
            if (Text(doc, "g") is { } group && Text(doc, "a") is { } artifact && Text(doc, "latestVersion") is { } latest)
            {
                found.Add(new MavenArtifact(group, artifact, latest));
            }
        }
        return found;
    }

    /// <summary>The versions of one artifact, newest first.</summary>
    public async Task<IReadOnlyList<string>> VersionsAsync(string group, string artifact, int rows = 100, CancellationToken cancellation = default)
    {
        string q = $"g:\"{group}\" AND a:\"{artifact}\"";
        using JsonDocument answer = await AskAsync($"q={Uri.EscapeDataString(q)}&core=gav&rows={rows}&wt=json", cancellation);
        return [.. Docs(answer)
            .Select(doc => (Version: Text(doc, "v"), Time: doc.TryGetProperty("timestamp", out JsonElement t) && t.TryGetInt64(out long ms) ? ms : 0))
            .Where(v => v.Version is not null)
            .OrderByDescending(v => v.Time)
            .Select(v => v.Version!)
            .Distinct()];
    }

    /// <summary>Fetches <c>artifact-version-classifier.jar</c> into <paramref name="local"/> (the local repository's
    /// layout), unless it is there already; its path. Throws <see cref="MavenSearchFailed"/> when Maven Central has none.</summary>
    public async Task<string> FetchAsync(string coordinates, string classifier, string local, CancellationToken cancellation = default)
    {
        BuildDependencyEdits.Coordinates parsed = BuildDependencyEdits.ParseCoordinates(coordinates);
        string safeClassifier = BuildDependencyEdits.ValidateClassifier(classifier);
        string relative = $"{parsed.Group.Replace('.', '/')}/{parsed.Artifact}/{parsed.Version}/{parsed.Artifact}-{parsed.Version}-{safeClassifier}.jar";
        string canonicalLocal = PathNames.Canonical(local);
        string file = Path.GetFullPath(Path.Combine(canonicalLocal, relative.Replace('/', Path.DirectorySeparatorChar)));
        EnsureWithinRepository(file, canonicalLocal);
        if (File.Exists(file))
        {
            EnsureWithinRepository(PathNames.Canonical(file), canonicalLocal);
            return file;
        }
        string? part = null;
        try
        {
            using HttpResponseMessage response = await http.GetAsync(repository + relative, HttpCompletionOption.ResponseHeadersRead, cancellation);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                throw new MavenSearchFailed($"{coordinates} has no {safeClassifier} jar on Maven Central.");
            }
            response.EnsureSuccessStatusCode();
            string directory = Path.GetDirectoryName(file)!;
            Directory.CreateDirectory(directory);
            string canonicalDir = PathNames.Canonical(directory);
            EnsureWithinRepository(canonicalDir, canonicalLocal);
            string canonicalTarget = Path.Combine(canonicalDir, Path.GetFileName(file));
            EnsureWithinRepository(canonicalTarget, canonicalLocal);
            part = Path.Combine(canonicalDir, $"{Path.GetFileName(file)}.{Guid.NewGuid():N}.part");
            await using (FileStream output = new(part, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await response.Content.CopyToAsync(output, cancellation);
            }
            File.Move(part, canonicalTarget, overwrite: true);
            part = null;
            return canonicalTarget;
        }
        catch (HttpRequestException unreachable)
        {
            throw new MavenSearchFailed($"Maven Central could not be reached: {unreachable.Message}", unreachable);
        }
        finally
        {
            if (part is not null)
            {
                try { File.Delete(part); } catch (IOException) { }
            }
        }
    }

    private static void EnsureWithinRepository(string path, string canonicalLocal)
    {
        string check = File.Exists(path) || Directory.Exists(path) ? PathNames.Canonical(path) : ExistingAncestorCanonical(path);
        if (!PathNames.Within(check, canonicalLocal))
        {
            throw new InvalidOperationException($"Refusing Maven cache path '{path}' outside '{canonicalLocal}'.");
        }
    }

    private static string ExistingAncestorCanonical(string path)
    {
        string? current = Path.GetFullPath(path);
        while (current is not null && !File.Exists(current) && !Directory.Exists(current))
        {
            current = Path.GetDirectoryName(current);
        }
        return current is null ? Path.GetFullPath(path) : PathNames.Canonical(current);
    }

    /// <summary>This machine's local Maven repository: <c>localRepository</c> in <c>~/.m2/settings.xml</c>, else
    /// <c>~/.m2/repository</c>, as the import takes it.</summary>
    public static string LocalRepository(string? home = null)
    {
        string user = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string m2 = Path.Combine(user, ".m2");
        string settings = Path.Combine(m2, "settings.xml");
        if (File.Exists(settings))
        {
            try
            {
                string raw = XmlComments().Replace(File.ReadAllText(settings), string.Empty);
                if (LocalSetting().Match(raw) is { Success: true } set)
                {
                    return Path.GetFullPath(set.Groups[1].Value.Replace("${user.home}", user, StringComparison.Ordinal));
                }
            }
            catch (IOException)
            {
                // Unreadable settings: the default.
            }
        }
        return Path.Combine(m2, "repository");
    }

    private async Task<JsonDocument> AskAsync(string query, CancellationToken cancellation)
    {
        try
        {
            using HttpResponseMessage response = await http.GetAsync($"{search}?{query}", cancellation);
            response.EnsureSuccessStatusCode();
            await using Stream body = await response.Content.ReadAsStreamAsync(cancellation);
            return await JsonDocument.ParseAsync(body, cancellationToken: cancellation);
        }
        catch (HttpRequestException unreachable)
        {
            throw new MavenSearchFailed($"Maven Central's search could not be reached: {unreachable.Message}", unreachable);
        }
        catch (JsonException garbled)
        {
            throw new MavenSearchFailed("Maven Central's search answered with something other than its results.", garbled);
        }
        catch (TaskCanceledException slow) when (!cancellation.IsCancellationRequested)
        {
            throw new MavenSearchFailed("Maven Central's search did not answer in time.", slow);
        }
    }

    private static IEnumerable<JsonElement> Docs(JsonDocument answer) =>
        answer.RootElement.TryGetProperty("response", out JsonElement response) && response.TryGetProperty("docs", out JsonElement docs) && docs.ValueKind == JsonValueKind.Array
            ? docs.EnumerateArray()
            : [];

    private static string? Text(JsonElement doc, string name) =>
        doc.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex XmlComments();

    [GeneratedRegex(@"<localRepository>\s*([^<]+?)\s*</localRepository>")]
    private static partial Regex LocalSetting();
}
