// After Passenger 72381699e src/Passenger.App/MainWindow.Endpoints.cs and MainWindow.RequestMarks.cs, MIT
// (notices/Passenger/LICENSE): Test Request on an .http file's request. Wayfarer's own: the folder's trust and its bounds, the
// questions before a variable of the person's environment goes out or a certificate is trusted, both for the folder's
// session alone, a request sent again, and the environment drop-down. Left out: routes, criteria and Edit and Send.
using System.Collections.Immutable;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Http;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.App.Testing;

namespace WayfarerWanderer.App;

/// <summary>The HTTP client: sends the requests of the open folder's .http and .rest files and shows what comes back. Only
/// the person sends one, only from a trusted folder, one at a time; what is under way ends as the folder closes or is
/// trusted no more, and nothing sent or answered is kept past the folder's session.</summary>
public sealed partial class EditorWindow
{
    private const string HttpGroup = "HTTP Client";

    private HttpClientView? httpClientView;
    private readonly SentRequests httpSent = new();

    /// <summary>Ends what the folder's session sends.</summary>
    private CancellationTokenSource httpLifetime = new();

    /// <summary>The variables of the person's environment they let go to an origin, and the certificates they trust for one,
    /// for the folder's session.</summary>
    private ImmutableHashSet<(string Origin, string Variable)> httpGranted = [];
    private ImmutableHashSet<(string Origin, string Fingerprint)> httpCertificates = [];

    /// <summary>The environment the person chose, null for none, and the .http file last shown, whose environments are offered.</summary>
    private string? httpEnvironment;
    private string? httpFileShown;
    private int httpEnvironmentsAsked;

    /// <summary>The shown .http file as last read, for its snapshot.</summary>
    private (TextSnapshot Text, HttpFile File)? httpRead;

    /// <summary>The HTTP Client tool window, built as it is first shown.</summary>
    public HttpClientView HttpClientWindow => httpClientView ?? (HttpClientView)ToolDock[ToolWindowIds.Endpoints].Content;

    /// <summary>The question asked last before a variable of the environment is sent or a certificate trusted.</summary>
    internal ConfirmDialog? AskedOfHttp { get; private set; }

    /// <summary>The requests this folder's session sent.</summary>
    internal SentRequests HttpSent => httpSent;

    private void AddHttpClient()
    {
        ToolDock.Add(new ToolWindow(ToolWindowIds.Endpoints, "HTTP Client", IconKeys.Endpoints, MakeHttpClient, ToolAnchor.RightTop)
        {
            Action = AppActions.ShowEndpoints,
            ActionTitle = "HTTP Client Tool Window",
            Chosen = () => httpClientView?.Chosen,
        });
        Add(AppActions.TestEndpoint, "Send HTTP Request", () => SendHttpAsync(SourcePath!, Editor.CaretPosition.Line), WhyNotSendShown, ["REST Client", "Test Request", ".http"]);
        Add(AppActions.HttpSendAgain, "Send HTTP Request Again", () => SendHttpAgainAsync(httpClientView!.Chosen!), WhyNotSendAgain, ["Resend", "Repeat Request"]);
        Add(AppActions.HttpCancel, "Cancel HTTP Request", () =>
        {
            Actions.Registry.Work.Of(AppActions.TestEndpoint)?.Cancel();
            return Task.CompletedTask;
        }, () => Actions.Registry.Work.Of(AppActions.TestEndpoint) is null ? Refusals.NoHttpRequest : null, ["Stop Request"]);
        Add(AppActions.HttpSaveBody, "Save Response Body…", () => SaveHttpBodyAsync(httpClientView!.Chosen!.Answer!), WhyNotSaveBody, ["Download Response"]);
        Add(AppActions.HttpClearSent, "Clear Sent HTTP Requests", () =>
        {
            httpSent.Clear();
            return Task.CompletedTask;
        }, () => httpSent.Entries.Count == 0 ? Refusals.NoHttpSent : Actions.Registry.Work.Of(AppActions.TestEndpoint) is { } under ? ActionWork.Busy(under) : null);
        Closed += (_, _) => ResetHttpClient();

        void Add(string id, string title, Func<Task> run, Func<string?> whyNot, IReadOnlyList<string>? words = null) =>
            Actions.Registry.Add(new IdeAction(id, title, HttpGroup, _ => IdeErrors.Observe(run())) { WhyNot = _ => whyNot(), Words = words ?? [] });
    }

    private HttpClientView MakeHttpClient()
    {
        HttpClientView view = httpClientView = new HttpClientView(httpSent.Entries, new HttpClientParts(
            id => Actions.Registry[id]!.Title,
            id => RunFromMenu(id),
            id => Shell.ToolWindows.ListMenus.Keyed(Actions.Registry[id]!.Title, id, () => RunFromMenu(id),
                Actions.Registry.WhyNot(id, new ActionContext(Editor, null, ToolDock[ToolWindowIds.Endpoints]))),
            TakeLookOfCode,
            () =>
            {
                if (AgentActs)
                {
                    StatusText = Refusals.HttpSecretsByThePerson;
                }
                return !AgentActs;
            },
            call => NavigateTo(call.File, new TextPosition(call.Line, 0)),
            entry => IdeErrors.Observe(TrustHttpCertificateAsync(entry))));
        view.EnvironmentChosen += (_, chosen) => httpEnvironment = chosen;
        ActionButtons.ShowMarked(view, Actions.Registry);
        RefreshHttpEnvironments();
        return view;
    }

    /// <summary>Lets go of all the folder's session had of requests: what is under way ends, and what was sent, allowed and
    /// chosen is forgotten.</summary>
    private void ResetHttpClient()
    {
        CancelHttp();
        httpSent.Clear();
        httpGranted = [];
        httpCertificates = [];
        httpEnvironment = null;
        httpFileShown = null;
        httpRead = null;
        httpEnvironmentsAsked++;
        httpClientView?.ShowEnvironments([], null);
        httpClientView?.Response.Clear();
    }

    /// <summary>Ends what is under way: the folder is closed, or trusted no more.</summary>
    private void CancelHttp()
    {
        CancellationTokenSource ended = httpLifetime;
        httpLifetime = new CancellationTokenSource();
        ended.Cancel();
        ended.Dispose();
    }

    /// <summary>Trust taken back ends what is under way.</summary>
    private void HttpFollowsTrust()
    {
        if (Session is { IsTrusted: false })
        {
            CancelHttp();
        }
    }

    /// <summary>The file shown changed: an .http file's environments are the ones offered from now on.</summary>
    private void HttpFollowsFile()
    {
        if (SourcePath is { } path && HttpFile.Is(path))
        {
            httpFileShown = path;
            RefreshHttpEnvironments();
        }
    }

    /// <summary>Files changed on disk: an environment file among them is read again.</summary>
    private void HttpFilesChanged(IReadOnlyList<string>? paths)
    {
        if (paths is null || paths.Any(HttpVariables.IsEnvFile))
        {
            RefreshHttpEnvironments();
        }
    }

    private void RefreshHttpEnvironments()
    {
        if (httpClientView is not null)
        {
            IdeErrors.Observe(ReadHttpEnvironmentsAsync());
        }
    }

    private async Task ReadHttpEnvironmentsAsync()
    {
        int asked = ++httpEnvironmentsAsked;
        if (Session is not { Root: var root } || httpFileShown is not { } path)
        {
            return;
        }
        IReadOnlyDictionary<string, string> typed = TypedHttpEnvironments();
        IReadOnlyList<string> names = await BackgroundWork.Run(() => HttpVariables.Environments(path, root, typed));
        if (asked == httpEnvironmentsAsked && !closing)
        {
            httpClientView?.ShowEnvironments(names, httpEnvironment);
        }
    }

    /// <summary>The open environment files' unsaved text, which goes before the disk's, each by its name in its folder as the
    /// disk has that.</summary>
    private Dictionary<string, string> TypedHttpEnvironments() =>
        documents.Values.Where(d => d.IsModified && HttpVariables.IsEnvFile(d.Path))
            .GroupBy(d => Path.Combine(PathNames.Canonical(Path.GetDirectoryName(d.Path)!), Path.GetFileName(d.Path)), PathNames.Comparer)
            .ToDictionary(g => g.Key, g => g.First().Document.Snapshot.ToString(), PathNames.Comparer);

    /// <summary>The shown .http file's requests, read once for each text it has.</summary>
    private HttpFile ShownHttp(string path)
    {
        TextSnapshot text = Editor.Document.Snapshot;
        if (httpRead is not { } read || !ReferenceEquals(read.Text, text) || read.File.Path != path)
        {
            httpRead = read = (text, HttpFile.Parse(path, text.ToString()));
        }
        return read.File;
    }

    private string? WhyNotSendShown() => !Editor.IsVisible || SourcePath is not { } path || !HttpFile.Is(path) ? Refusals.NoHttpFile
        : ShownHttp(path).At(Editor.CaretPosition.Line) is null ? Refusals.NoHttpRequestHere : WhyNotSendFrom(path);

    /// <summary>Why a request written in a file may not be sent now, the same for one sent again: whoever asks is an agent, no
    /// folder is open or trusted, the file is not the folder's, or another is under way.</summary>
    private string? WhyNotSendFrom(string path) => AgentActs ? Refusals.HttpByThePerson
        : Session is not { } session ? Refusals.NoFolder
        : !session.IsTrusted ? Refusals.Untrusted
        : !PathNames.IsUnder(PathNames.Canonical(path), PathNames.Canonical(session.Root)) ? Refusals.HttpFileOutside(Path.GetFileName(path))
        : Actions.Registry.Work.Of(AppActions.TestEndpoint) is { } under ? ActionWork.Busy(under) : null;

    private string? WhyNotSendAgain() => httpClientView?.Chosen is not { } chosen ? Refusals.NoHttpChosen : WhyNotSendFrom(chosen.Call.File);

    private string? WhyNotSaveBody() => AgentActs ? Refusals.AsksThePerson : httpClientView?.Chosen is not { } chosen ? Refusals.NoHttpChosen
        : chosen.Answer is not { Error: null } answer ? Refusals.NoHttpBody
        : answer.LetGo ? Refusals.HttpBodyLetGo : answer.Bytes.Length == 0 ? Refusals.NoHttpBody : answer.Cut ? Refusals.HttpBodyCut(Sizes.Said(answer.Size)) : null;

    /// <summary>Sends the request a line of the shown file is in, as the editor has it, and shows what comes back.</summary>
    internal async Task SendHttpAsync(string path, int line)
    {
        if (!PathNames.Same(SourcePath ?? string.Empty, path) || ShownHttp(path) is not { } file || file.At(line) is not { } request)
        {
            StatusText = Refusals.NoHttpRequestHere;
            return;
        }
        if (WhyNotSendFrom(path) is { } refused)
        {
            StatusText = refused;
            return;
        }
        ProjectSession session = Session!;
        using Working? working = Actions.Registry.Work.Begin(AppActions.TestEndpoint, $"Sending {request.Title}…");
        if (working is null)
        {
            return;
        }
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(working.Stopping, httpLifetime.Token);
        ToolDock.Show(ToolWindowIds.Endpoints);
        FileRequests requests = new([.. file.Requests.Select(r => r.Name).Where(n => n.Length > 0)], httpSent.Of(path));
        IReadOnlyDictionary<string, string> typed = TypedHttpEnvironments();
        string? environment = httpEnvironment;
        (HttpCall? call, string? problem) = await BackgroundWork.Run(() =>
        {
            IEnumerable<string> texts = [request.Url, request.Body, .. request.Headers.SelectMany(h => (string[])[h.Key, h.Value])];
            if (HttpVariables.WhyUnread(file, session.Root, requests, texts, typed) is { } unread)
            {
                return ((HttpCall?)null, unread);
            }
            HttpVariableSet variables = HttpVariables.For(file, environment, session.Root, typed);
            (HttpCall? made, string? why) = HttpCall.Prepare(request, variables.Values, session.Root, requests);
            // A file of variables that could not be read is why one of them has no value.
            return (made, why is null || variables.Problems.Count == 0 ? why : $"{why}. {string.Join(". ", variables.Problems)}");
        });
        if (!StillSends(session, stop.Token))
        {
            return;
        }
        if (call is null)
        {
            HttpClientWindow.Refuse(problem!);
            working.Tell(false, problem!);
            return;
        }
        await ExchangeAsync(session, call, working, stop.Token);
    }

    /// <summary>Sends a request sent before as it went then, its variables' values and all.</summary>
    internal async Task SendHttpAgainAsync(SentRequest entry)
    {
        if (WhyNotSendFrom(entry.Call.File) is { } refused)
        {
            StatusText = refused;
            return;
        }
        using Working? working = Actions.Registry.Work.Begin(AppActions.TestEndpoint, $"Sending {entry.Call.Title}…");
        if (working is null)
        {
            return;
        }
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(working.Stopping, httpLifetime.Token);
        ToolDock.Show(ToolWindowIds.Endpoints);
        await ExchangeAsync(Session!, entry.Call, working, stop.Token);
    }

    private bool StillSends(ProjectSession session, CancellationToken stop) =>
        !closing && !stop.IsCancellationRequested && ReferenceEquals(Session, session) && session.IsTrusted;

    private async Task ExchangeAsync(ProjectSession session, HttpCall call, Working working, CancellationToken stop)
    {
        string[] asks = [.. call.Environment.Except(call.Unset).Where(v => !httpGranted.Contains((call.Origin, v)))];
        if (asks.Length > 0)
        {
            string names = string.Join(", ", asks);
            bool agreed = await AskOfHttpAsync("Send Environment Variables", $"{call.Title} sends {names} from your own environment to {call.Origin}. Send {(asks.Length == 1 ? "it" : "them")} there until this folder closes?", "Send", stop);
            if (!StillSends(session, stop))
            {
                return;
            }
            if (!agreed)
            {
                HttpClientWindow.Refuse($"Not sent: {names} would have gone to {call.Origin}");
                working.Tell(false, "Not sent");
                return;
            }
            httpGranted = httpGranted.Union(asks.Select(v => (call.Origin, v)));
        }
        ImmutableHashSet<(string, string)> certificates = httpCertificates;
        SentRequest entry = httpSent.Add(call);
        HttpClientWindow.Show(entry);
        HttpAnswer answer;
        try
        {
            answer = await BackgroundWork.Run(() => HttpSender.SendAsync(call, (origin, fingerprint) => certificates.Contains((origin, fingerprint)), stop));
        }
        catch (OperationCanceledException)
        {
            answer = new HttpAnswer { Error = "Cancelled", Stopped = true, Elapsed = DateTime.Now - entry.At };
        }
        if (closing || !ReferenceEquals(Session, session))
        {
            return;
        }
        if (call.Unset.Count > 0 && answer.Error is null)
        {
            answer = answer with { Notes = [.. answer.Notes, $"Not set in your environment, so sent empty: {string.Join(", ", call.Unset)}"] };
        }
        httpSent.Answered(entry, answer);
        if (ReferenceEquals(httpClientView?.Chosen, entry))
        {
            httpClientView.Show(entry);
        }
        string said = answer.Error ?? $"{answer.Status} {answer.Reason}".TrimEnd();
        StatusText = $"{call.Title}: {said}";
        working.Tell(answer.Error is null, said);
    }

    /// <summary>Asks the person, the question closing unanswered as what it is about ends.</summary>
    private async Task<bool> AskOfHttpAsync(string title, string question, string yes, CancellationToken ends)
    {
        ConfirmDialog asked = AskedOfHttp = new ConfirmDialog(title, question, yes) { EnterAgrees = false, PersonsAlone = Refusals.HttpByThePerson };
        Task<bool> answered = asked.ShowDialog<bool>(this);
        using (ends.Register(() => UiThread.Post(() =>
        {
            if (!answered.IsCompleted)
            {
                asked.Close(false);
            }
        })))
        {
            return await answered;
        }
    }

    /// <summary>Trusts the certificate an exchange was refused for, that one and for that server alone, once the person says
    /// so, and sends the request again.</summary>
    internal async Task TrustHttpCertificateAsync(SentRequest entry)
    {
        if (entry.Answer?.Certificate is not { } certificate)
        {
            return;
        }
        if (WhyNotSendFrom(entry.Call.File) is { } refused)
        {
            StatusText = refused;
            return;
        }
        ProjectSession session = Session!;
        CancellationToken ends = httpLifetime.Token;
        bool agreed = await AskOfHttpAsync("Trust Certificate",
            $"The certificate of {certificate.Origin} is not trusted: {certificate.Why}.\n\nFor: {certificate.Subject}\nGiven by: {certificate.Issuer}\nSHA-256: {certificate.Fingerprint}\n\n"
            + "Someone between you and the server could read and change what is sent. Trust this certificate for this server until the folder closes?", "Trust and Send", ends);
        if (agreed && StillSends(session, ends))
        {
            httpCertificates = httpCertificates.Add((certificate.Origin, certificate.Fingerprint));
            await SendHttpAgainAsync(entry);
        }
    }

    private async Task SaveHttpBodyAsync(HttpAnswer answer)
    {
        string name = answer.FileName;
        string extension = Path.GetExtension(name).TrimStart('.');
        if (await Pickers.SaveAsync(this, "Save Response Body", name, extension, Pickers.Type("Response body", [$"*.{extension}"]), Session?.Root) is not { } path)
        {
            return;
        }
        try
        {
            await SaveHttpBodyAsync(answer, path);
            if (closing)
            {
                return;
            }
            StatusText = $"Saved {Sizes.Said(answer.Size)} to {path}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusText = $"The body was not saved: {SystemFailures.Of(error).Shown}";
        }
    }

    private static readonly System.Text.UTF8Encoding HttpBodyEncoding = new(false);

    /// <summary>Writes a body's bytes as they came, whole beside the file and then in its place.</summary>
    internal static Task SaveHttpBodyAsync(HttpAnswer answer, string path) => BackgroundWork.Run(() => FileText.WriteAsync(path, HttpBodyEncoding, stream => stream.WriteAsync(answer.Bytes).AsTask(), (_, put) =>
    {
        put(null);
        return Task.CompletedTask;
    }));

    /// <summary>The Send mark's menu item beside a request of an .http file.</summary>
    private Avalonia.Controls.MenuItem HttpMarkItem(RunMark mark) => Shell.ToolWindows.ListMenus.Item($"Send '{mark.Label}'", () => IdeErrors.Observe(SendHttpAsync(mark.Path, mark.Line)), WhyNotSendFrom(mark.Path));
}
