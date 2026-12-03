using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Passenger.Core;

namespace WayfarerWanderer.App.Updates;
using WayfarerWanderer.App.Shell;

/// <summary>Stages the verified Linux AppImage beside the running AppImage file and atomically replaces it at exit.</summary>
[SupportedOSPlatform("linux")]
public sealed class AppImageUpdater : InPlaceUpdater
{
    private const string Suffix = ".AppImage";
    private const UnixFileMode DefaultMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private readonly string Image;
    private readonly string Staging;
    private readonly string running = OwnVersion.Shown;
    private Task<UpdatedElsewhere?>? packageOwner;

    public AppImageUpdater(string image, string staging) : base(Launch)
    {
        Image = PathNames.Canonical(image);
        Staging = staging;
    }

    public override string Installed => Image;

    internal static AppImageUpdater? OfThisImage(string staging, out string why)
    {
        if (ThisCopy.AppImage is not { } image || !File.Exists(image))
        {
            why = "Only an AppImage file on disk updates itself.";
            return null;
        }
        image = PathNames.Canonical(image);
        if (Path.GetDirectoryName(image) is not { } parent || Libc.Access(parent, Libc.MayWrite) != 0)
        {
            why = $"The AppImage at {image} cannot be replaced by this user.";
            return null;
        }
        why = string.Empty;
        return new AppImageUpdater(image, staging);
    }

    public override Task<UpdatedElsewhere?> ElsewhereAsync(CancellationToken cancel)
    {
        if (packageOwner is null || packageOwner.IsCanceled || packageOwner.IsFaulted)
            packageOwner = FindPackageOwnerAsync(cancel);
        return packageOwner;
    }

    private async Task<UpdatedElsewhere?> FindPackageOwnerAsync(CancellationToken cancel) =>
        await LinuxUpdater.PackageOfAsync(Image, cancel).ConfigureAwait(false) is { } package
            ? new UpdatedElsewhere($"This copy of Wayfarer is {package}: the system's package manager updates it.", false)
            : null;

    protected override async Task<UpdateOutcome> PrepareAsync(LatestRelease release, Action<int> progress, CancellationToken cancel)
    {
        string? asset = Releases.ThisSystemsAsset(portable: false, appImage: true);
        if (PackageOf(release, asset) is not { } package)
        {
            return Announced(release, "AppImage for this processor", asset);
        }
        await BackgroundWork.Unheld(() => Clean(keep: release.Version), cancel).ConfigureAwait(false);
        string staged = Staged(release.Version);
        string expected = await SumAsync(package, cancel).ConfigureAwait(false);
        if (File.Exists(staged))
        {
            try
            {
                if (string.Equals(await Releases.Sha256Async(staged, cancel).ConfigureAwait(false), expected, StringComparison.OrdinalIgnoreCase))
                {
                    Check(staged);
                    return new UpdateOutcome.Ready($"Wayfarer Wanderer {release.Version} was staged before at {staged} and checked again");
                }
            }
            catch (Exception error) when (error is UpdateRefusedException or IOException or UnauthorizedAccessException) { }
            DeleteFile(staged);
        }
        UserTemporary.Own(Staging);
        string folder = Path.Combine(Staging, release.Version);
        UserTemporary.Own(folder);
        string saved = Path.Combine(folder, package.Download.Name);
        string actual = await Releases.DownloadAsync(package.Download, saved, progress, cancel).ConfigureAwait(false);
        if (actual != expected)
        {
            throw new UpdateRefusedException($"{package.Download.Name} does not match the SHA-256 the release's {ReleaseSums.Name} gives",
                $"it is {actual}; {ReleaseSums.Name} says {expected}");
        }
        Check(saved);
        await StageBesideAsync(saved, staged, cancel).ConfigureAwait(false);
        DeleteFile(saved);
        return new UpdateOutcome.Ready(
            $"Wayfarer Wanderer {release.Version} downloaded to {saved} and staged at {staged}: {package.Download.Name}'s SHA-256 is {ReleaseSums.Name}' {expected}");
    }

    /// <summary>Verifies that the downloaded file is an ELF Type-2 AppImage (ELF header + <c>AI\x02</c> magic at offset 8).</summary>
    internal static void Check(string file)
    {
        Span<byte> header = stackalloc byte[16];
        int read;
        using (FileStream stream = File.OpenRead(file))
        {
            read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        }
        if (read < 11
            || header[0] != 0x7F || header[1] != (byte)'E' || header[2] != (byte)'L' || header[3] != (byte)'F'
            || header[8] != (byte)'A' || header[9] != (byte)'I' || header[10] != 0x02)
        {
            throw new UpdateRefusedException($"{Path.GetFileName(file)} is not a Linux Type-2 AppImage");
        }
    }

    private async Task StageBesideAsync(string saved, string staged, CancellationToken cancel)
    {
        string partial = staged + ".partial";
        DeleteFile(partial);
        try
        {
            await using (FileStream source = File.OpenRead(saved))
            await using (FileStream destination = new(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                await source.CopyToAsync(destination, cancel).ConfigureAwait(false);
                await destination.FlushAsync(cancel).ConfigureAwait(false);
            }
            File.SetUnixFileMode(partial, ModeForReplacement());
            File.Move(partial, staged, overwrite: true);
        }
        catch
        {
            DeleteFile(partial);
            throw;
        }
    }

    private UnixFileMode ModeForReplacement()
    {
        try
        {
            return File.Exists(Image) ? File.GetUnixFileMode(Image) | UnixFileMode.UserExecute : DefaultMode;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return DefaultMode;
        }
    }

    protected override string Staged(string version) =>
        Path.Combine(Path.GetDirectoryName(Image)!, $"{UpdateFolders.Prefix}{version}{Suffix}");

    protected override string? Replace(string staged, string version)
    {
        try
        {
            File.SetUnixFileMode(staged, ModeForReplacement());
            File.Move(staged, Image, overwrite: true);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return error.Message;
        }
    }

    protected override void Placed() { }

    protected override void Tidy(string version) => Remove(Path.Combine(Staging, version));

    public override Task DiscardAsync()
    {
        Ready = null;
        Clean(keep: string.Empty);
        return Task.CompletedTask;
    }

    public override Task TidyAsync()
    {
        Clean(keep: null);
        return Task.CompletedTask;
    }

    private void Clean(string? keep)
    {
        if (Directory.Exists(Staging))
        {
            foreach (string folder in Directory.EnumerateDirectories(Staging)
                .Where(folder => UpdateFolders.Stale(Path.GetFileName(folder), running, keep)))
            {
                Remove(folder);
            }
        }
        if (Path.GetDirectoryName(Image) is { } parent && Directory.Exists(parent))
        {
            foreach (string file in Directory.EnumerateFiles(parent, UpdateFolders.Prefix + "*" + Suffix))
            {
                if (VersionOfStaged(file) is { } version && UpdateFolders.Stale(version, running, keep))
                {
                    DeleteFile(file);
                }
            }
            foreach (string partial in Directory.EnumerateFiles(parent, UpdateFolders.Prefix + "*" + Suffix + ".partial"))
            {
                DeleteFile(partial);
            }
        }
    }

    internal static string? VersionOfStaged(string path)
    {
        string name = Path.GetFileName(path);
        return name.StartsWith(UpdateFolders.Prefix, StringComparison.Ordinal)
            && name.EndsWith(Suffix, StringComparison.Ordinal)
            && name.Length > UpdateFolders.Prefix.Length + Suffix.Length
            ? name[UpdateFolders.Prefix.Length..^Suffix.Length]
            : null;
    }

    public override IReadOnlyList<int> OtherProcesses()
    {
        List<int> here = [];
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId)
                {
                    continue;
                }
                if (Libc.ExecutableOf(process.Id) is { } exe
                    && Path.GetFileName(exe) == Program.ProgramName
                    && AppImageOfProcess(process.Id) is { } other
                    && PathNames.SameFile(other, Image))
                {
                    here.Add(process.Id);
                }
            }
        }
        return here;
    }

    private static string? AppImageOfProcess(int pid)
    {
        try
        {
            byte[] environ = File.ReadAllBytes($"/proc/{pid}/environ");
            ReadOnlySpan<byte> prefix = "APPIMAGE="u8;
            int start = 0;
            while (start < environ.Length)
            {
                int end = Array.IndexOf(environ, (byte)0, start);
                if (end < 0) end = environ.Length;
                ReadOnlySpan<byte> entry = environ.AsSpan(start, end - start);
                if (entry.StartsWith(prefix) && entry.Length > prefix.Length)
                {
                    return Encoding.UTF8.GetString(entry[prefix.Length..]);
                }
                start = end + 1;
            }
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void DeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            IdeErrors.Write($"Updates: {path} could not be removed: {error.Message}");
        }
    }

    private static Task Launch(string image)
    {
        ProcessStartInfo start = ChildProcesses.Command(image, [], Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        start.Environment.Remove("APPIMAGE");
        start.Environment.Remove("APPDIR");
        start.Environment.Remove("ARGV0");
        start.Environment.Remove("OWD");
        ChildProcesses.StartApart(start);
        return Task.CompletedTask;
    }
}
