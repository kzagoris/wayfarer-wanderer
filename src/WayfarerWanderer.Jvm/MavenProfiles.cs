using System.Xml;
using System.Xml.Linq;

namespace WayfarerWanderer.Jvm;

/// <summary>A profile the project's POMs declare: whether it is active, and what <c>.wayfarer/project.json</c> says of it, null
/// where it leaves the profile to Maven's own activation.</summary>
public sealed record MavenProfile(string Id, bool Active, bool? Chosen);

/// <summary>The Maven profiles of a project, and those chosen for it beyond Maven's own activation: kept in the project's file
/// (<see cref="ProjectJdk.MavenProfiles"/>), which import, Build, Test and Run all read. Keycloak keeps whole modules in
/// profiles that are off.</summary>
public static class MavenProfiles
{
    /// <summary>Every profile the modules' POMs and their parents' in the project declare, by name.</summary>
    public static IReadOnlyList<MavenProfile> Of(string root, WorkspaceSnapshot? snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        SortedSet<string> ids = new(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in (snapshot?.Modules.Select(module => Path.GetFullPath(module.Root)) ?? []).Prepend(Path.GetFullPath(root)).Distinct(Passenger.Core.PathNames.Comparer))
        {
            foreach (string id in Declared(Path.Combine(folder, "pom.xml"))) ids.Add(id);
        }
        HashSet<string> active = [.. snapshot?.Modules.SelectMany(module => module.ActiveProfiles) ?? []];
        Dictionary<string, bool> chosen = [];
        foreach (string entry in ProjectJdk.MavenProfiles(root)) chosen[entry.TrimStart('-', '!', '+')] = entry[0] is not ('-' or '!');
        ids.UnionWith(chosen.Keys);
        return [.. ids.Select(id => new MavenProfile(id, chosen.TryGetValue(id, out bool asked) ? asked : active.Contains(id), chosen.TryGetValue(id, out bool said) ? said : null))];
    }

    /// <summary>Has the project ask for a profile on or off. One chosen before goes back to Maven's own activation.</summary>
    public static void Choose(string root, MavenProfile profile, bool active)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (active == profile.Active) return;
        List<string> entries = [.. ProjectJdk.MavenProfiles(root).Where(entry => entry.TrimStart('-', '!', '+') != profile.Id)];
        if (profile.Chosen is null) entries.Add(active ? profile.Id : "-" + profile.Id);
        ProjectJdk.WriteMavenProfiles(root, entries);
    }

    private static IEnumerable<string> Declared(string pom)
    {
        try
        {
            if (!File.Exists(pom)) return [];
            using XmlReader reader = XmlReader.Create(pom, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            XElement? project = XDocument.Load(reader).Root;
            return project is null ? [] : [.. project.Elements().Where(element => element.Name.LocalName == "profiles").Elements()
                .Select(element => element.Elements().FirstOrDefault(child => child.Name.LocalName == "id")?.Value.Trim()).OfType<string>().Where(id => id.Length > 0)];
        }
        catch (Exception unreadable) when (unreadable is XmlException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
