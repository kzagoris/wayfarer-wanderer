// After Passenger 72381699e src/Passenger.App/Endpoints/EndpointsView.cs, MIT (notices/Passenger/LICENSE): the environment,
// what sends, and the answers. Wayfarer's own: a list of what was sent in place of the routes and requests of the folder.
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App.Shell.Http;

/// <summary>What the HTTP Client window works with: its actions' titles, what runs one, the items of its rows' menu as the
/// window makes them (greyed with why), the editor's look, whether secrets may be shown now, and the line a request sent is
/// written at.</summary>
public sealed record HttpClientParts(Func<string, string> Title, Action<string> Request, Func<string, MenuItem> Item, Action<CodeEditor> Look, Func<bool> MayShowSecrets,
    Action<HttpCall> GoToSource, Action<SentRequest> TrustCertificate);

/// <summary>The HTTP Client window: the environment requests take their variables from, the requests sent in this session
/// with their answers' status and time, newest first, and the chosen one's response.</summary>
public sealed class HttpClientView : DockPanel
{
    /// <summary>What the drop-down says while no environment is chosen.</summary>
    public const string NoEnvironment = "No environment";

    private readonly HttpClientParts parts;
    private readonly ListBox list;
    private readonly ToolDropDown environments = new() { Name = "httpEnvironment" };
    private readonly EmptyState nothingSent = new("Requests you send are listed here");
    private readonly ReadOnlyObservableCollection<SentRequest> sent;
    private bool filling;

    public HttpClientView(ReadOnlyObservableCollection<SentRequest> sent, HttpClientParts parts)
    {
        this.sent = sent;
        this.parts = parts;
        environments.SelectionChanged += (_, _) =>
        {
            if (!filling)
            {
                EnvironmentChosen?.Invoke(this, Environment);
            }
        };
        ToolFlow tools = new() { Margin = new Thickness(Gaps.Small, Gaps.Hair), Spacing = Gaps.Small };
        foreach ((string action, string icon) in (ReadOnlySpan<(string, string)>)[
            (AppActions.TestEndpoint, IconKeys.Run),
            (AppActions.HttpCancel, IconKeys.Stop),
            (AppActions.HttpSendAgain, IconKeys.Rerun),
            (AppActions.HttpClearSent, IconKeys.Clear)])
        {
            tools.Children.Add(ToolButtons.Of(action, icon, parts.Title(action), parts.Request));
        }
        tools.Children.Add(ToolDropDown.Labelled("Environment", environments));
        Response = new HttpResponseView(ToolButtons.Of(AppActions.HttpSaveBody, IconKeys.Export, parts.Title(AppActions.HttpSaveBody), parts.Request), parts.Look, parts.MayShowSecrets);

        list = new ListBox { Classes = { StyleClasses.Tree }, ItemsSource = sent, Name = "httpSent" };
        ReusedRows.Use(list, Row);
        list.SelectionChanged += (_, _) => ShowChosen();
        ListKeys.Act(list, new ListActs { Open = GoToSource, Source = GoToSource });
        Action remake = ListMenus.Attach(list, () => Chosen is null ? [] : [parts.Item(AppActions.HttpSendAgain), parts.Item(AppActions.HttpSaveBody), new Separator(), ListMenus.Source(GoToSource)]);
        // What a row offers changes under it as its answer comes, so its menu is made as it is asked for.
        list.AddHandler(ContextRequestedEvent, (_, _) => remake(), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        nothingSent.Offer(AppActions.TestEndpoint, parts.Title(AppActions.TestEndpoint));
        nothingSent.ActionRequested += (_, action) => parts.Request(action);
        ((System.Collections.Specialized.INotifyCollectionChanged)sent).CollectionChanged += (_, _) => nothingSent.IsVisible = sent.Count == 0;
        nothingSent.IsVisible = sent.Count == 0;
        Children.Add(ToolBars.Top(tools));
        Children.Add(new PaneSplit(new Panel { Children = { list, nothingSent } }, Response, "2*,1,3*", "1*,1,3*"));
        ShowEnvironments([], null);
    }

    /// <summary>The person chose an environment, null for none.</summary>
    public event EventHandler<string?>? EnvironmentChosen;

    public HttpResponseView Response { get; }

    /// <summary>The request chosen in the list.</summary>
    public SentRequest? Chosen => list.SelectedItem as SentRequest;

    /// <summary>The environment chosen, null for none.</summary>
    public string? Environment => environments.SelectedIndex > 0 ? environments.SelectedItem as string : null;

    /// <summary>The environments offered, <see cref="NoEnvironment"/> first.</summary>
    public IReadOnlyList<string> Environments => environments.ItemsSource as IReadOnlyList<string> ?? [];

    public ComboBox EnvironmentBox => environments;

    /// <summary>Lists the environments the file shown has, the one chosen kept where it is among them. One no file names now
    /// (a half-written file) leaves nothing chosen until it is back, rather than choosing another or clearing it.</summary>
    public void ShowEnvironments(IReadOnlyList<string> names, string? chosen)
    {
        filling = true;
        try
        {
            environments.ItemsSource = (string[])[NoEnvironment, .. names];
            environments.SelectedIndex = chosen is null ? 0 : names.ToList().IndexOf(chosen) is >= 0 and int at ? at + 1 : -1;
            environments.IsEnabled = names.Count > 0;
            ToolTip.SetTip(environments, names.Count > 0 ? null : $"No {HttpVariables.PublicFile} is beside the file or over it");
            ToolTip.SetShowOnDisabled(environments, true);
        }
        finally
        {
            filling = false;
        }
    }

    /// <summary>Chooses a request sent and shows what came of it, as it stands.</summary>
    public void Show(SentRequest entry)
    {
        if (ReferenceEquals(Chosen, entry))
        {
            ShowChosen();
        }
        else
        {
            list.SelectedItem = entry;
        }
    }

    /// <summary>Says why a request was not sent.</summary>
    public void Refuse(string why)
    {
        list.SelectedItem = null;
        Response.Refuse(why);
    }

    private void ShowChosen()
    {
        if (Chosen is { } entry)
        {
            Response.Show(entry, () => parts.TrustCertificate(entry));
        }
        else
        {
            Response.Clear();
        }
    }

    private void GoToSource()
    {
        if (Chosen is { } entry)
        {
            parts.GoToSource(entry.Call);
        }
    }

    /// <summary>A request's row: its method, its name or URL, its answer's status in its colour, how long it took and when.</summary>
    private static Control Row()
    {
        Border method = Tags.Method(string.Empty);
        TextBlock title = ReusedRows.Names(new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
        TextBlock status = new() { Classes = { StyleClasses.Strong }, VerticalAlignment = VerticalAlignment.Center };
        TextBlock took = new() { Classes = { StyleClasses.Caption, StyleClasses.Muted }, VerticalAlignment = VerticalAlignment.Center };
        string? colour = null;
        DockPanel.SetDock(method, Dock.Left);
        DockPanel.SetDock(took, Dock.Right);
        DockPanel.SetDock(status, Dock.Right);
        DockPanel row = new() { Height = ListRow.Height, HorizontalSpacing = Gaps.Normal, Margin = new Thickness(Gaps.Normal, 0), Children = { method, took, status, title } };
        return row.Showing<SentRequest>(entry =>
        {
            Tags.WordsOf(method).Text = entry.Call.Method;
            title.Text = entry.Call.Title;
            ToolTip.SetTip(row, $"{entry.Call.Method} {entry.Call.ShownUrl}\n{entry.At.ToString("T", CultureInfo.CurrentCulture)}");
            status.Text = entry.Answer switch
            {
                null => "…",
                { Stopped: true } => "Cancelled",
                { Error: not null } => "Failed",
                { } answer => answer.Status.ToString(CultureInfo.InvariantCulture),
            };
            status.Resource(TextBlock.ForegroundProperty, ref colour, entry.Answer is null or { Stopped: true } ? TokenKeys.TextMuted : entry.Answer.Succeeded ? TokenKeys.Test_Passed : TokenKeys.Test_Failed);
            took.Text = entry.Answer is { } came ? Durations.Said(came.Elapsed) : string.Empty;
        });
    }
}
