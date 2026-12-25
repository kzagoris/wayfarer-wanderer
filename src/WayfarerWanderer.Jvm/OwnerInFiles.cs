using System.Text.Encodings.Web;
using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// How a file that is kept says whose build a module or task is of: by the build's folder from the opened one, with forward slashes
/// (<c>.</c> for the opened folder's own), and its build system. Never by a full path, so that a move of the opened folder changes nothing.
/// What a file says is no authority: it is looked for among the owners there are (<see cref="SelectionOwners"/>), and never on the disk.
/// </summary>
public static class OwnerInFiles
{
    /// <summary>What the opened folder's own build is called in a file.</summary>
    public const string Own = ".";

    /// <summary>An opened folder as owners are told by it: canonical, as their folders are.</summary>
    public static string Opened(string folder) => LinkAdmission.Folder(folder);

    private static readonly JsonSerializerOptions AsTheyAre = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Whether an owner is a build linked in the opened folder, and not that folder's own.</summary>
    /// <param name="owner">The owner.</param>
    /// <param name="opened">The canonical opened folder.</param>
    public static bool IsLink(JvmOwnerKey owner, string opened)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return !PathNames.Same(owner.Root, opened);
    }

    /// <summary>Where an owner lies in the opened folder, as a file says it.</summary>
    /// <exception cref="ArgumentException">It does not lie there, so it is no owner in this folder.</exception>
    public static string Folder(JvmOwnerKey owner, string opened) => !IsLink(owner, opened) ? Own
        : PathNames.IsUnder(owner.Root, opened) ? PathNames.Route(owner.Root, opened)
        : throw new ArgumentException("The build is not inside the opened folder, so nothing of it is kept there.", nameof(owner));

    /// <summary>An owner as a file has it.</summary>
    /// <param name="owner">The owner.</param>
    /// <param name="opened">The canonical opened folder.</param>
    /// <param name="module">The module's plain id, where the file's own <c>module</c> has other words; null for none.</param>
    public static JsonElement Entry(JvmOwnerKey owner, string opened, string? module = null)
    {
        Dictionary<string, string> entry = new() { ["folder"] = Folder(owner, opened), ["buildSystem"] = LinkedBuildRegistry.Word(owner.System) };
        if (module is not null)
        {
            entry["module"] = module;
        }
        return JsonSerializer.SerializeToElement(entry, AsTheyAre);
    }

    /// <summary>The owner a file names, or why that is none. Its key has no entry file, which a file does not say: owners are compared
    /// by <see cref="SelectionOwners.Same"/>. A folder that is not inside the opened one is refused by its name alone.</summary>
    public static (JvmOwnerKey? Owner, string? Module, string? Problem) Read(JsonElement entry, string opened)
    {
        if (LinkedBuildRegistry.Text(entry, "folder") is not { } folder)
        {
            return (null, null, "The configuration does not say which folder's build it is of, so it is not run. Choose it again.");
        }
        if (Inside(folder, opened) is not { } root)
        {
            return (null, null, $"The configuration names a build in {LinkAdmission.Shown(folder)}, which is not a folder inside the opened one, so it is not run. Choose it again.");
        }
        return LinkedBuildRegistry.SystemOf(LinkedBuildRegistry.Text(entry, "buildSystem")) is not { } system
            ? (null, null, $"The configuration names a build in {LinkAdmission.Shown(folder)} of a build system that is not known here, so it is not run. Choose it again.")
            : (new(system, root, string.Empty), LinkedBuildRegistry.Text(entry, "module"), null);
    }

    /// <summary>The full path of a folder a file names from the opened one; null where it is written as no such folder is.</summary>
    private static string? Inside(string folder, string opened)
    {
        if (folder == Own)
        {
            return opened;
        }
        if (Path.IsPathRooted(folder) || PathNames.Slashed(folder).Split('/').Any(name => name.Trim(' ', '.').Length == 0))
        {
            return null;
        }
        // The system may still read a name in it as another place (a device's).
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Join(opened, folder)));
        return root.StartsWith(Path.EndsInDirectorySeparator(opened) ? opened : opened + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? root : null;
    }
}
