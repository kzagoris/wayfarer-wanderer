// After Passenger 72381699e src/Passenger.App/Endpoints/ResponseView.cs, MIT (notices/Passenger/LICENSE): an answer's
// status, time, size, body and headers. Wayfarer's own: the body in a read-only editor, coloured by its language, the
// request as it was sent beside it, and secrets as dots until the person shows them.
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Languages;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App.Shell.Http;

/// <summary>What of an exchange is shown.</summary>
public enum HttpPart
{
    Body,
    Headers,
    Request,
}

/// <summary>What came of a request: its status, time and size, then its body, its headers or the request as it was sent;
/// or why nothing came, with an offer that mends it where one does. A header that carries a secret is dots until Show
/// Secrets.</summary>
public sealed class HttpResponseView : DockPanel
{
    private readonly TextBlock status = new() { Classes = { StyleClasses.Strong }, VerticalAlignment = VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
    private readonly WrappingWords notes = new() { Classes = { StyleClasses.Caption }, Margin = new Thickness(Gaps.Normal, 0, Gaps.Normal, Gaps.Small), IsVisible = false, [DockProperty] = Dock.Top };
    private readonly WrappingWords failure = new() { Classes = { StyleClasses.Strong }, Margin = new Thickness(Gaps.Normal), IsVisible = false, VerticalAlignment = VerticalAlignment.Top };
    private readonly Segments<HttpPart> parts = new();
    private readonly ToggleButton secrets = Segments.Toggle("Show Secrets");
    private readonly EmptyState empty = new("Send a request to see its response here");
    private readonly Banner offer = Banner.Wrapping();
    private readonly Button mend;
    private readonly Border head;
    private Action? mending;

    /// <param name="save">The button that saves the body.</param>
    /// <param name="look">Has the editor take the person's font and settings.</param>
    /// <param name="mayShow">Whether secrets may be shown to whoever asks now: the person, never an agent.</param>
    public HttpResponseView(Button save, Action<CodeEditor> look, Func<bool> mayShow)
    {
        Editor = new CodeEditor { IsReadOnly = true, ReadOnlyWhy = Refusals.OnlyToRead, ShowErrorStripe = false, LineCommentPrefix = null };
        AutomationProperties.SetName(Editor, "Response");
        look(Editor);
        parts.Add(HttpPart.Body, "Body", "httpBodyTab");
        parts.Add(HttpPart.Headers, "Headers", "httpHeadersTab");
        parts.Add(HttpPart.Request, "Request", "httpRequestTab");
        parts.Choice = HttpPart.Body;
        parts.Chosen += (_, part) =>
        {
            parts.Choice = part;
            ShowPart();
        };
        secrets.Name = "httpShowSecrets";
        ToolTip.SetTip(secrets, "Show the credentials these headers carry");
        secrets.IsCheckedChanged += (_, _) =>
        {
            if (secrets.IsChecked == true && !mayShow())
            {
                secrets.IsChecked = false;
                return;
            }
            ShowPart();
        };
        head = ToolBars.Top(new ToolFlow { Spacing = Gaps.Small, Margin = new Thickness(Gaps.Normal, Gaps.Hair), Children = { status, parts, secrets, save } });
        mend = offer.Link("Trust…", () => mending?.Invoke());
        mend.Name = "httpTrustCertificate";
        Children.Add(offer);
        Children.Add(head);
        Children.Add(notes);
        Children.Add(new Panel { Children = { Editor, failure, empty } });
        Clear();
    }

    /// <summary>The text shown: a body, headers, or a request.</summary>
    public CodeEditor Editor { get; }

    /// <summary>The request shown, null before any.</summary>
    public SentRequest? Shown { get; private set; }

    /// <summary>The status line, or why nothing came; null before any request.</summary>
    public string? Said => failure.IsVisible ? failure.Text : head.IsVisible ? status.Text : null;

    /// <summary>What the banner over the answer offers, null while it offers nothing.</summary>
    public string? Offered => offer.Said;

    /// <summary>What it notes of how the answer came, null for nothing.</summary>
    public string? Noted => notes.IsVisible ? notes.Text : null;

    public HttpPart Part
    {
        get => parts.Choice;
        set
        {
            parts.Choice = value;
            ShowPart();
        }
    }

    public void Clear()
    {
        Shown = null;
        Lay(failed: null, answered: false);
        empty.IsVisible = true;
    }

    /// <summary>A request that was not sent, and why.</summary>
    public void Refuse(string why)
    {
        Shown = null;
        Lay(failed: why, answered: false);
    }

    /// <summary>A request sent and what came of it so far, with what trusts the certificate it was refused for.</summary>
    public void Show(SentRequest entry, Action? trust)
    {
        if (!ReferenceEquals(entry, Shown))
        {
            // Shown once is for the exchange it was asked of.
            secrets.IsChecked = false;
        }
        Shown = entry;
        if (entry.Answer is not { } answer)
        {
            Lay(null, answered: true);
            Say($"Sending {entry.Call.Title}…", TokenKeys.TextMuted);
            ShowPart();
            return;
        }
        if (answer.Error is { } error)
        {
            Lay($"{error} ({Durations.Said(answer.Elapsed)})", answered: false, answer.Stopped ? TokenKeys.TextMuted : TokenKeys.Test_Failed);
            if (answer.Certificate is { } certificate && trust is not null)
            {
                mending = trust;
                offer.Say($"{certificate.Origin} shows a certificate for {certificate.Subject}, given by {certificate.Issuer}. Trust it only if you know this server.");
            }
            return;
        }
        Lay(null, answered: true);
        Say(string.Create(CultureInfo.InvariantCulture, $"{answer.Status} {answer.Reason}  ·  {Durations.Said(answer.Elapsed)}  ·  {Sizes.Said(answer.Size)}{(answer.Cut ? " read" : string.Empty)}"),
            answer.Succeeded ? TokenKeys.Test_Passed : TokenKeys.Test_Failed);
        notes.Text = string.Join("\n", answer.Notes);
        notes.IsVisible = answer.Notes.Count > 0;
        ShowPart();
    }

    private void Say(string words, string colour)
    {
        status.Text = words;
        status.Bind(TextBlock.ForegroundProperty, status.GetResourceObservable(colour));
        ToolTip.SetTip(status, words);
    }

    private void Lay(string? failed, bool answered, string colour = TokenKeys.Test_Failed)
    {
        offer.Say(null);
        mending = null;
        empty.IsVisible = false;
        notes.IsVisible = false;
        failure.Text = failed;
        failure.IsVisible = failed is not null;
        failure.Bind(TextBlock.ForegroundProperty, failure.GetResourceObservable(colour));
        head.IsVisible = answered;
        Editor.IsVisible = answered;
        if (!answered)
        {
            Put(string.Empty, "body.txt");
        }
    }

    private void ShowPart()
    {
        if (Shown is not { } entry || !Editor.IsVisible)
        {
            return;
        }
        secrets.IsVisible = parts.Choice != HttpPart.Body;
        bool open = secrets.IsChecked == true;
        switch (parts.Choice)
        {
            case HttpPart.Headers when entry.Answer is { } answer:
                Put(string.Create(CultureInfo.InvariantCulture, $"{answer.Version} {answer.Status} {answer.Reason}\n")
                    + string.Join("\n", answer.Headers.Select(h => $"{h.Key}: {(open ? h.Value : RequestSecrets.Header(h.Key, h.Value))}")), "headers.txt");
                break;
            case HttpPart.Request:
                HttpCall call = entry.Call;
                string body = open ? call.WrittenBody : call.ShownBody;
                Put($"{call.Method} {(open ? call.Url.AbsoluteUri : call.ShownUrl)}\n"
                    + string.Concat(call.Headers.Select(h => $"{h.Name}: {(open ? h.Value : h.Shown)}\n"))
                    + (body.Length == 0 ? string.Empty : "\n" + TextCuts.To(body, HttpAnswer.MostShown)), "request.http");
                break;
            default:
                Put(entry.Answer?.Pretty ?? string.Empty, entry.Answer?.PrettyAs ?? "body.txt");
                break;
        }
    }

    /// <summary>Text in the editor, coloured by the language a file of the name is in.</summary>
    private void Put(string text, string name)
    {
        (Editor.Highlighter as IDisposable)?.Dispose();
        Editor.Highlighter = null;
        TextDocument document = new(text);
        Editor.Show(document, SelectionSet.Single(0), default);
        Editor.Highlighter = Highlighters.ForPath(name, document);
    }
}
