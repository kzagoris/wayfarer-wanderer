using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Welcome;

namespace WayfarerWanderer.App;

/// <summary>What the person decided when asked whether to trust a project.</summary>
public enum ProjectTrustDecision
{
    Cancel,
    SafeMode,
    TrustProject,
    TrustParent,
}

/// <summary>Asks whether a project should be trusted before Wayfarer runs its build scripts, language servers, or code:
/// either before opening an unfamiliar folder (<see cref="ForOpen"/>) or when the person tries to build, run, debug, or
/// test a project opened in Safe Mode (<see cref="ForAction"/>). Offers a checkbox to trust the parent folder when that
/// parent is a safe project directory (never a drive root or the user's home folder).</summary>
public sealed class ProjectTrustDialog : IdeWindow
{
    public const string TrustProjectLabel = "Trust Project";
    public const string TrustFolderLabel = "Trust Folder";
    public const string SafeModeLabel = "Preview in Safe Mode";
    public const string StayInSafeModeLabel = "Stay in Safe Mode";

    private readonly string primaryProjectLabel;
    private readonly string primaryParentLabel;

    private ProjectTrustDialog(
        string folder,
        string title,
        string body,
        string primaryProjectLabel,
        string primaryParentLabel,
        string? safeModeLabel,
        string cancelLabel,
        bool isActionPrompt,
        IReadOnlyList<LinkAway>? away = null)
    {
        Folder = FoundPaths.Canonical(folder);
        Away = away ?? [];
        Trusting = WorkspaceTrust.FolderToTrust(Folder);
        ParentFolder = Away.Count > 0 ? null : SafeParentOf(Trusting);
        IsActionPrompt = isActionPrompt;
        this.primaryProjectLabel = primaryProjectLabel;
        this.primaryParentLabel = primaryParentLabel;

        PrimaryButton = new Button
        {
            Content = primaryProjectLabel,
            Classes = { StyleClasses.Primary },
        };
        PrimaryButton.Click += (_, _) => Answer(TrustAllInParent ? ProjectTrustDecision.TrustParent : ProjectTrustDecision.TrustProject);

        if (safeModeLabel is not null)
        {
            SafeModeButton = new Button { Content = safeModeLabel };
            SafeModeButton.Click += (_, _) => Answer(ProjectTrustDecision.SafeMode);
        }

        CancelButton = new Button { Content = cancelLabel, IsCancel = true };
        CancelButton.Click += (_, _) => Answer(ProjectTrustDecision.Cancel);

        PathIcon lockIcon = new() { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
        lockIcon.Bind(PathIcon.DataProperty, lockIcon.GetResourceObservable(IconKeys.Lock));
        lockIcon.Bind(PathIcon.ForegroundProperty, lockIcon.GetResourceObservable(TokenKeys.Warning));

        TextBlock titleText = new()
        {
            Classes = { StyleClasses.DialogTitle },
            Text = title,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid titleRow = new()
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = Gaps.Normal,
            Children = { lockIcon, titleText },
        };
        Grid.SetColumn(titleText, 1);

        TextBlock pathText = new TextBlock
        {
            Text = RecentRow.Home(Trusting),
            TextTrimming = PathTrimming.LastNames,
            VerticalAlignment = VerticalAlignment.Center,
        }.InCodeFont();
        ToolTip.SetTip(pathText, Trusting);
        Border pathPill = new()
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6),
            Child = pathText,
        };
        pathPill.Bind(Border.BackgroundProperty, pathPill.GetResourceObservable(TokenKeys.Field));
        pathPill.Bind(Border.BorderBrushProperty, pathPill.GetResourceObservable(TokenKeys.Divider));

        List<Control> paragraphs = [titleRow, pathPill];
        List<string> spoken = [RecentRow.Home(Trusting)];

        if (PathNames.IsUnder(Folder, Trusting))
        {
            string repoNote = $"This folder is inside the Git repository {NameOf(Trusting)}. Trusting it trusts the whole repository so parent build files work.";
            paragraphs.Add(DialogFooter.Paragraph(repoNote));
            spoken.Add(repoNote);
        }

        TextBlock explanation = DialogFooter.Paragraph(body);
        explanation.Bind(TextBlock.ForegroundProperty, explanation.GetResourceObservable(TokenKeys.TextMuted));
        paragraphs.Add(explanation);
        spoken.Add(body);

        if (Away.Count > 0)
        {
            string linkWarning = FormatLinksAway(Away);
            TextBlock linkText = DialogFooter.Paragraph(linkWarning);
            linkText.Bind(TextBlock.ForegroundProperty, linkText.GetResourceObservable(TokenKeys.Warning));
            paragraphs.Add(linkText);
            spoken.Add(linkWarning);
        }

        if (ParentFolder is { } parent)
        {
            ParentCheckBox = new CheckBox
            {
                Content = $"Trust all projects in {RecentRow.Home(parent)}",
            };
            ToolTip.SetTip(ParentCheckBox, parent);
            ParentCheckBox.IsCheckedChanged += (_, _) => UpdatePrimaryLabel();
            Border checkCard = new()
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7),
                Child = ParentCheckBox,
            };
            checkCard.Bind(Border.BackgroundProperty, checkCard.GetResourceObservable(TokenKeys.Banner));
            paragraphs.Add(checkCard);
        }

        StackPanel answers = SafeModeButton is not null
            ? DialogFooter.Answers(PrimaryButton, SafeModeButton, CancelButton)
            : DialogFooter.Answers(PrimaryButton, CancelButton);

        AutomationProperties.SetHelpText(this, string.Join(" ", spoken));
        Title = title;
        Width = DialogWidths.Form;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        StackPanel page = new() { [DialogFooter.InsetProperty] = true, Spacing = Gaps.Wide };
        page.Children.AddRange(paragraphs);
        Content = DialogFooter.Page(new ScrollViewer { Content = page }, DialogFooter.Bar(answers));
        // It has no default on purpose: the keys open on the answer that trusts and opens nothing, never the box that trusts more.
        FirstKeys = CancelButton;
    }

    /// <summary>Asks before opening an unfamiliar project folder, or one whose links lead to other computers.</summary>
    public static ProjectTrustDialog ForOpen(string folder, IReadOnlyList<LinkAway>? away = null)
    {
        string canonical = FoundPaths.Canonical(folder);
        string trusting = WorkspaceTrust.FolderToTrust(canonical);
        string name = NameOf(trusting);
        return new ProjectTrustDialog(
            folder: canonical,
            title: $"Trust and open {name}?",
            body: "Opening a project lets Wayfarer build it, load libraries, and run your code. Only trust projects you created or received from a source you know.",
            primaryProjectLabel: TrustProjectLabel,
            primaryParentLabel: TrustFolderLabel,
            safeModeLabel: SafeModeLabel,
            cancelLabel: "Cancel",
            isActionPrompt: false,
            away: away);
    }

    /// <summary>Formats the warning naming the remote computers that a folder's links point to.</summary>
    internal static string FormatLinksAway(IReadOnlyList<LinkAway> away)
    {
        string[] distinct = [.. away.Select(link => link.Address).Distinct(StringComparer.OrdinalIgnoreCase)];
        string addresses = string.Join(", ", distinct.Take(4));
        if (distinct.Length > 4)
        {
            addresses += ", …";
        }
        return away.Count == 1
            ? $"A link in this folder leads to another computer ({addresses}). Opening it may contact that computer before anything runs."
            : $"{away.Count} links in this folder lead to other computers ({addresses}). Opening it may contact those computers before anything runs.";
    }

    /// <summary>Asks when the person triggers Build, Run, Debug, or Run Tests while the project is open in Safe Mode.</summary>
    public static ProjectTrustDialog ForAction(string folder, string actionVerb, string actionButtonTitle)
    {
        string canonical = PathNames.Canonical(folder);
        string trusting = WorkspaceTrust.FolderToTrust(canonical);
        string name = NameOf(trusting);
        return new ProjectTrustDialog(
            folder: canonical,
            title: $"Trust {name} to {actionVerb}?",
            body: $"This project is open in Safe Mode, so building and running code is paused. Trust it to {actionVerb} and turn on full code assistance.",
            primaryProjectLabel: $"Trust & {actionButtonTitle}",
            primaryParentLabel: $"Trust Folder & {actionButtonTitle}",
            safeModeLabel: null,
            cancelLabel: StayInSafeModeLabel,
            isActionPrompt: true);
    }

    /// <summary>The folder asked about, canonical.</summary>
    public string Folder { get; }

    /// <summary>The folder's links to other computers that this prompt warns about before opening; empty otherwise.</summary>
    public IReadOnlyList<LinkAway> Away { get; }

    /// <summary>The folder trusted if the person chooses Trust Project: <see cref="Folder"/>, or the top of its enclosing Git repository.</summary>
    public string Trusting { get; }

    /// <summary>The parent folder offered by the "Trust all projects in …" checkbox, or null when the parent is a disk root or holds the home folder.</summary>
    public string? ParentFolder { get; }

    /// <summary>Whether this dialog was triggered by an action (Run, Build, Debug, Test) in Safe Mode rather than while opening a folder.</summary>
    public bool IsActionPrompt { get; }

    /// <summary>Whether the "Trust all projects in …" checkbox is checked.</summary>
    public bool TrustAllInParent
    {
        get => ParentCheckBox?.IsChecked == true;
        set
        {
            if (ParentCheckBox is not null)
            {
                ParentCheckBox.IsChecked = value;
            }
        }
    }

    public Button PrimaryButton { get; }
    public Button? SafeModeButton { get; }
    public Button CancelButton { get; }
    public CheckBox? ParentCheckBox { get; }

    /// <summary>The decision chosen before the dialog closed, or null if dismissed via the window close button.</summary>
    public ProjectTrustDecision? Answered { get; private set; }

    /// <summary>The parent folder of <paramref name="folder"/> when it is safe to offer as a trusted location; null for a drive root, the home folder, or any ancestor of the home folder.</summary>
    public static string? SafeParentOf(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
        {
            return null;
        }
        string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder));
        return parent is not null && CanTrustLocation(parent) ? PathNames.Canonical(parent) : null;
    }

    /// <summary>Whether <paramref name="folder"/> may be added as a trusted location (never a disk root, the home folder, or an ancestor of the home folder).</summary>
    public static bool CanTrustLocation(string folder) => WhyCannotTrustLocation(folder) is null;

    /// <summary>Why <paramref name="folder"/> cannot be trusted as a broad location; null when allowed.</summary>
    public static string? WhyCannotTrustLocation(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
        {
            return "Choose a full folder path.";
        }
        string canonical = PathNames.Canonical(folder);
        string trimmed = Path.TrimEndingDirectorySeparator(canonical);
        if (Path.GetDirectoryName(trimmed) is null)
        {
            return "You cannot trust an entire drive or disk root. Choose a specific folder for your projects.";
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0 && PathNames.Within(PathNames.Canonical(home), canonical))
        {
            return "Trusting your home folder would turn off Safe Mode for every downloaded file. Choose a subfolder such as WayfarerProjects instead.";
        }
        return null;
    }

    private void UpdatePrimaryLabel() =>
        PrimaryButton.Content = TrustAllInParent ? primaryParentLabel : primaryProjectLabel;

    private void Answer(ProjectTrustDecision decision)
    {
        Answered = decision;
        Close(decision);
    }

    private static string NameOf(string folder) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } own ? own : folder;
}
