using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Http;

/// <summary>The files a request names (its body, its environments), read only where they are in the open folder: a path is
/// followed through every link before it is held against the folder, and a pipe, a device or a file longer than asked for
/// is refused rather than read. Any thread.</summary>
internal static class ContainedFile
{
    /// <summary>A file's bytes, or why it was not read.</summary>
    public static (byte[]? Bytes, string? Why) Read(string path, string root, long most)
    {
        try
        {
            string canonical = PathNames.Canonical(path);
            if (!PathNames.IsUnder(canonical, PathNames.Canonical(root)))
            {
                return (null, "it is outside the open folder");
            }
            if (Directory.Exists(canonical))
            {
                return (null, "it is a folder");
            }
            if (FileKinds.Of(canonical) is { } kind and not FileKind.File)
            {
                return (null, $"it is {(kind switch { FileKind.Fifo => "a FIFO", FileKind.Device => "a device", FileKind.Socket => "a socket", _ => "something else" })}, not a regular file");
            }
            using FileStream stream = new(canonical, new FileStreamOptions { Access = FileAccess.Read, Share = FileShare.ReadWrite | FileShare.Delete });
            // Resolved again once open: a folder of the path may have been made a link meanwhile.
            if (!PathNames.Same(PathNames.Canonical(canonical), canonical) || !stream.CanSeek)
            {
                return (null, "it changed as it was read");
            }
            return Streams.Bounded(stream, most) is { } bytes ? (bytes, null) : (null, $"it is over {Sizes.Said(most)}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return (null, SystemFailures.Of(error).Shown);
        }
    }
}
