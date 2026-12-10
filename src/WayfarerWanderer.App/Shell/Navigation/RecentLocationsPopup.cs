// From Passenger 914d39e52 src/Passenger.App/Navigation/RecentLocationsPopup.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words; IntelliJ IDEA's "Show changed only" for upstream's "edited only"; a place's lines drawn in the
// code's font, its own line strong, rather than by a read-only editor in the file's colours.
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using WayfarerWanderer.App.Shell.Explorer;

namespace WayfarerWanderer.App.Shell.Navigation;

/// <summary>A place Recent Locations shows: where it is, its file's name, the type and member it is in when known, and its
/// line with those either side as the file has them (the first of them <see cref="FirstLine"/>, from zero).</summary>
public sealed record RecentLocation(RecentPlace Place, string Name, string? Member, int FirstLine, string Lines)
{
    /// <summary>The line its row marks and goes to: the place's own, or a closed file's last where the file now ends before
    /// it. The place itself is kept as it is, so forgetting the row forgets it.</summary>
    public int ShownLine { get; init; } = Place.Line;

    /// <summary>What tells its file apart from another of its name among the places shown (its folder), null where none
    /// shares its name.</summary>
    public string? Told { get; init; }

    /// <summary>Its file's name as its row says it, told apart from another of its name ("Main.java (src/test/java)").</summary>
    public string Named => Told is { } told ? $"{Name} ({told})" : Name;

    /// <summary>Whether a query typed into the popup finds it: in its file's name or what tells it apart, what it is in, or its code.</summary>
    public bool Matches(string query) =>
        query.Length == 0
        || Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Told?.Contains(query, StringComparison.OrdinalIgnoreCase) == true
        || Member?.Contains(query, StringComparison.OrdinalIgnoreCase) == true
        || Lines.Contains(query, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Recent Locations: the places left and edited, the latest first, each with its file (told apart from another of
/// its name), what it is in and its lines of code. Show changed only (or the action's keys again) keeps the places edited.
/// Typing narrows them by file, member or code; Up and Down move, Enter or a double-click goes, Delete forgets a place,
/// Escape leaves.</summary>
public sealed class RecentLocationsPopup : SearchPopup<RecentLocation>
{
    /// <summary>How tall the list grows: its rows are a place's lines of code.</summary>
    private const double PlacesHeight = 520;

    private readonly Func<bool, CancellationToken, Task<IReadOnlyList<RecentLocation>>> places;
    private IReadOnlyList<RecentLocation> all = [];
    private CancellationTokenSource? reading;

    public RecentLocationsPopup(Func<bool, CancellationToken, Task<IReadOnlyList<RecentLocation>>> places, bool changedOnly)
        : base(string.Empty, "A file's name, a member or code", PopupFrame.Wide, option: ("Show changed only", changedOnly), listHeight: PlacesHeight)
    {
        this.places = places;
        Reload();
    }

    /// <summary>A place forgotten with Delete, which the history lets go of too.</summary>
    public event EventHandler<RecentPlace>? Forgot;

    public bool ChangedOnly
    {
        get => IsOptionChecked;
        set => IsOptionChecked = value;
    }

    protected override void QueryChanged()
    {
        // Called by the base's constructor's text before the places are given.
        if (places is null)
        {
            return;
        }
        Filter();
    }

    protected override void OptionTurned() => Reload();

    protected override bool TakesKey(KeyEventArgs e)
    {
        if (e.Key is Key.Delete or Key.Back && Query.Length == 0 && Selected is { } chosen)
        {
            Forget(chosen);
            return true;
        }
        return false;
    }

    /// <summary>Done once the places asked for last are listed, for a test.</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>The places asked for again, as the switch between all of them and those changed turns, their lines read off
    /// the window's thread; an ask before given up.</summary>
    private void Reload()
    {
        Title = ChangedOnly ? "Recently Changed Locations" : "Recent Locations";
        reading?.Cancel();
        CancellationTokenSource mine = reading = new CancellationTokenSource();
        Loading = LoadAsync(ChangedOnly, mine);
    }

    private async Task LoadAsync(bool changedOnly, CancellationTokenSource mine)
    {
        BackgroundWork.Begin();
        try
        {
            IReadOnlyList<RecentLocation> found = await places(changedOnly, mine.Token);
            if (!mine.IsCancellationRequested)
            {
                all = found;
                Filter();
            }
        }
        catch (OperationCanceledException)
        {
            // Asked again since.
        }
        finally
        {
            BackgroundWork.End();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        reading?.Cancel();
    }

    private void Filter()
    {
        string typed = Query.Trim();
        Show([.. all.Where(p => p.Matches(typed))], ChangedOnly ? "No recently changed locations" : "No recent locations");
    }

    /// <summary>Forgets the chosen place, as Delete does.</summary>
    public void Forget(RecentLocation chosen)
    {
        int at = Rows.ToList().IndexOf(chosen);
        all = [.. all.Where(p => p != chosen)];
        Forgot?.Invoke(this, chosen.Place);
        Filter();
        Selected = Rows.Count == 0 ? null : Rows[Math.Clamp(at, 0, Rows.Count - 1)];
    }

    /// <summary>A place's row: its file and what it is in over its lines of code, numbered as the file numbers them, the
    /// place's own line strong.</summary>
    protected override Control Row()
    {
        RowIcon icon = new()
        {
            Margin = new Thickness(0, 0, Gaps.Small, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        TextBlock name = new() { Classes = { StyleClasses.Strong }, VerticalAlignment = VerticalAlignment.Center };
        TextBlock member = ListRow.DetailText();
        ShrinkingRow header = new()
        {
            Height = ListRow.Height,
            Children = { icon, name, member },
        };
        TextBlock numbers = new()
        {
            Classes = { StyleClasses.Code, StyleClasses.Muted },
            TextAlignment = TextAlignment.Right,
            MinWidth = 28,
            Margin = new Thickness(Gaps.Normal, 0, Gaps.Wide, 0),
        };
        TextBlock code = new() { Classes = { StyleClasses.Code }, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        DockPanel fragment = new();
        DockPanel.SetDock(numbers, Dock.Left);
        fragment.Children.Add(numbers);
        fragment.Children.Add(code);
        Border frame = new() { Child = fragment, ClipToBounds = true, Padding = new Thickness(0, Gaps.Tight), CornerRadius = new CornerRadius(4) };
        frame.Bind(Border.BackgroundProperty, frame.GetResourceObservable(TokenKeys.Editor_Background));
        StackPanel row = new() { Margin = new Thickness(0, Gaps.Hair, 0, Gaps.Small), Children = { header, frame } };
        return row.Showing<RecentLocation>(place =>
        {
            icon.Data = FileIcons.ForFile(place.Place.Path);
            icon.ForegroundKey = FileIcons.TintForFile(place.Place.Path);
            name.Text = place.Named;
            member.Text = place.Member ?? string.Empty;
            ToolTip.SetTip(header, place.Place.Path);
            // A place whose file was too much to read as the list was made is listed without its code.
            frame.IsVisible = place.Lines.Length > 0;
            string[] lines = place.Lines.Split('\n');
            int own = Math.Clamp(place.ShownLine - place.FirstLine, 0, lines.Length - 1);
            code.Inlines ??= [];
            code.Inlines.Clear();
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0)
                {
                    code.Inlines.Add(new LineBreak());
                }
                Run run = new(lines[i].Length == 0 ? " " : lines[i]);
                if (i == own)
                {
                    run.FontWeight = FontWeight.SemiBold;
                }
                code.Inlines.Add(run);
            }
            numbers.Text = string.Join('\n', Enumerable.Range(place.FirstLine + 1, lines.Length).Select(n => n.ToString(CultureInfo.InvariantCulture)));
        });
    }
}
