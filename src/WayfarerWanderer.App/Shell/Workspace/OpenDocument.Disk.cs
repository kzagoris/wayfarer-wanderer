using System.Globalization;
using System.Security.Cryptography;
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Workspace;

/// <summary>What a file on disk is against the text it was last read or saved as.</summary>
internal enum DiskState
{
    /// <summary>The same text, in whatever encoding it is stored now.</summary>
    Same,

    /// <summary>The same text but for its line breaks, each now of one other kind.</summary>
    Breaks,

    /// <summary>Another text, or bytes that are no text.</summary>
    Changed,

    /// <summary>No file: deleted, moved or renamed.</summary>
    Gone,

    /// <summary>There, but it could not be read to be compared.</summary>
    Unread,
}

/// <summary>A look at a file on disk before a save writes over it.</summary>
/// <param name="State">What it is against the text last read or saved.</param>
/// <param name="Text">Its text, where it was read and is text.</param>
/// <param name="Print">What tells this content from another where it changed, so an answer about one is not taken for the next.</param>
internal sealed record DiskLook(DiskState State, FileText? Text = null, string? Print = null)
{
    /// <summary>Whether a save would write over something this window did not write.</summary>
    public bool IsOutside => State is DiskState.Changed or DiskState.Gone or DiskState.Unread;

    /// <summary>Whether the file is still as <paramref name="other"/> saw it.</summary>
    public bool IsAs(DiskLook other) => State == other.State && Print == other.Print;

    /// <summary>What happened to files of <paramref name="names"/> on disk, as a status line and an agent's answer say it.</summary>
    public static string Said(IReadOnlyList<(string Name, DiskState State)> names)
    {
        string listed = string.Join(", ", names.Select(n => n.Name));
        bool one = names.Count == 1;
        return names.All(n => n.State == DiskState.Gone) ? $"{listed} {(one ? "is" : "are")} no longer on disk"
            : names.All(n => n.State == DiskState.Unread) ? $"{listed} could not be read again from disk"
            : $"{listed} changed on disk since {(one ? "it was" : "they were")} read here";
    }
}

/// <summary>A save refused as it would write over what something else did to the file since it was read here. An IOException, so
/// whatever saves on its own leaves the file unsaved and says why; an explicit Save asks instead.</summary>
internal sealed class ChangedOnDiskException(string name, DiskLook look)
    : IOException($"{DiskLook.Said([(name, look.State)])}, so it was left unsaved: Save asks what to do")
{
    public DiskLook Look { get; } = look;
}

public sealed partial class OpenDocument
{
    /// <summary>What the file is on disk now against the text last read or saved here, compared by content: a new time alone, or
    /// the same text in another encoding, is no change. Nothing is taken from it (<see cref="TakeStorage"/>).</summary>
    internal DiskLook LookAtDisk()
    {
        string saved = Text.Saved.ToString();
        byte[] bytes;
        try
        {
            FileInfo info = new(AtomicFile.Target(Path));
            if (!info.Exists)
            {
                return new DiskLook(DiskState.Gone);
            }
            // Longer than any text that is compared, and than this one could be in any encoding and break: another, not read whole to say so.
            if (FileText.Landed(Path) is null && info.Length > Math.Max(FileText.KeptLimit, (saved.Length * 8L) + 16))
            {
                return new DiskLook(DiskState.Changed, null, string.Create(CultureInfo.InvariantCulture, $"{info.Length}:{info.LastWriteTimeUtc.Ticks}"));
            }
            bytes = FileText.Read(Path);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new DiskLook(DiskState.Gone);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new DiskLook(DiskState.Unread);
        }
        FileText? disk = FileText.FromBytes(bytes, Encoding, () => Conventions.Charset);
        if (disk is not null && disk.Text == saved)
        {
            return new DiskLook(DiskState.Same, disk);
        }
        // Converted by another program: an encoding of one byte a character reads any bytes, and so read them wrong.
        if (FileText.FromBytes(bytes, null, () => Conventions.Charset) is { } converted && converted.Text == saved)
        {
            return new DiskLook(DiskState.Same, converted);
        }
        // Read here in an encoding chosen for it that does not read every byte, or only by being told: the same bytes still.
        if (FileText.Decode(bytes, Encoding).Text == saved)
        {
            return new DiskLook(DiskState.Same);
        }
        if (disk is not null && IsOneBreak(disk.Text) && Unbroken(disk.Text) == Unbroken(saved))
        {
            return new DiskLook(DiskState.Breaks, disk);
        }
        return new DiskLook(DiskState.Changed, disk, Convert.ToHexString(SHA256.HashData(bytes)));

        static string Unbroken(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

        static bool IsOneBreak(string text)
        {
            string[] lines = text.Split('\n')[..^1];
            return lines.All(l => l.EndsWith('\r')) || !lines.Any(l => l.EndsWith('\r'));
        }
    }

    /// <summary>Takes how the disk stores the same text now (its encoding, its byte-order mark) as how a save writes it.</summary>
    internal void TakeStorage(DiskLook look)
    {
        if (!look.IsOutside && look.Text is { } disk)
        {
            File = disk;
        }
    }

    /// <summary>The disk's text over what was typed, as one step that Undo takes back, whose own next save then knows the file as
    /// it was read now. What the disk refuses, or a file that is no text, is thrown.</summary>
    internal void Reread(SelectionSet carets)
    {
        FileText read = FileText.Load(Path, Encoding) ?? throw new NotTextFileException(Path);
        LineSeparator separator = read.Text.Contains('\n', StringComparison.Ordinal) ? SeparatorOf(read) : Separator;
        Change(LineDiff.Edits(Text.Snapshot.ToString(), read.Text), carets, new Stored(read.Encoding, read.HasBom, separator), write: false);
        File = read;
        // Not left to a second look at the file, which may have changed again: that is the next save's to find.
        Text.MarkSaved();
    }
}
