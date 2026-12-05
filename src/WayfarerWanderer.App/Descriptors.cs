// From Passenger c15215906 src/Passenger.App/Descriptors.cs, MIT (notices/Passenger/LICENSE).
using Passenger.Core;

namespace WayfarerWanderer.App;

/// <summary>The process's open files as macOS and Linux number them.</summary>
internal static class Descriptors
{
    /// <summary>Marks a descriptor to close as the process becomes another program (<see cref="Libc.CloseOnExec"/>).</summary>
    public static bool CloseOnExec(int descriptor) => Libc.CloseOnExec(descriptor);

    /// <summary>Marks every descriptor but standard input, output and error to close as the process becomes another program.</summary>
    public static void CloseAllOnExec()
    {
        if (!Directory.Exists("/dev/fd"))
        {
            return;
        }
        foreach (string open in Directory.EnumerateFileSystemEntries("/dev/fd"))
        {
            if (int.TryParse(Path.GetFileName(open), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int descriptor)
                && descriptor > 2)
            {
                CloseOnExec(descriptor);
            }
        }
    }
}
