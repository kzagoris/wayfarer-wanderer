// From Passenger 92c0fbf23 src/Passenger.App/Mcp/ShutWindow.cs, MIT (notices/Passenger/LICENSE): one file a process, as each
// Wayfarer window is a process of its own, read up to a limit; the words that refuse a call are said here.
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Mcp;

/// <summary>A person's window that lets no agent in (started with <c>--no-mcp</c>, or one that cannot listen for them), which
/// has no socket to be found by: its folder said in a file beside the others' sockets (<c>PID-WINDOW.shut</c>), so what the
/// person keeps from agents there is not answered about round it, by another window's relay or an agent's own Wayfarer
/// (<see cref="WorktreeRouter"/>). UI thread only, but for <see cref="WhyShut"/>.</summary>
internal sealed class ShutWindow : IDisposable
{
    private const string Extension = ".shut";

    /// <summary>The most of a file that is read: it says one path.</summary>
    private const int Longest = 64 * 1024;

    /// <summary>How much later than its file was written a process may seem to have started and still be the one that wrote it:
    /// the system's clock is set meanwhile, and a file taken for a dead window's lets agents in.</summary>
    private static readonly TimeSpan ClockSlack = TimeSpan.FromMinutes(1);

    private static int opened;

    private string? file;

    /// <summary>Says the window's open folder (canonical), as it opens and changes; nothing where the folder takes no file.</summary>
    public void Describe(string? folder)
    {
        UiThread.Check();
        try
        {
            if (file is null)
            {
                file = Path.Combine(McpHost.OwnSocketFolder(), string.Create(CultureInfo.InvariantCulture, $"{Environment.ProcessId}-{++opened}{Extension}"));
                McpHost.LetGoAtExit();
            }
            AtomicFile.Write(file, Encoding.UTF8.GetBytes(folder ?? string.Empty));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            IdeErrors.Write($"Agents: that the window on {folder ?? "no folder"} lets no agent in is not said to other Wayfarers: {error.Message}");
        }
    }

    /// <summary>Why nothing answers an agent about a worktree: a window of any Wayfarer that lets no agent in is on it, on its
    /// folder or one in it that is no other checkout's; null where none is. A canonical path; any thread.</summary>
    public static string? WhyShut(string worktree)
    {
        McpHost.RemoveStale();
        return McpHost.FoundSocketFolder() is { } sockets && Directory.EnumerateFiles(sockets, "*" + Extension)
            .Any(each => IsOfItsWriter(each) && Said(each) is { Length: > 0 } folder && WorkspaceTrust.WorkTreeOf(folder) is { } tree && PathNames.Same(tree, worktree))
            ? $"The person's {Product.Name} window on {worktree} lets no agent in, so nothing answers about it."
            : null;
    }

    /// <summary>Whether the process a file is named for may be the one that wrote it, not another given its id since. Where that
    /// can't be told, it is.</summary>
    private static bool IsOfItsWriter(string file)
    {
        if (McpHost.ProcessOf(file) is not int owner)
        {
            return false;
        }
        try
        {
            using Process process = Process.GetProcessById(owner);
            return process.StartTime.ToUniversalTime() <= File.GetLastWriteTimeUtc(file) + ClockSlack;
        }
        catch (ArgumentException)
        {
            // It has ended.
            return false;
        }
        catch (Exception unread) when (unread is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public void Dispose()
    {
        if (file is null)
        {
            return;
        }
        try
        {
            File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Left behind, it goes with this process's others, or as the next Wayfarer looks for what is stale.
        }
        file = null;
    }

    private static string? Said(string file)
    {
        try
        {
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] read = new byte[Math.Min(stream.Length, Longest)];
            return Encoding.UTF8.GetString(read, 0, stream.ReadAtLeast(read, read.Length, throwOnEndOfStream: false));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Its window closed meanwhile.
            return null;
        }
    }
}
