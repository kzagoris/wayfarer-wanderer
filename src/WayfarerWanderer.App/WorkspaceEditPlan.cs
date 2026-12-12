using System.Text;
using System.Text.Json;
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App;

/// <summary>One file a workspace edit's preview lists: its path (the destination, for a rename, whose source is
/// <see cref="FromPath"/>), what happens to it, and how many text edits it holds.</summary>
public sealed record WorkspaceEditPreviewFile(string Path, string Action, int EditCount, string Display, string? FromPath = null);

/// <summary>The preview of a multi-file workspace edit, as the person reviews it before anything is applied (the test
/// hook <see cref="EditorWindow.PreviewWorkspaceEdit"/> receives this, and the preview dialog shows its rows).</summary>
public sealed record WorkspaceEditPreview(string Title, IReadOnlyList<WorkspaceEditPreviewFile> Files);

internal sealed record PlannedModified(string Path, TextEdit[] Edits, string BaseText, string AfterText, FileText? ClosedBefore,
    long? DiskStamp = null, bool Overwrite = false);

internal sealed record PlannedCreated(string Path, TextEdit[] Edits, string AfterText, long? DiskStamp = null);

internal sealed record PlannedRenamed(string From, string To, bool Overwrite = false);

internal sealed record PlannedDeleted(string Path, FileText Before, long? DiskStamp = null);

/// <summary>Whether a path stays inside a workspace root once every symbolic link along it is resolved: a dangling
/// link, or one resolving outside the root, never counts as inside. The canonical (link-resolved) path is given
/// where it does.</summary>
internal static class WorkspaceContainment
{
    public static bool TryCanonicalInside(string path, string root, out string canonical)
    {
        canonical = string.Empty;
        string canonicalRoot = PathNames.Canonical(root);
        string canonicalFull = PathNames.Canonical(Path.GetFullPath(path));
        if (!PathNames.IsUnder(canonicalFull, canonicalRoot))
        {
            return false;
        }
        string relative = Path.GetRelativePath(canonicalRoot, canonicalFull);
        string current = canonicalRoot;
        foreach (string part in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (LinkTargetOf(current) is { } link)
            {
                string? resolved = ResolvedTarget(current, link);
                if (resolved is null)
                {
                    return false;
                }
                string resolvedCanonical = PathNames.Canonical(resolved);
                if (!File.Exists(resolved) && !Directory.Exists(resolved))
                {
                    return false;
                }
                if (!PathNames.IsUnder(resolvedCanonical, canonicalRoot) && !PathNames.Same(resolvedCanonical, canonicalRoot))
                {
                    return false;
                }
                current = resolvedCanonical;
            }
        }
        canonical = canonicalFull;
        return true;
    }

    public static bool IsInside(string path, string root) => TryCanonicalInside(path, root, out _);

    private static string? LinkTargetOf(string path)
    {
        try
        {
            string? link = new FileInfo(path).LinkTarget ?? new DirectoryInfo(path).LinkTarget;
            if (link is not null)
            {
                return link;
            }
            FileAttributes attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.ReparsePoint) != 0 ? string.Empty : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string? ResolvedTarget(string path, string link)
    {
        try
        {
            FileSystemInfo? info = new FileInfo(path).LinkTarget is not null
                ? new FileInfo(path).ResolveLinkTarget(true)
                : new DirectoryInfo(path).ResolveLinkTarget(true);
            if (info is not null)
            {
                return Path.GetFullPath(info.FullName);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Fall through to the link spelled out below.
        }
        if (link.Length == 0)
        {
            return null;
        }
        string parent = Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty;
        return Path.GetFullPath(Path.IsPathRooted(link) ? link : Path.Combine(parent, link));
    }

    /// <summary>When a file on disk last changed, for revalidating a plan against the disk as planned; null where
    /// there is no file there to stamp.</summary>
    internal static long? StampOf(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>A validated workspace edit: the text changes, creations, renames and deletions it makes, each already
/// checked to stay inside the workspace root and to fit the texts as they stand. Built by
/// <see cref="WorkspaceEditPlanner.TryPlan"/> from an LSP <c>WorkspaceEdit</c>; applied by the window as one
/// cross-file command Undo takes back whole.</summary>
internal sealed class WorkspaceEditPlan
{
    public List<PlannedModified> Modified { get; } = [];

    public List<PlannedCreated> Created { get; } = [];

    public List<PlannedRenamed> Renamed { get; } = [];

    public List<PlannedDeleted> Deleted { get; } = [];

    /// <summary>Renames over an existing destination, folded into deleting the source and modifying the
    /// destination to its final text (<see cref="Deleted"/> and <see cref="Modified"/>): kept here so the
    /// preview can say Renamed and revalidation can check both ends, while Undo and Redo stay reversible.</summary>
    public List<PlannedRenamed> OverwriteRenames { get; } = [];

    /// <summary>Whether the plan only edits <paramref name="currentPath"/>'s text (the fast path: no preview).</summary>
    public bool IsOnlyModificationOf(string currentPath) =>
        Created.Count == 0 && Renamed.Count == 0 && Deleted.Count == 0 && Modified.Count == 1
        && PathNames.Same(Modified[0].Path, currentPath);

    /// <summary>The preview rows for <paramref name="title"/>: each file with its action and edit count.</summary>
    public WorkspaceEditPreview Preview(string title, string root)
    {
        List<WorkspaceEditPreviewFile> files = [];
        HashSet<string> overwriteFrom = new(OverwriteRenames.Select(r => r.From), PathNames.Comparer);
        HashSet<string> overwriteTo = new(OverwriteRenames.Select(r => r.To), PathNames.Comparer);
        foreach (PlannedModified modified in Modified)
        {
            if (overwriteTo.Contains(modified.Path))
            {
                continue;
            }
            files.Add(new(modified.Path, "Modified", modified.Edits.Length,
                $"{Relative(root, modified.Path)} — Modified ({EditsSaid(modified.Edits.Length)})" + (modified.Overwrite ? " (overwrite)" : string.Empty)));
        }
        foreach (PlannedCreated created in Created)
            files.Add(new(created.Path, "Created", created.Edits.Length,
                $"{Relative(root, created.Path)} — Created" + (created.Edits.Length > 0 ? $" ({EditsSaid(created.Edits.Length)})" : string.Empty)));
        foreach (PlannedRenamed renamed in Renamed)
            files.Add(new(renamed.To, "Renamed", 0,
                $"{Relative(root, renamed.From)} → {Relative(root, renamed.To)} — Renamed", renamed.From));
        foreach (PlannedRenamed renamed in OverwriteRenames)
            files.Add(new(renamed.To, "Renamed", 0,
                $"{Relative(root, renamed.From)} → {Relative(root, renamed.To)} — Renamed (overwrite)", renamed.From));
        foreach (PlannedDeleted deleted in Deleted)
        {
            if (overwriteFrom.Contains(deleted.Path))
            {
                continue;
            }
            files.Add(new(deleted.Path, "Deleted", 0, $"{Relative(root, deleted.Path)} — Deleted"));
        }
        return new(title, files);
    }

    private static string Relative(string root, string path) =>
        PathNames.IsUnder(path, root) ? PathNames.Route(path, root) : Path.GetFileName(path);

    private static string EditsSaid(int count) => count == 1 ? "1 edit" : $"{count} edits";
}

/// <summary>Turns an LSP <c>WorkspaceEdit</c> (from a code action, a server command's <c>workspace/applyEdit</c>, or
/// JDT LS's <c>java.apply.workspaceEdit</c>) into a <see cref="WorkspaceEditPlan"/> against the texts as they stand
/// now: every touched, created, renamed or deleted path must stay inside the workspace root, resource operations
/// honour <c>overwrite</c> / <c>ignoreIfExists</c> / <c>ignoreIfNotExists</c>, and edits must not overlap. A rename
/// whose destination is also edited folds into a delete of the source and a creation of the destination at its final
/// text, so cross-file Undo (moves before texts) stays straightforward.</summary>
internal static class WorkspaceEditPlanner
{
    /// <summary>The plan for <paramref name="edit"/> under <paramref name="root"/>, or false with why not: a path
    /// outside the root, a version the server no longer recognises, an overlapping or out-of-text edit, a file the
    /// operation needs missing or present and is not, or a read-only file.</summary>
    public static bool TryPlan(JsonElement edit, string root,
        Func<string, TextSnapshot?> textOf, Func<string, FileText?> storedOf, Func<string, int?> versionOf,
        out WorkspaceEditPlan? plan, out string? failure)
    {
        bool ok = PlanCore(edit, root, textOf, storedOf, versionOf, out WorkspaceEditPlan? built, out string? why);
        plan = built;
        failure = why;
        return ok;
    }

    private static bool PlanCore(JsonElement edit, string root,
        Func<string, TextSnapshot?> textOf, Func<string, FileText?> storedOf, Func<string, int?> versionOf,
        out WorkspaceEditPlan? plan, out string? failure)
    {
        plan = null;
        failure = null;
        string? failText = null;
        WorkspaceEditPlan? planResult = null;
        bool ok = Run();
        failure = ok ? null : failText;
        plan = ok ? planResult : null;
        return ok;

        bool Fail(string why) { failText = why; return false; }

        bool Run()
        {
        string canonicalRoot = PathNames.Canonical(root);
        Dictionary<string, List<JsonElement>> changesByPath = new(PathNames.Comparer);
        Dictionary<string, List<int?>> versionsByPath = new(PathNames.Comparer);
        List<(string From, string To, bool Overwrite, bool IgnoreIfExists)> renames = [];
        List<(string Path, bool Overwrite, bool IgnoreIfExists)> creates = [];
        List<(string Path, bool IgnoreIfNotExists)> deletes = [];

        string? PathOf(string uri)
        {
            if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri? location) || !location.IsFile) return null;
            return WorkspaceContainment.TryCanonicalInside(location.LocalPath, canonicalRoot, out string full) ? full : null;
        }

        static string? UriOf(JsonElement owner, string name) =>
            owner.TryGetProperty(name, out JsonElement uri) && uri.ValueKind == JsonValueKind.String ? uri.GetString() : null;

        static bool Flag(JsonElement options, string name) =>
            options.TryGetProperty(name, out JsonElement flag) && flag.ValueKind == JsonValueKind.True;

        static (bool Overwrite, bool IgnoreIfExists) Options(JsonElement change)
        {
            if (!change.TryGetProperty("options", out JsonElement options) || options.ValueKind != JsonValueKind.Object)
                return (false, false);
            return (Flag(options, "overwrite"), Flag(options, "ignoreIfExists"));
        }

        void AddChanges(string path, JsonElement changes, int? version)
        {
            if (!changesByPath.TryGetValue(path, out var list)) changesByPath[path] = list = [];
            if (changes.ValueKind == JsonValueKind.Array) list.AddRange(changes.EnumerateArray());
            if (!versionsByPath.TryGetValue(path, out var seen)) versionsByPath[path] = seen = [];
            seen.Add(version);
        }

        if (edit.ValueKind == JsonValueKind.Object && edit.TryGetProperty("changes", out JsonElement byFile) && byFile.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty file in byFile.EnumerateObject())
            {
                if (PathOf(file.Name) is not { } path) return Fail("The edit changes a file outside this folder.");
                AddChanges(path, file.Value, null);
            }
        }
        if (edit.ValueKind == JsonValueKind.Object && edit.TryGetProperty("documentChanges", out JsonElement documentChanges) && documentChanges.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement change in documentChanges.EnumerateArray())
            {
                if (change.ValueKind != JsonValueKind.Object) return Fail("The edit is malformed.");
                string? kind = change.TryGetProperty("kind", out JsonElement k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
                switch (kind)
                {
                    case "create":
                        if (UriOf(change, "uri") is not { } createUri || PathOf(createUri) is not { } created)
                            return Fail("The edit creates a file outside this folder.");
                        (bool createOverwrite, bool createIgnore) = Options(change);
                        creates.Add((created, createOverwrite, createIgnore));
                        break;
                    case "rename":
                        if (UriOf(change, "oldUri") is not { } oldUri || UriOf(change, "newUri") is not { } newUri
                            || PathOf(oldUri) is not { } from || PathOf(newUri) is not { } to)
                            return Fail("The edit renames a file outside this folder.");
                        (bool renameOverwrite, bool renameIgnore) = Options(change);
                        renames.Add((from, to, renameOverwrite, renameIgnore));
                        break;
                    case "delete":
                        if (UriOf(change, "uri") is not { } deleteUri || PathOf(deleteUri) is not { } gone)
                            return Fail("The edit deletes a file outside this folder.");
                        bool ignoreMissing = change.TryGetProperty("options", out JsonElement deleteOptions)
                            && deleteOptions.ValueKind == JsonValueKind.Object && Flag(deleteOptions, "ignoreIfNotExists");
                        deletes.Add((gone, ignoreMissing));
                        break;
                    case null:
                        if (!change.TryGetProperty("textDocument", out JsonElement document)
                            || UriOf(document, "uri") is not { } uri || !change.TryGetProperty("edits", out JsonElement edits))
                            return Fail("The edit is malformed.");
                        if (PathOf(uri) is not { } target) return Fail("The edit changes a file outside this folder.");
                        int? version = document.TryGetProperty("version", out JsonElement v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
                        AddChanges(target, edits, version);
                        break;
                    default:
                        return Fail($"The edit asks for an operation Wayfarer does not do ({kind}).");
                }
            }
        }
        if (changesByPath.Count == 0 && creates.Count == 0 && renames.Count == 0 && deletes.Count == 0)
            return Fail("The edit holds no changes.");

        WorkspaceEditPlan built = new();
        Dictionary<string, (string From, string To)> activeRenames = new(PathNames.Comparer);
        HashSet<string> deletedPaths = new(PathNames.Comparer);
        HashSet<string> createdPaths = new(PathNames.Comparer);

        bool Exists(string path) => File.Exists(path) || textOf(path) is not null || storedOf(path) is not null;

        bool IsBinaryOrUnreadable(string path) =>
            File.Exists(path) && textOf(path) is null && storedOf(path) is null;

        string BinaryRefusal(string path, string verb) =>
            $"'{Path.GetFileName(path)}' is binary or unreadable, so Wayfarer cannot keep a copy to undo with and will not {verb} it.";

        FileText? BeforeOf(string path)
        {
            FileText? stored = storedOf(path);
            string? standing = textOf(path)?.ToString() ?? stored?.Text;
            if (standing is null) return null;
            return stored is null ? new FileText(standing, new UTF8Encoding(false), false)
                : stored.Text == standing ? stored : stored with { Text = standing };
        }

        bool AddDeleted(string path)
        {
            if (!deletedPaths.Add(path)) return true;
            FileText? before = BeforeOf(path);
            if (before is null)
            {
                deletedPaths.Remove(path);
                return false;
            }
            built.Deleted.Add(new(path, before, WorkspaceContainment.StampOf(path)));
            return true;
        }

        Dictionary<string, (FileText Before, long? Stamp)> overwriteCreates = new(PathNames.Comparer);
        List<(string From, string To, FileText FromBefore, FileText ToBefore, long? FromStamp, long? ToStamp)> overwriteRenames = [];

        // Deletes first (a create or rename onto a deleted path then reads clean), then creates, then renames.
        foreach ((string path, bool ignoreMissing) in deletes)
        {
            if (Directory.Exists(path) && !File.Exists(path)) return Fail($"'{Path.GetFileName(path)}' is a folder; only files are deleted.");
            if (!Exists(path))
            {
                if (ignoreMissing) continue;
                return Fail($"'{Path.GetFileName(path)}' is not there to delete.");
            }
            if (IsReadOnly(path)) return Fail($"'{Path.GetFileName(path)}' is read-only.");
            if (IsBinaryOrUnreadable(path)) return Fail(BinaryRefusal(path, "delete"));
            if (!AddDeleted(path)) return Fail(BinaryRefusal(path, "delete"));
        }
        foreach ((string path, bool overwrite, bool ignoreIfExists) in creates)
        {
            if (Directory.Exists(path) && !File.Exists(path))
                return Fail($"'{Path.GetFileName(path)}' is a folder; only files are created.");
            bool deletedFirst = deletedPaths.Contains(path);
            if (Exists(path) && !deletedFirst)
            {
                if (overwrite)
                {
                    if (IsReadOnly(path)) return Fail($"'{Path.GetFileName(path)}' is read-only.");
                    if (IsBinaryOrUnreadable(path)) return Fail(BinaryRefusal(path, "overwrite"));
                    if (BeforeOf(path) is not { } before) return Fail(BinaryRefusal(path, "overwrite"));
                    overwriteCreates[path] = (before, WorkspaceContainment.StampOf(path));
                }
                else if (ignoreIfExists)
                {
                    continue;
                }
                else return Fail($"'{Path.GetFileName(path)}' already exists.");
            }
            else if (deletedFirst)
            {
                // Deleting then creating the same path is overwriting it: one modification whose Before is
                // the deleted file, so Undo restores it and Redo puts the replacement back.
                PlannedDeleted gone = built.Deleted.First(d => PathNames.Same(d.Path, path));
                built.Deleted.Remove(gone);
                deletedPaths.Remove(path);
                overwriteCreates[path] = (gone.Before, gone.DiskStamp);
            }
            else
            {
                createdPaths.Add(path);
            }
        }
        foreach ((string from, string to, bool overwrite, bool ignoreIfExists) in renames)
        {
            if (PathNames.Same(from, to)) continue;
            if (!Exists(from)) return Fail($"'{Path.GetFileName(from)}' is not there to rename.");
            bool destDeletedFirst = deletedPaths.Contains(to);
            if ((Exists(to) && !destDeletedFirst) || destDeletedFirst)
            {
                if (overwrite || destDeletedFirst)
                {
                    if (Directory.Exists(from) || Directory.Exists(to))
                        return Fail($"'{Path.GetFileName(to)}' is a folder; Wayfarer does not overwrite a folder with a rename.");
                    if (IsReadOnly(to)) return Fail($"'{Path.GetFileName(to)}' is read-only.");
                    if (IsBinaryOrUnreadable(to)) return Fail(BinaryRefusal(to, "overwrite"));
                    if (IsBinaryOrUnreadable(from)) return Fail(BinaryRefusal(from, "overwrite with"));
                    FileText toBefore;
                    long? toStamp;
                    if (destDeletedFirst)
                    {
                        PlannedDeleted gone = built.Deleted.First(d => PathNames.Same(d.Path, to));
                        built.Deleted.Remove(gone);
                        deletedPaths.Remove(to);
                        toBefore = gone.Before;
                        toStamp = gone.DiskStamp;
                    }
                    else
                    {
                        if (BeforeOf(to) is not { } captured) return Fail(BinaryRefusal(to, "overwrite"));
                        toBefore = captured;
                        toStamp = WorkspaceContainment.StampOf(to);
                    }
                    if (BeforeOf(from) is not { } fromBefore) return Fail(BinaryRefusal(from, "overwrite with"));
                    // Folding the rename into deleting the source and modifying the destination (captured
                    // above) keeps Undo and Redo reversible as plain text parts: no move has to land on a
                    // destination the other direction has just restored.
                    overwriteRenames.Add((from, to, fromBefore, toBefore, WorkspaceContainment.StampOf(from), toStamp));
                    built.OverwriteRenames.Add(new(from, to, Overwrite: true));
                    continue;
                }
                else if (ignoreIfExists)
                {
                    continue;
                }
                else return Fail($"'{Path.GetFileName(to)}' already exists.");
            }
            if (createdPaths.Contains(to) || overwriteCreates.ContainsKey(to))
                return Fail($"'{Path.GetFileName(to)}' is created by the same edit.");
            activeRenames[from] = (from, to);
            built.Renamed.Add(new(from, to));
        }

        foreach ((string path, List<JsonElement> raw) in changesByPath)
        {
            foreach (int? expected in versionsByPath[path])
            {
                if (expected is { } wanted && versionOf(path) is { } known && wanted != known)
                    return Fail($"'{Path.GetFileName(path)}' changed since the edit was worked out.");
            }
            bool isOverwriteCreate = overwriteCreates.ContainsKey(path);
            var overwriteRename = overwriteRenames.FirstOrDefault(r => PathNames.Same(r.To, path) || PathNames.Same(r.From, path));
            bool hasOverwriteRename = overwriteRename.From is not null;
            if (deletedPaths.Contains(path) && !createdPaths.Contains(path) && !isOverwriteCreate && !hasOverwriteRename)
                return Fail($"'{Path.GetFileName(path)}' is deleted by the same edit.");
            (string From, string To)? rename = null;
            if (activeRenames.TryGetValue(path, out (string From, string To) fromRename))
            {
                rename = fromRename;
            }
            else
            {
                foreach ((string From, string To) candidate in activeRenames.Values)
                {
                    if (PathNames.Same(candidate.To, path)) { rename = candidate; break; }
                }
            }
            bool isCreated = createdPaths.Contains(path);
            if (hasOverwriteRename)
            {
                string sourcePath = overwriteRename.From!;
                string destPath = overwriteRename.To!;
                FileText sourceBefore = overwriteRename.FromBefore!;
                FileText destBefore = overwriteRename.ToBefore!;
                TextSnapshot? source = textOf(sourcePath) ?? TextSnapshot.From(sourceBefore.Text);
                if (!TryEdits(source, raw, out TextEdit[] renameEdits, out string? whyRename))
                    return Fail($"'{Path.GetFileName(path)}': {whyRename}");
                string renamedAfter = source.Apply(renameEdits).ToString();
                overwriteRenames.Remove(overwriteRename);
                if (!deletedPaths.Contains(sourcePath))
                {
                    deletedPaths.Add(sourcePath);
                    built.Deleted.Add(new(sourcePath, sourceBefore, overwriteRename.FromStamp));
                }
                built.Modified.Add(new(destPath, [new TextEdit(0, destBefore.Text.Length, renamedAfter)],
                    destBefore.Text, renamedAfter, destBefore, overwriteRename.ToStamp, Overwrite: true));
                continue;
            }
            if (isOverwriteCreate)
            {
                (FileText before, long? stamp) = overwriteCreates[path];
                TextSnapshot empty = TextSnapshot.From("");
                string createdAfter;
                if (TryEdits(empty, raw, out TextEdit[] createEdits, out _))
                {
                    createdAfter = empty.Apply(createEdits).ToString();
                }
                else
                {
                    TextSnapshot existing = TextSnapshot.From(before.Text);
                    if (!TryEdits(existing, raw, out TextEdit[] existingEdits, out string? whyCreate))
                        return Fail($"'{Path.GetFileName(path)}': {whyCreate}");
                    createdAfter = existing.Apply(existingEdits).ToString();
                }
                overwriteCreates.Remove(path);
                built.Modified.Add(new(path, [new TextEdit(0, before.Text.Length, createdAfter)],
                    before.Text, createdAfter, before, stamp, Overwrite: true));
                continue;
            }
            TextSnapshot? baseSnapshot = isCreated && rename is null
                ? TextSnapshot.From("")
                : textOf(rename?.From ?? path);
            if (baseSnapshot is null)
                return Fail(IsBinaryOrUnreadable(rename?.From ?? path)
                    ? BinaryRefusal(rename?.From ?? path, "change")
                    : $"'{Path.GetFileName(path)}' cannot be read.");
            if (!TryEdits(baseSnapshot, raw, out TextEdit[] edits, out string? why))
                return Fail($"'{Path.GetFileName(path)}': {why}");
            string after = baseSnapshot.Apply(edits).ToString();
            if (rename is { } onto)
            {
                // Renaming and editing either the source or destination folds into deleting the source and creating
                // the destination at its final text, so Undo's moves-before-texts order needs no care.
                built.Renamed.RemoveAll(r => PathNames.Same(r.From, onto.From) && PathNames.Same(r.To, onto.To));
                activeRenames.Remove(onto.From);
                if (!AddDeleted(onto.From)) return Fail(BinaryRefusal(onto.From, "delete"));
                built.Created.Add(new(onto.To, [new TextEdit(0, 0, after)], after));
            }
            else if (isCreated)
            {
                built.Created.Add(new(path, edits, after, WorkspaceContainment.StampOf(path)));
            }
            else
            {
                if (IsReadOnly(path)) return Fail($"'{Path.GetFileName(path)}' is read-only.");
                built.Modified.Add(new(path, edits, baseSnapshot.ToString(), after, storedOf(path), WorkspaceContainment.StampOf(path)));
            }
        }
        foreach ((string path, (FileText before, long? stamp)) in overwriteCreates)
        {
            built.Modified.Add(new(path, [new TextEdit(0, before.Text.Length, "")], before.Text, "", before, stamp, Overwrite: true));
        }
        foreach ((string from, string to, FileText fromBefore, FileText toBefore, long? fromStamp, long? toStamp) in overwriteRenames)
        {
            if (!deletedPaths.Contains(from))
            {
                deletedPaths.Add(from);
                built.Deleted.Add(new(from, fromBefore, fromStamp));
            }
            built.Modified.Add(new(to, [new TextEdit(0, toBefore.Text.Length, fromBefore.Text)], toBefore.Text, fromBefore.Text, toBefore, toStamp, Overwrite: true));
        }
        foreach (string path in createdPaths)
        {
            if (!built.Created.Any(c => PathNames.Same(c.Path, path)))
                built.Created.Add(new(path, [], "", WorkspaceContainment.StampOf(path)));
        }
        planResult = built;
        return true;

        static bool IsReadOnly(string path)
        {
            try { return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return true; }
        }

        static bool TryEdits(TextSnapshot snapshot, List<JsonElement> raw, out TextEdit[] edits, out string? why)
        {
            edits = [];
            why = null;
            List<TextEdit> made = [];
            try
            {
                foreach (JsonElement change in raw)
                {
                    if (!change.TryGetProperty("range", out JsonElement range) || !change.TryGetProperty("newText", out JsonElement newText)
                        || newText.ValueKind != JsonValueKind.String)
                    {
                        why = "an edit is malformed.";
                        return false;
                    }
                    made.Add(JvmSemanticEdits.Edit(snapshot, range, newText.GetString()!));
                }
            }
            catch (Exception error) when (error is InvalidDataException or FormatException or InvalidOperationException or KeyNotFoundException)
            {
                why = error.Message;
                return false;
            }
            TextEdit[] ordered = [.. made.Select((e, i) => (e, i)).OrderBy(x => x.e.Start).ThenBy(x => x.i).Select(x => x.e)];
            for (int i = 1; i < ordered.Length; i++)
            {
                if (ordered[i].Start < ordered[i - 1].Start + ordered[i - 1].Length)
                {
                    why = "its edits overlap.";
                    return false;
                }
            }
            edits = ordered;
            return true;
        }
        }
    }
}
