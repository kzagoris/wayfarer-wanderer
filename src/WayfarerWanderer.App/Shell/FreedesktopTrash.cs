// From Passenger 873631443 src/Passenger.App/FreedesktopTrash.cs, MIT (notices/Passenger/LICENSE): with the Trash's names,
// which upstream keeps in Passenger.Workspace's IgnoredFolders, and the one question whether a path is in a drive's Trash,
// asked at a mount's top alone where upstream passes over the names wherever they are. An administrator's .Trash is taken
// only where root or the person owns it, which upstream does not ask.
using System.Globalization;
using System.Runtime.Versioning;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell;

/// <summary>freedesktop.org's Trash (its Trash Specification, 1.0) as Linux's file managers keep it, each drive its own, so
/// an item is renamed into one at once however much it holds: the home Trash in the person's data folder takes what lies on
/// the same mount, and any other mount keeps one at its top, in the .Trash an administrator made there or else the person's
/// own .Trash-UID. Where a mount takes neither (its top not the person's to write in, a share), the item is carried to the
/// home Trash. It goes in files/ under a name of its own, beside a record in info/ of where it was and when it went, from
/// which a file manager puts it back.</summary>
public static class FreedesktopTrash
{
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>The Trash an administrator makes at the top of a drive on Linux, with a folder in it for each user.</summary>
    public const string SharedTrash = ".Trash";

    /// <summary>The person's own Trash at the top of a drive on Linux but their home's; null on every other system.</summary>
    public static readonly string? OwnTrash = OperatingSystem.IsLinux() ? OwnName(Libc.EffectiveUserId()) : null;

    /// <summary>How long an answer of <see cref="IsMountTop"/> stands: one walk or status asks it of one folder many times.</summary>
    private const long AnswerStands = 2000;

    /// <summary>The folder <see cref="IsMountTop"/> was last asked of, its answer, and when.</summary>
    private static MountAnswer? answered;

    /// <summary>The home Trash in place of the person's, for a test. The process's, as the home Trash is every window's.</summary>
    public static string? Home { get; set; }

    /// <summary>Moves an item to the Trash of the mount it lies on, else to the home Trash: where it went. What the system
    /// refuses is an IOException or UnauthorizedAccessException, nothing moved.</summary>
    [SupportedOSPlatform("linux")]
    public static Trashed Move(string path)
    {
        Trashed claimed = Claimed(path);
        try
        {
            Trash.MoveTo(claimed.From, claimed.At);
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            File.Delete(claimed.Record!);
            throw;
        }
        return claimed with { From = path };
    }

    /// <summary>Reserves the name and writes its record before the move. Resolve only the parent, so a link moves as itself.</summary>
    [SupportedOSPlatform("linux")]
    internal static Trashed Claimed(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string home = Home ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Trash");
        string[] mounts = Environment.GetLogicalDrives();
        // The item by its own name in its folder as the disk names it: a link goes as itself, from the mount it lies on.
        string item = Path.Join(PathNames.Canonical(Path.GetDirectoryName(full)!), Path.GetFileName(full));
        string top = TopOf(Path.GetDirectoryName(item)!, mounts);
        (string Target, string Record)? claimed = null;
        if (!PathNames.Same(top, TopOf(PathNames.Canonical(home), mounts)) && OwnOf(top) is { } own)
        {
            try
            {
                claimed = Claimed(own, Path.GetFileName(full), PathNames.Relative(item, top)!);
            }
            catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
            {
                IdeLog.Write(IdeLog.Ide, $"{full} goes to the home Trash, as {own} takes nothing: {refused.Message}");
            }
        }
        (string target, string record) = claimed ?? Claimed(Make(home), Path.GetFileName(full), full);
        return new Trashed(item, target, record);
    }

    /// <summary>Whether a folder a walk or a listing meets is a drive's Trash: .Trash or the person's own .Trash-UID at a
    /// mount's top. A folder a person named .Trash-notes, or a .Trash-1000 deeper in a project, is not, and nothing is on
    /// another system than Linux. Only a folder of one of the two names has the mounts read for it.</summary>
    public static bool IsDriveTrash(string folder) => OwnTrash is { } own && IsDriveTrash(folder, own, IsMountTop);

    /// <summary>Whether a path is a drive's Trash (<see cref="IsDriveTrash(string)"/>) or lies in one, for a path heard of
    /// alone: the history's, the folder watcher's, a status's.</summary>
    public static bool InDriveTrash(string path) => OwnTrash is { } own && InDriveTrash(path, own, IsMountTop);

    /// <summary>The person's own Trash's name for a user id, as the Trash Specification writes it.</summary>
    internal static string OwnName(uint uid) => string.Create(CultureInfo.InvariantCulture, $".Trash-{uid}");

    /// <summary>Whether a folder of a mount's top is taken as the administrator's Trash: no link, with its sticky bit, which
    /// keeps each user to their own folder in it, and root's or the person's. The sticky bit does not hold its owner, so
    /// another user who made it could put a folder of theirs in place of the person's and read what goes there; an owner
    /// that could not be read (null) is taken for one.</summary>
    internal static bool SharedTaken(bool isLink, UnixFileMode mode, uint? owner, uint person) =>
        !isLink && mode.HasFlag(UnixFileMode.StickyBit) && (owner == 0 || owner == person);

    /// <summary>The top folder of the mount a folder lies on: the deepest mounted over it. A rename is refused between two
    /// mounts even of one disk (a Btrfs subvolume, a folder bound elsewhere), so the disk alone would not tell.</summary>
    internal static string TopOf(string folder, string[] mounts) =>
        mounts.Where(mount => PathNames.Within(folder, mount)).MaxBy(mount => mount.Length) ?? "/";

    /// <summary><see cref="IsDriveTrash(string)"/> for a person's own name and mounts given, on any system.</summary>
    internal static bool IsDriveTrash(ReadOnlySpan<char> folder, string own, Func<string, bool> isMountTop)
    {
        ReadOnlySpan<char> path = Path.TrimEndingDirectorySeparator(folder);
        ReadOnlySpan<char> name = Path.GetFileName(path);
        return (name.SequenceEqual(own) || name.SequenceEqual(SharedTrash)) && isMountTop(Path.GetDirectoryName(path).ToString());
    }

    /// <summary><see cref="InDriveTrash(string)"/> for a person's own name and mounts given, on any system. Its folders are
    /// read in place: every file of a status is asked.</summary>
    internal static bool InDriveTrash(string path, string own, Func<string, bool> isMountTop)
    {
        for (ReadOnlySpan<char> at = path; !at.IsEmpty; at = Path.GetDirectoryName(at))
        {
            if (IsDriveTrash(at, own, isMountTop))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Whether a folder is a mount's top, one reached through a link too.</summary>
    private static bool IsMountTop(string folder)
    {
        if (answered is { } last && last.Folder == folder && Environment.TickCount64 - last.At < AnswerStands)
        {
            return last.IsTop;
        }
        bool top = Environment.GetLogicalDrives().Contains(PathNames.Canonical(folder));
        answered = new MountAnswer(folder, top, Environment.TickCount64);
        return top;
    }

    private sealed record MountAnswer(string Folder, bool IsTop, long At);

    /// <summary>The name a Trash item is kept under in files/ and info/: its own the first time, then its own with the
    /// number of the copy after it, so a second item of a name takes the next.</summary>
    internal static string KeptName(string name, int copy) =>
        copy == 1 ? name : string.Create(CultureInfo.InvariantCulture, $"{name}.{copy}");

    /// <summary>An item's record as it is written: where it was, each name escaped as a file manager reads it
    /// (percent for what its name holds beyond plain letters), below the mount's top in its own Trash's record and
    /// whole in the home one's, and when it went.</summary>
    internal static string RecordText(string where, DateTime when) =>
        string.Create(CultureInfo.InvariantCulture, $"[Trash Info]\nPath={Escaped(where)}\nDeletionDate={when:yyyy-MM-ddTHH:mm:ss}\n");

    /// <summary>A path as a record writes it: its names escaped one by one, the separators between them kept.</summary>
    private static string Escaped(string where) => string.Join('/', where.Split('/').Select(Uri.EscapeDataString));

    /// <summary>The person's Trash at the top of a mount, made if need be; null where there can be none: the administrator's
    /// .Trash only as <see cref="SharedTaken"/> says, and either only where nobody else could have made the folder in it.</summary>
    [SupportedOSPlatform("linux")]
    private static string? OwnOf(string top)
    {
        string shared = Path.Join(top, SharedTrash);
        uint person = Libc.EffectiveUserId();
        DirectoryInfo made = new(shared);
        if (made.Exists && SharedTaken(made.LinkTarget is not null, made.UnixFileMode, FoldersUp.OwnerOf(shared), person)
            && Persons(shared, person.ToString(CultureInfo.InvariantCulture)) is { } within)
        {
            return within;
        }
        return OwnTrash is { } own ? Persons(top, own) : null;
    }

    /// <summary>The person's Trash by a name in a folder, made if need be; null where it can't be made, is a link or is
    /// another user's, who would read what goes there.</summary>
    [SupportedOSPlatform("linux")]
    private static string? Persons(string folder, string name)
    {
        string trash = Path.Join(folder, name);
        try
        {
            Make(trash);
            return new DirectoryInfo(trash).LinkTarget is null && FoldersUp.Found(folder, name) is not null ? trash : null;
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            IdeLog.Write(IdeLog.Ide, $"No Trash can be made at {trash}: {refused.Message}");
            return null;
        }
    }

    /// <summary>A folder of the Trash, the person's alone where it is made.</summary>
    [SupportedOSPlatform("linux")]
    private static string Make(string folder) => Directory.CreateDirectory(folder, Private).FullName;

    /// <summary>A name in a Trash no other item has, its record written: <paramref name="where"/> is the item's path, below the
    /// mount's top in its own Trash and whole in the home one. The record is made only where none has the name, so two
    /// programs trashing at once never share one.</summary>
    [SupportedOSPlatform("linux")]
    private static (string Target, string Record) Claimed(string trash, string name, string where)
    {
        string files = Make(Path.Join(trash, "files"));
        string info = Make(Path.Join(trash, "info"));
        for (int copy = 1; ; copy++)
        {
            string kept = KeptName(name, copy);
            string target = Path.Join(files, kept);
            string record = Path.Join(info, kept + ".trashinfo");
            if (!Trash.Stands(target) && Written(record, where))
            {
                return (target, record);
            }
        }
    }

    /// <summary>Writes an item's record, or false where another item has it; one that can't be written whole is deleted,
    /// so a record a full disk cut short no longer keeps a delete trying names for good.</summary>
    [SupportedOSPlatform("linux")]
    private static bool Written(string record, string where)
    {
        FileStream claimed;
        try
        {
            claimed = new FileStream(record, FileMode.CreateNew, FileAccess.Write);
        }
        catch (IOException) when (File.Exists(record))
        {
            return false;
        }
        try
        {
            using StreamWriter writer = new(claimed);
            writer.Write(RecordText(where, DateTime.Now));
        }
        catch (IOException)
        {
            File.Delete(record);
            throw;
        }
        return true;
    }
}
