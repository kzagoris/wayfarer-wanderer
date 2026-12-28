// From Passenger 32c967849 src/Passenger.App/Containers/EngineChecks.cs, MIT (notices/Passenger/LICENSE): BuildKit's checks
// of a Dockerfile and what carries both checks to the window. Left out: Docker Scout's marks on FROM lines, and fixes.
using System.Text.Json;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Languages;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Shell.Containers;

/// <summary>What the person's container engine says of the open Dockerfiles and compose files, through its own CLI:
/// BuildKit's build checks on a Dockerfile (<see cref="DockerfileCheck"/>), run as it opens and is saved, and Compose's own
/// reading of a compose file (<see cref="ComposeCheck"/>), once typing pauses too. Each check's problems are told to the
/// window (<paramref name="show"/>) for the text they were found in, and dropped when that text moved on meanwhile. Nothing
/// is asked for a file of a folder not trusted, or with no engine that can check it. A UI-thread object.</summary>
/// <param name="engine">The window's engine.</param>
/// <param name="buildKit">Whether BuildKit checks Dockerfiles (Settings' Check Dockerfiles with BuildKit).</param>
/// <param name="show">Shows a file's problems in place of those shown for it.</param>
public sealed class ContainerFileChecks(Func<ContainerEngine> engine, Func<bool> buildKit, Action<OpenDocument, IReadOnlyList<JvmDiagnostic>> show) : IDisposable
{
    private Func<ContainerEngine> Engine { get; } = engine;

    private Func<bool> BuildKit { get; } = buildKit;

    private Action<OpenDocument, IReadOnlyList<JvmDiagnostic>> Show { get; } = show;

    private readonly Dictionary<OpenDocument, Check> checks = [];
    private bool disposed;

    /// <summary>Whether the engine has something to say of a file by its name: a Dockerfile, or a compose file.</summary>
    public static bool Takes(string path) => Language.ForPath(path) == Language.Dockerfile || ComposeFiles.IsCompose(path);

    /// <summary>Checks an open file the engine has something to say of, now and as it changes; none already checked.</summary>
    public void Attach(OpenDocument document)
    {
        UiThread.Check();
        if (disposed || checks.ContainsKey(document) || !Takes(document.Path) || !WorkspaceTrust.Trusts(document.Path))
        {
            return;
        }
        Check check = new(this, document);
        checks[document] = check;
        check.Run();
    }

    /// <summary>Lets a closed file go, its problems with it.</summary>
    public void Detach(OpenDocument document)
    {
        UiThread.Check();
        if (checks.Remove(document, out Check? check))
        {
            check.Dispose();
            Show(document, []);
        }
    }

    /// <summary>Checks every file again: the engine started or stopped, its CLI was chosen anew, or a setting changed.</summary>
    public void RunAll()
    {
        UiThread.Check();
        foreach (Check check in checks.Values)
        {
            check.Run();
        }
    }

    public void Dispose()
    {
        UiThread.Check();
        disposed = true;
        foreach (Check check in checks.Values)
        {
            check.Dispose();
        }
        checks.Clear();
    }

    /// <summary>A problem of a file at a range of its text.</summary>
    internal static JvmDiagnostic Found(string path, TextSnapshot text, TextRange range, JvmDiagnosticSeverity severity, string message, string? code, string source)
    {
        TextPosition start = text.GetPosition(range.Start);
        TextPosition end = text.GetPosition(range.End);
        return new JvmDiagnostic(path, start.Line, start.Column, end.Line, end.Column, severity, message, code, source);
    }

    /// <summary>Lines of a text as a marker spans them: from the first's first character that is no space to the last's end.</summary>
    internal static TextRange Lines(TextSnapshot text, int first, int last)
    {
        first = Math.Clamp(first, 0, text.LineCount - 1);
        last = Math.Clamp(last, first, text.LineCount - 1);
        string opening = text.GetLineText(first);
        int to = text.GetLine(last).Start + text.GetLineText(last).TrimEnd().Length;
        int from = Math.Min(text.GetLine(first).Start + opening.Length - opening.TrimStart().Length, to);
        return new TextRange(from, to - from);
    }

    /// <summary>One open file's check, one at a time, a later one in place of the one under way.</summary>
    private sealed class Check : IDisposable
    {
        /// <summary>How long typing must pause before a compose file is checked again.</summary>
        private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(500);

        private readonly ContainerFileChecks owner;
        private readonly OpenDocument document;
        private readonly Debounce later;
        private CancellationTokenSource? running;
        private bool gone;

        public Check(ContainerFileChecks owner, OpenDocument document)
        {
            this.owner = owner;
            this.document = document;
            later = new Debounce(Settle, () =>
            {
                Run();
                return Task.CompletedTask;
            });
            document.Text.Changed += OnChanged;
            document.Saved += OnSaved;
        }

        private bool IsCompose => ComposeFiles.IsCompose(document.Path);

        public void Run()
        {
            if (gone)
            {
                return;
            }
            later.Stop();
            running?.Cancel();
            running = null;
            // Trust may have been taken back since the file was opened.
            if (!WorkspaceTrust.Trusts(document.Path) || !IsCompose && !owner.BuildKit())
            {
                owner.Show(document, []);
                return;
            }
            running = new CancellationTokenSource();
            IdeErrors.Observe(RunAsync(document.Text.Snapshot, document.Text.Version, running));
        }

        private async Task RunAsync(TextSnapshot text, int version, CancellationTokenSource cancel)
        {
            string path = document.Path;
            bool compose = IsCompose;
            IReadOnlyList<JvmDiagnostic> found = [];
            try
            {
                ContainerEngine asked = owner.Engine();
                found = await BackgroundWork.Run(() => compose ? ComposeCheck.CheckAsync(asked, path, text, cancel.Token)
                    : DockerfileCheck.CheckAsync(asked, path, text, cancel.Token), cancel.Token);
            }
            catch (OperationCanceledException)
            {
                // Another check took its place, or the file was let go.
                return;
            }
            catch (Exception failed) when (failed is JsonException || ChildFailures.Of(failed))
            {
                IdeErrors.Write($"The container engine could not check {path}: {failed.Message}");
            }
            finally
            {
                if (running == cancel)
                {
                    running = null;
                }
                cancel.Dispose();
            }
            // Typed over while it ran: a compose file is checked again as typed, a Dockerfile at its next save.
            if (!gone && document.Text.Version == version && document.Path == path)
            {
                owner.Show(document, found);
            }
        }

        private void OnChanged(object? sender, DocumentChangedEventArgs e)
        {
            if (IsCompose)
            {
                later.Restart();
            }
        }

        private void OnSaved(object? sender, EventArgs e) => Run();

        public void Dispose()
        {
            gone = true;
            later.Stop();
            running?.Cancel();
            running = null;
            document.Text.Changed -= OnChanged;
            document.Saved -= OnSaved;
        }
    }
}

/// <summary>BuildKit's build checks on a Dockerfile, through the person's engine: <c>docker buildx build --call=check -</c>
/// on its text (its syntax directive blanked, <see cref="BuiltIn"/>), no build, no context, on the context's own builder and
/// frontend (never a builder container or a frontend image started for it). Each rule a line breaks is a warning; a build
/// error is said too, but not a registry out of reach (BuildKit reads each base image's metadata, so offline it checks
/// nothing).</summary>
internal static class DockerfileCheck
{
    /// <summary>How long a check may take: reading a base image's metadata from its registry the first time included.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    /// <summary>What BuildKit finds wrong with a text, off the UI thread; nothing on an engine with no BuildKit.</summary>
    public static async Task<IReadOnlyList<JvmDiagnostic>> CheckAsync(ContainerEngine engine, string path, TextSnapshot snapshot, CancellationToken cancel)
    {
        EngineState state = await engine.StateAsync(cancel: cancel);
        if (state.IsPodman || state.IsWslc || state.Status is not (EngineStatus.Ready or EngineStatus.NoCompose) || state.BuildxVersion is null
            || BuiltIn(snapshot.ToString()) is not { } text)
        {
            return [];
        }
        List<string> words = ["buildx", "build", "--progress=quiet", "--call=check,format=json"];
        if (state.Context is { Length: > 0 } context)
        {
            words.AddRange(["--builder", context]);
        }
        words.Add("-");
        System.Diagnostics.ProcessStartInfo start = engine.Command(words, Path.GetDirectoryName(path));
        start.Environment.Remove("BUILDKIT_SYNTAX");
        ChildResult result = await ChildProcesses.RunAsync(start, text, Limit, cancel, answers: [1], mostOutput: ContainerEngine.MostOutput);
        if (!result.Output.TrimStart().StartsWith('{'))
        {
            // An older buildx (before --call), or a builder that would not start: nothing to show, said in the log.
            IdeErrors.Write($"BuildKit's checks could not run on {path}: {ContainerEngine.Said(result)}");
            return [];
        }
        return Read(result.Output, path, snapshot);
    }

    /// <summary>The problems in BuildKit's answer: its rules' warnings and a build error it should say.</summary>
    internal static IReadOnlyList<JvmDiagnostic> Read(string answer, string path, TextSnapshot snapshot)
    {
        using JsonDocument read = JsonDocument.Parse(answer);
        JsonElement root = read.RootElement;
        List<JvmDiagnostic> found = [];
        foreach (JsonElement warning in JsonMembers.Items(root, "warnings"))
        {
            string? rule = JsonMembers.Scalar(warning, "ruleName");
            string said = JsonMembers.Scalar(warning, "detail") ?? JsonMembers.Scalar(warning, "description") ?? rule ?? "A build check failed";
            found.Add(ContainerFileChecks.Found(path, snapshot, At(snapshot, warning), JvmDiagnosticSeverity.Warning, said, rule, "BuildKit"));
        }
        if (JsonMembers.Object(root, "buildError") is { } error && JsonMembers.Scalar(error, "message") is { } message && Shown(message))
        {
            found.Add(ContainerFileChecks.Found(path, snapshot, At(snapshot, error), JvmDiagnosticSeverity.Error, message, null, "BuildKit"));
        }
        return found;
    }

    /// <summary>The text BuildKit is given: its <c>syntax</c> parser directive (<c># syntax=</c>, or the <c>// syntax=</c>
    /// BuildKit reads too) blanked, each of its characters a space so lines and columns stay, so the engine's own Dockerfile
    /// frontend checks it and no frontend image the file names is pulled and run; its <c>check</c> and <c>escape</c>
    /// directives kept. Null for a text BuildKit would read whole as a JSON directive, which no Dockerfile is.</summary>
    internal static string? BuiltIn(string text)
    {
        // BuildKit passes over a byte-order mark and a first line that is a shebang before it looks for directives.
        int start = text.StartsWith('﻿') ? 1 : 0;
        if (text.AsSpan(start).StartsWith("#!", StringComparison.Ordinal))
        {
            int shebang = text.IndexOf('\n', start);
            start = shebang < 0 ? text.Length : shebang + 1;
        }
        char[]? blanked = null;
        // Directives are the lines from the top that are each one; what either of BuildKit's two forms finds is among them.
        for (int line = start; line < text.Length;)
        {
            int end = text.IndexOf('\n', line);
            int stop = end < 0 ? text.Length : end;
            ReadOnlySpan<char> content = text.AsSpan(line, stop - line).TrimEnd('\r');
            if (Directive(content) is not { } name)
            {
                break;
            }
            if (name.Equals("syntax", StringComparison.OrdinalIgnoreCase))
            {
                blanked ??= text.ToCharArray();
                Array.Fill(blanked, ' ', line, content.Length);
            }
            line = stop + 1;
        }
        string given = blanked is null ? text : new string(blanked);
        // Asked of what is given, not of what was written: a directive blanked may have stood before the JSON.
        return given.AsSpan(start).TrimStart(" \t\r\n").StartsWith("{", StringComparison.Ordinal) ? null : given;
    }

    /// <summary>The name of the parser directive a line is (<c># name=value</c>, or <c>// name=value</c>), else null; read
    /// more loosely than BuildKit's own pattern, so whatever it takes for one is one here.</summary>
    private static string? Directive(ReadOnlySpan<char> line)
    {
        // Any white space, as BuildKit passes over it: a lone carriage return or a no-break space too.
        line = line.TrimStart();
        if (line.StartsWith("//", StringComparison.Ordinal))
        {
            line = line[2..];
        }
        else if (line.StartsWith("#", StringComparison.Ordinal))
        {
            line = line[1..];
        }
        else
        {
            return null;
        }
        line = line.TrimStart();
        int name = 0;
        while (name < line.Length && (char.IsAsciiLetter(line[name]) || (name > 0 && char.IsAsciiDigit(line[name]))))
        {
            name++;
        }
        ReadOnlySpan<char> rest = line[name..].TrimStart();
        return name > 0 && rest.StartsWith("=", StringComparison.Ordinal) && rest.Length > 1 ? line[..name].ToString() : null;
    }

    /// <summary>The lines a finding's first range names (from 1), else the file's first line.</summary>
    private static TextRange At(TextSnapshot text, JsonElement found)
    {
        int first = 1;
        int last = 1;
        if (JsonMembers.Items(JsonMembers.Object(found, "location"), "ranges") is [var range, ..])
        {
            first = LineOf(range, "start") ?? 1;
            last = LineOf(range, "end") ?? first;
        }
        return ContainerFileChecks.Lines(text, first - 1, last - 1);

        static int? LineOf(JsonElement range, string end) => JsonMembers.Number(JsonMembers.Object(range, end), "line") is int n and > 0 ? n : null;
    }

    /// <summary>Whether a build error is the check's to say: not a registry the engine could not reach.</summary>
    private static bool Shown(string message) =>
        !((string[])["dial tcp", "no such host", "i/o timeout", "connection refused", "network is unreachable", "TLS handshake timeout",
            "context deadline exceeded", "server misbehaving", "connection reset"]).Any(n => message.Contains(n, StringComparison.OrdinalIgnoreCase));
}
