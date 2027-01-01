using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>The temporary folder of this Wayfarer's own helpers (JDT LS, the JVM project host, the previewers): in the
/// user's temporary folder, <c>wayfarer-helpers-USER/PID</c>, made the user's alone. What a helper leaves there (a language
/// server's private workspace, the scratch files a JVM writes to <c>java.io.tmpdir</c>) goes with this process: the next
/// Wayfarer removes the folders of Wayfarers no longer running (<see cref="UserTemporary.OfThisProcess"/>), so a crash or a
/// kill leaves nothing for good. Only each helper's own JVM is pointed here, never its environment: a Gradle daemon a
/// helper starts outlives it and keeps the system's temporary folder, but where a Wayfarer keeps its daemons apart
/// (<see cref="PrivateDaemons"/>). Any thread.</summary>
public static class HelperFolders
{
    /// <summary>The folder in the user's temporary folder holding each Wayfarer's own.</summary>
    public const string Kept = "wayfarer-helpers";

    private static readonly Lock Gate = new();
    private static string? own;
    private static bool made;

    /// <summary>Where the folders are kept; tests put their own here.</summary>
    internal static Func<string> Root { get; set; } = () => Path.Combine(UserTemporary.Folder(), Kept + "-" + UserMark());

    /// <summary>The folder of a Wayfarer by its process's id, whether or not it is there.</summary>
    internal static string Of(int processId) => Path.Combine(Root(), processId.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Whether the folders are kept in one that is there and is this user's alone, so what its files say can be
    /// acted on: where the temporary folder is shared, another user may have made it first.</summary>
    internal static bool IsOwn()
    {
        try
        {
            return Directory.Exists(Root()) && UserTemporary.Own(Root()) is not null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>What tells this user's folder from another's where the temporary folder is shared (Linux's /tmp without
    /// XDG_RUNTIME_DIR), the first user's made theirs alone: a short hash of the account, its effective user id off Windows
    /// (never HOME, which two launches of one account may set apart), its security identifier's name on Windows.</summary>
    internal static string UserMark()
    {
        string user = OperatingSystem.IsWindows()
            ? Environment.UserDomainName + "\\" + Environment.UserName
            : "uid " + Libc.EffectiveUserId().ToString(System.Globalization.CultureInfo.InvariantCulture);
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(user));
        return Convert.ToHexStringLower(hash.AsSpan(0, 6));
    }

    /// <summary>This process's folder, made once on first ask (those of Wayfarers no longer running removed as it is);
    /// null where it cannot be the user's own, a helper then keeping the system's temporary folder.</summary>
    public static string? Own()
    {
        lock (Gate)
        {
            if (!made)
            {
                made = true;
                try
                {
                    own = UserTemporary.OfThisProcess(UserTemporary.Own(Root()));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    PassengerLog.Write($"Wayfarer's helpers keep the system's temporary folder: {error.Message}");
                }
            }
            return own;
        }
    }

    /// <summary>A new folder of its own in <see cref="Own"/> whose name begins <paramref name="prefix"/> (a language server's
    /// private state), or one in the system's temporary folder where there is no <see cref="Own"/>.</summary>
    public static string Private(string prefix)
    {
        if (Own() is { } folder)
        {
            string path = Path.Combine(folder, prefix + Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(path);
            return path;
        }
        return Directory.CreateTempSubdirectory(prefix).FullName;
    }

    /// <summary>The JVM option that gives a helper <see cref="Own"/> as its <c>java.io.tmpdir</c>; none where there is no
    /// folder of its own.</summary>
    public static IReadOnlyList<string> JvmOptions() => Own() is { } folder ? ["-Djava.io.tmpdir=" + folder] : [];

    /// <summary>Forgets the folder made, for a test that gave another <see cref="Root"/>.</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            made = false;
            own = null;
        }
    }
}
