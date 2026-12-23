using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>The folder one session's <c>workspace.json</c> lies in: made by it, new, in a folder of the user's own that has nothing to do with the
/// project, and removed by it. It is <c>PARENT/PID-ID/model</c>, and beside <c>model</c> the copies of the workspace that is to be put back (<see cref="Kept"/>) and of the one there (<see cref="Next"/>), and a file that says which folder it is of, held open for as
/// long as the session lives: that tells one that lives from one that died, whatever process has its number now.
/// <para>Nothing is ever removed with all that is in it: the files an export writes are, by their names, and then the folders where that left them
/// empty. So whatever another put there stays, and the folder with it.</para></summary>
internal sealed partial class KotlinExportFolder : IDisposable
{
    public const string FileName = "workspace.json";

    private const string ModelName = "model", OwnerName = "owner", KeptName = "kept.json", NextName = "next.json";

    private readonly string root, own;
    private readonly FileStream held;

    /// <summary>Where the folders are kept when nothing else is said.</summary>
    public static string DefaultParent() => Path.Combine(UserTemporary.Folder(), "wayfarer-kotlin-models-" + HelperFolders.UserMark());

    /// <summary>Makes the folder, and removes those there that a session which died left.</summary>
    /// <param name="project">The project's folder. The parent is neither it, nor in it, nor a folder it is in: <see cref="InvalidOperationException"/>
    /// otherwise, before anything is made.</param>
    /// <param name="parent">Where to make it; <see cref="DefaultParent"/> when null. An <see cref="IOException"/> where it is a link or cannot be the user's own.</param>
    public KotlinExportFolder(string project, string? parent = null)
    {
        root = PathNames.Canonical(project);
        string given = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent ?? DefaultParent())), kept = PathNames.Canonical(given);
        if (Overlaps(kept)) throw new InvalidOperationException(InProject);
        if (IsLink(given)) throw new IOException("The folder for the Kotlin server's workspaces is a link, which another may have made.");
        UserTemporary.Own(kept);
        // Made a link, or below one, since it was looked at.
        if (!PathNames.Same(PathNames.Canonical(kept), kept)) throw new IOException("The folder for the Kotlin server's workspaces became a link as it was made.");
        Sweep(kept);
        string name = string.Create(CultureInfo.InvariantCulture, $"{Environment.ProcessId}-{Guid.NewGuid():N}");
        own = Path.Combine(kept, name);
        if (Path.Exists(own)) throw new IOException("The folder for the Kotlin server's workspace is there already.");
        UserTemporary.Own(own);
        // Only one can make the file: a folder that another made at the same moment, by the same name, is the other's.
        held = new(Path.Combine(own, OwnerName), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Folder = Path.Combine(own, ModelName);
        try
        {
            held.Write(Mark(name));
            held.Flush();
            UserTemporary.Own(Folder);
            if (WhyNot() is { } why) throw new IOException(why);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public const string InProject = "The folder for the Kotlin server's workspace is in the project or around it, where nothing is written.";

    /// <summary>The folder the server is told of, which has <see cref="FileName"/> alone.</summary>
    public string Folder { get; }

    /// <summary>Where a copy of the file is kept that is to be put back: beside the server's folder, not in it.</summary>
    public string Kept => Path.Combine(own, KeptName);

    /// <summary>Where a copy is written of what is put in the file, with it: it becomes <see cref="Kept"/> once a server took that.</summary>
    public string Next => Path.Combine(own, NextName);

    /// <summary>Why nothing may be written to the folder now: it is no longer the one that was made. Null where it may.</summary>
    public string? WhyNot()
    {
        string now = PathNames.Canonical(Folder);
        return Overlaps(now) ? InProject : !PathNames.Same(now, Folder) || !Directory.Exists(Folder) ? "The folder for the Kotlin server's workspace is not the one that was made for it." : null;
    }

    private bool Overlaps(string folder) => PathNames.Within(folder, root) || PathNames.Within(root, folder);

    /// <summary>Removes the folder where it is still the one that was made. What is held, or is another's, is left: the next export's sweep takes the
    /// first, and nothing the second. May be asked again.</summary>
    public void Dispose()
    {
        held.Dispose();
        try
        {
            using (FileStream owner = new(Path.Combine(own, OwnerName), FileMode.Open, FileAccess.Read, FileShare.None))
                if (IsLink(own) || !IsMarked(owner, Path.GetFileName(own))) return;
            Remove(own);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The server reads the file, or a write that is ending holds its own.
        }
    }

    /// <summary>Removes the folders in <paramref name="kept"/> that the exports of sessions which died left, and touches nothing else there.</summary>
    internal static void Sweep(string kept)
    {
        foreach (string left in Directory.EnumerateDirectories(kept))
        {
            string name = Path.GetFileName(left);
            if (!MadeName().IsMatch(name) || IsLink(left)) continue;
            try
            {
                // One that lives holds it.
                using (FileStream owner = new(Path.Combine(left, OwnerName), FileMode.Open, FileAccess.Read, FileShare.None))
                    if (!IsMarked(owner, name)) continue;
                Remove(left);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // It is no export's, or it is held.
            }
        }
    }

    /// <summary>Removes what an export makes of a folder, the file that says whose it is last: a folder that could not be removed whole is found again.</summary>
    private static void Remove(string folder)
    {
        string model = Path.Combine(folder, ModelName);
        if (IsLink(model)) return;
        if (Directory.Exists(model))
        {
            foreach (string file in Directory.EnumerateFiles(model).Where(file => Path.GetFileName(file) == FileName || Unfinished().IsMatch(Path.GetFileName(file)))) File.Delete(file);
            Directory.Delete(model);
        }
        if (Directory.EnumerateFileSystemEntries(folder).Any(entry => Path.GetFileName(entry) is not (OwnerName or KeptName or NextName))) return;
        File.Delete(Path.Combine(folder, KeptName));
        File.Delete(Path.Combine(folder, NextName));
        File.Delete(Path.Combine(folder, OwnerName));
        Directory.Delete(folder);
    }

    private static byte[] Mark(string name) => Encoding.UTF8.GetBytes($"Wayfarer's workspace for the Kotlin server: {name}\n");

    private static bool IsMarked(FileStream owner, string name)
    {
        byte[] mark = Mark(name), said = new byte[mark.Length];
        return owner.Length == mark.Length && owner.ReadAtLeast(said, said.Length, throwOnEndOfStream: false) == said.Length && said.AsSpan().SequenceEqual(mark);
    }

    private static bool IsLink(string folder) => new DirectoryInfo(folder) is { Exists: true } there && there.Attributes.HasFlag(FileAttributes.ReparsePoint) || new FileInfo(folder).LinkTarget is not null;

    [GeneratedRegex(@"^\d+-[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex MadeName();

    /// <summary>What <see cref="AtomicFile"/> calls a file it has not finished.</summary>
    [GeneratedRegex(@"^[0-9a-f]{32}\.tmp$", RegexOptions.CultureInvariant)]
    private static partial Regex Unfinished();
}
