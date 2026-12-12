using System.Xml;
using System.Xml.Linq;

namespace WayfarerWanderer.Jvm;

/// <summary>Which Java formatter JDT LS lays Java out with: Wayfarer's IntelliJ IDEA profile, Eclipse's built-in
/// one, or a profile in an Eclipse formatter XML file the person picked.</summary>
public enum JavaFormatterChoice
{
    IntelliJ,
    Eclipse,
    File,
}

/// <summary>The Java formatter choice as one value: the choice, the XML file it reads where the choice is
/// <see cref="JavaFormatterChoice.File"/>, and the profile named in it where the file has several.</summary>
public sealed record JavaFormatterSelection(JavaFormatterChoice Choice, string? File, string? Profile);

/// <summary>An Eclipse formatter XML file as JDT LS reads it: the profile names it carries, and why a file, or a
/// profile named for it, will not do. A file that cannot be read is refused here rather than handed to the server
/// to fail on later.</summary>
public static class JavaFormatterFiles
{
    /// <summary>The absolute path of <paramref name="path"/> (a relative one against <paramref name="root"/>
    /// where the window gave one, else the working folder).</summary>
    public static string FullPath(string path, string? root = null) =>
        Path.IsPathRooted(path) ? Path.GetFullPath(path)
        : Path.GetFullPath(root is { Length: > 0 } ? Path.Combine(root, path) : path);

    /// <summary>The profile names <paramref name="path"/> carries, or why it has none that can be read: missing,
    /// not XML, or no formatter profile in it.</summary>
    public static bool TryProfiles(string? path, string? root, out IReadOnlyList<string> profiles, out string why)
    {
        profiles = [];
        if (string.IsNullOrWhiteSpace(path))
        {
            why = "no file is named: choose an Eclipse formatter XML file";
            return false;
        }
        string full = FullPath(path.Trim(), root);
        if (!File.Exists(full))
        {
            why = $"the file {full} was not found";
            return false;
        }
        try
        {
            XmlReaderSettings settings = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using FileStream stream = File.OpenRead(full);
            using XmlReader reader = XmlReader.Create(stream, settings);
            XDocument document = XDocument.Load(reader);
            List<string> names = [];
            foreach (XElement profile in document.Descendants("profile"))
            {
                string? kind = profile.Attribute("kind")?.Value;
                if (kind is not null && kind != "CodeFormatterProfile")
                {
                    continue;
                }
                if (profile.Attribute("name")?.Value is { Length: > 0 } name && !names.Contains(name, StringComparer.Ordinal))
                {
                    names.Add(name);
                }
            }
            if (names.Count == 0)
            {
                why = $"{full} holds no Eclipse formatter profile";
                return false;
            }
            profiles = names;
            why = string.Empty;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException or InvalidOperationException)
        {
            why = $"{full} is not a readable Eclipse formatter XML file: {error.Message}";
            return false;
        }
    }

    /// <summary>The profile a file choice comes to: the one named where the file has several (and where one is
    /// named), the file's only one where it has one; or why it cannot be settled.</summary>
    public static bool TryResolveProfile(string? path, string? profile, string? root, out string? resolved, out string why)
    {
        resolved = null;
        if (!TryProfiles(path, root, out IReadOnlyList<string> profiles, out why))
        {
            return false;
        }
        string wanted = profile?.Trim() ?? string.Empty;
        if (wanted.Length > 0)
        {
            if (!profiles.Contains(wanted, StringComparer.Ordinal))
            {
                why = $"{FullPath(path!.Trim(), root)} has no profile named \"{wanted}\" (it has {string.Join(", ", profiles.Select(p => $"\"{p}\""))})";
                return false;
            }
            resolved = wanted;
            why = string.Empty;
            return true;
        }
        if (profiles.Count > 1)
        {
            why = $"{FullPath(path!.Trim(), root)} has several profiles ({string.Join(", ", profiles.Select(p => $"\"{p}\""))}): name the one to use";
            return false;
        }
        resolved = profiles[0];
        why = string.Empty;
        return true;
    }

    /// <summary>Why a formatter choice will not do as it stands, naming the file or profile at fault; null where
    /// it will: a file choice whose file is gone or unreadable, or whose profile cannot be settled.</summary>
    public static string? WhyNot(JavaFormatterSelection selection, string? root = null) =>
        selection.Choice != JavaFormatterChoice.File ? null
        : TryResolveProfile(selection.File, selection.Profile, root, out _, out string why) ? null
        : why;
}
