using System.Text.Json;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App.Mcp;

/// <summary>Whether the person said not to trust a folder, as they keep it: Wayfarer holds only some of those answers in
/// <see cref="Passenger.Core.WorkspaceTrust"/>, and none of those given in another window. Asked of this process's state, where
/// it keeps one, with a change still to be written, and of the person's file as it is now. Any thread.</summary>
internal static class KeptTrust
{
    /// <summary>Whether the person's answer for a folder is that it is not trusted; null where their file cannot be read.</summary>
    public static bool? Declines(string folder)
    {
        StateStore? state = EditorApplication.State;
        if (state?.Trust.Held.Declines(folder) == true)
        {
            return true;
        }
        try
        {
            using FileStream file = new(Path.Combine(state?.Root ?? StateStore.DefaultRoot, StateStore.TrustFile), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<TrustState>(file, StateFile.Options)?.Clamped().Declines(folder) == true;
        }
        catch (Exception none) when (none is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
