using System.Buffers.Binary;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>What the disk had of some builds as a language server took their model: the jars and outputs on the classpaths, the source folders that are there and their files, what
/// generators wrote, and classes compiled of other languages, each by path, length and last write. One number stands for all of it. A server reads those again with every model
/// it is given, so it is left alone only where none of them is another by now.</summary>
/// <param name="Print">What stands for all that was found, in whatever order the disk told it.</param>
/// <param name="Files">How many files were looked at.</param>
/// <param name="Doubt">Why it is not known what the disk had, without a path; null where it is. One in doubt is the same as none, itself among them.</param>
public sealed record WorkspaceDisk(UInt128 Print, int Files, string? Doubt)
{
    /// <summary>The most files and folders looked at. A large build (Dubbo, Elasticsearch) has tens of thousands of sources and as many classes; beyond this the look would cost
    /// about what it saves, and the server is given its model.</summary>
    internal const int MostFiles = 200_000;

    private static readonly EnumerationOptions Every = new() { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false, ReturnSpecialDirectories = false };

    /// <summary>Whether the disk is as it was. Never where either look is in doubt.</summary>
    public bool IsSame(WorkspaceDisk? other) => other is { Doubt: null } && Doubt is null && Print == other.Print && Files == other.Files;

    /// <summary>Looks at the disk. A link to a folder inside one of those folders is a doubt: what lies behind it can change unseen. A link to a file is what it leads to. It walks folders: never on the window's thread.</summary>
    /// <param name="classes">The folders of classes compiled of other languages, by set.</param>
    /// <param name="forKotlin">Whether it is for the Kotlin server, which alone is told of the sets and compilations of <see cref="JvmModule.Platforms"/> and of folders of resources: Java's is left alone where only those are others.</param>
    public static WorkspaceDisk Read(IEnumerable<WorkspaceSnapshot> builds, IReadOnlyDictionary<JvmSourceSetKey, string>? classes, CancellationToken cancel, int most = MostFiles, bool forKotlin = false)
    {
        ArgumentNullException.ThrowIfNull(builds);
        return Of(look =>
        {
            foreach (WorkspaceSnapshot build in builds)
                foreach (JvmModule module in build.Modules)
                    look.At(build, module, forKotlin);
            foreach (string folder in classes?.Values ?? []) look.At(folder);
        }, cancel, most);
    }

    /// <summary>Looks at some files, and folders with all in them, as <see cref="Read"/> does.</summary>
    public static WorkspaceDisk OfFiles(IEnumerable<string> paths, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return Of(look =>
        {
            foreach (string path in paths) look.At(path);
        }, cancel, MostFiles);
    }

    private static WorkspaceDisk Of(Action<Look> at, CancellationToken cancel, int most)
    {
        Look look = new(most, cancel);
        try
        {
            at(look);
            return new(look.Print, look.Files, null);
        }
        catch (TooManyFilesException) { return new(0, look.Files, $"There are more than {most} files and folders."); }
        catch (LinkedFolderException) { return new(0, look.Files, "There is a link to a folder."); }
        // A folder that cannot be read, or went as it was looked through. Its path is not said.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            return new(0, look.Files, error.GetType().Name);
        }
    }

    private sealed class TooManyFilesException : IOException;

    private sealed class LinkedFolderException : IOException;

    /// <summary>How many files and folders may yet be looked at, of all that share it.</summary>
    internal sealed class Budget(int most, CancellationToken cancel)
    {
        private int taken;

        public void Take()
        {
            cancel.ThrowIfCancellationRequested();
            if (++taken > most) throw new TooManyFilesException();
        }
    }

    /// <summary>The files in a folder and all below it. A link in it, a folder that cannot be read and more than the budget has are an <see cref="IOException"/> or an
    /// <see cref="UnauthorizedAccessException"/>: nothing is passed over without a word.</summary>
    internal static IEnumerable<(string Path, long Length, long Written)> FilesUnder(string root, Budget budget)
    {
        budget.Take();
        Stack<string> left = new([root]);
        while (left.TryPop(out string? folder))
            foreach (Found found in In(folder))
            {
                budget.Take();
                string path = Path.Combine(folder, found.Name);
                if (found.IsLink && LeadsTo(path, found) is not null) throw new LinkedFolderException();
                if (found.IsFolder) left.Push(path);
                else yield return (path, found.Length, found.Written);
            }
    }

    private static FileSystemEnumerable<Found> In(string folder) => new(folder, static (ref FileSystemEntry entry) => new(entry.FileName.ToString(), entry.IsDirectory,
        entry.Attributes.HasFlag(FileAttributes.ReparsePoint), entry.IsDirectory ? 0 : entry.Length, entry.LastWriteTimeUtc.UtcTicks), Every);

    /// <summary>Not every such mark is a link: files kept in a cloud have it too.</summary>
    private static string? LeadsTo(string path, Found found) => found.IsFolder ? new DirectoryInfo(path).LinkTarget : new FileInfo(path).LinkTarget;

    private readonly record struct Found(string Name, bool IsFolder, bool IsLink, long Length, long Written);

    private sealed class Look(int most, CancellationToken cancel)
    {
        /// <summary>As they were given, which spares making each full: every set names the same jars.</summary>
        private readonly HashSet<string> asked = new(StringComparer.Ordinal);
        private readonly HashSet<string> seen = new(StringComparer.Ordinal);
        private readonly Budget budget = new(most, cancel);
        private byte[] bytes = new byte[1024];

        public UInt128 Print { get; private set; }

        public int Files { get; private set; }

        public void At(WorkspaceSnapshot build, JvmModule module, bool forKotlin)
        {
            JvmPlatforms? platforms = forKotlin ? module.Platforms : null;
            // The sets and compilations of a multiplatform or an Android module are its platforms' alone.
            JvmSourceSet[] sets = [.. module.SourceSets, .. platforms?.SourceSets ?? []];
            JvmCompilation[] compilations = [.. module.Compilations, .. platforms?.Compilations ?? []];
            JvmKotlinSettings[] kotlins = [.. compilations.Select(one => one.Kotlin).Concat(sets.Select(set => set.Kotlin?.Settings)).OfType<JvmKotlinSettings>()];
            foreach (string? jdk in new[] { module.CompileToolchain, module.ImportToolchain }.Concat(compilations.Select(one => one.Jdk)).Concat(sets.Select(set => set.Jdk)).Select(jdk => jdk?.Home).Concat(kotlins.Select(one => one.JdkHome)))
                if (jdk is { Length: > 0 } home && asked.Add("jdk " + home))
                {
                    // The Kotlin server is told of it by its own name.
                    Say(PathNames.Canonical(home), 'j', IsThere(home) ? 1 : 0);
                    At(Path.Combine(home, "release"));
                }
            // What the Kotlin compiler and server read beside: plugins, and what other tasks make for it.
            foreach (JvmKotlinSettings kotlin in kotlins)
                foreach (string path in (kotlin.PluginClasspath ?? []).Concat(kotlin.Generated ?? []).Concat(kotlin.JavaOutputs ?? [])) At(path);
            foreach (string path in module.Platforms?.Android?.BootClasspath ?? []) Library(path);
            foreach (JvmSourceSet set in sets)
            {
                foreach (JvmSourceRoot root in set.Roots)
                {
                    if (root.Kind is not (JvmSourceKind.MainResources or JvmSourceKind.TestResources)) At(root.Path);
                    // A folder of resources is told of where there is one, and nothing in it is read.
                    else if (forKotlin && asked.Add("resources " + root.Path)) Say(Path.GetFullPath(root.Path), 'r', Directory.Exists(root.Path) ? 1 : 0);
                }
                foreach (string output in set.Outputs) At(output);
                if (build.BuildSystem == JvmBuildSystem.Maven && GeneratedRoots.Folder(set) is { } generated) At(generated);
                if (GeneratedRoots.Processed(module, set.Compiler) is { } processed) At(processed);
                if (set.Compiler?.GeneratedSources is { } unused) At(unused);
                foreach (string path in set.CompileClasspath.Concat(set.RuntimeClasspath).Select(entry => entry.Path)
                    .Concat(set.Compiler?.ProcessorPath ?? []).Concat(set.Compiler?.ModulePath ?? [])) Library(path);
            }
        }

        /// <summary>Looks at a library, and at the jar of its sources, which may come after it.</summary>
        private void Library(string path)
        {
            if (At(path) && JdtWorkspaceModels.IsArchive(path) && JdtWorkspaceModels.Sources(Path.GetFullPath(path)) is { } sources) At(sources);
        }

        /// <summary>Looks at one path, a file or a folder with all in it. Answers whether it was looked at now, and not before.</summary>
        public bool At(string given)
        {
            cancel.ThrowIfCancellationRequested();
            if (!asked.Add(given)) return false;
            string path = Path.GetFullPath(given);
            if (!seen.Add(path)) return false;
            if (AttributesOf(path) is not { } attributes) Say(path, '-');
            else if (attributes.HasFlag(FileAttributes.Directory)) Walk(path);
            else File(path, path);
            return true;
        }

        private static bool IsThere(string path) => AttributesOf(path) is not null;

        /// <summary>Null for what is not there. What cannot be asked for is no such thing: that throws.</summary>
        private static FileAttributes? AttributesOf(string path)
        {
            try { return System.IO.File.GetAttributes(path); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        }

        private void Walk(string root)
        {
            budget.Take();
            Stack<string> left = new([root]);
            while (left.TryPop(out string? folder))
            {
                Say(folder, 'd');
                // One folder at a time: a walk in depth passes over a folder that went meanwhile without a word.
                foreach (Found found in In(folder))
                {
                    string path = Path.Combine(folder, found.Name);
                    string? leads = found.IsLink ? LeadsTo(path, found) : null;
                    if (found.IsFolder && leads is null)
                    {
                        // Counted as it is found, so that what is yet to be looked at has a bound too.
                        budget.Take();
                        left.Push(path);
                    }
                    else if (found.IsFolder) throw new LinkedFolderException();
                    else if (leads is not null) File(path, path + "\0" + leads);
                    else
                    {
                        Count();
                        Say(path, 'f', found.Length, found.Written);
                    }
                }
            }
        }

        /// <summary>A file by itself, a link as what it leads to is.</summary>
        private void File(string path, string name)
        {
            Count();
            FileInfo file = new(path);
            // Asking what a file leads to opens it, which costs more than all else here.
            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint) && file.LinkTarget is not null)
            {
                if (file.ResolveLinkTarget(returnFinalTarget: true) is not FileInfo { Exists: true } end)
                {
                    Say(name, '-');
                    return;
                }
                file = end;
            }
            Say(name, 'f', file.Length, file.LastWriteTimeUtc.Ticks);
        }

        private void Count()
        {
            budget.Take();
            Files++;
        }

        /// <summary>Added up, so that the order in which a disk tells of its files does not count.</summary>
        private void Say(string path, char what, long first = 0, long second = 0)
        {
            ReadOnlySpan<byte> name = MemoryMarshal.AsBytes(path.AsSpan());
            int length = name.Length + 18;
            if (bytes.Length < length) bytes = new byte[length * 2];
            Span<byte> all = bytes.AsSpan(0, length);
            BinaryPrimitives.WriteInt64LittleEndian(all, first);
            BinaryPrimitives.WriteInt64LittleEndian(all[8..], second);
            BinaryPrimitives.WriteUInt16LittleEndian(all[16..], what);
            name.CopyTo(all[18..]);
            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            SHA256.HashData(all, hash);
            Print = unchecked(Print + BinaryPrimitives.ReadUInt128LittleEndian(hash));
        }
    }
}
