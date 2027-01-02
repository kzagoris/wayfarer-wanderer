using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;
using WayfarerWanderer.App.Shell.Workspace;
using A = WayfarerWanderer.App.Shell.AppActions;
using LanguageOf = WayfarerWanderer.App.Shell.Languages.Language;

namespace WayfarerWanderer.App;

/// <summary>The status bar, as Passenger's and IntelliJ IDEA's: at the left the file's path and the type and member the
/// caret is in (<see cref="ShowBreadcrumbs"/>), then what was said last beside a turning ring while work is under way; at
/// the right the branch, then the shown file's widgets: the caret's line and column (a click goes to a line), the line
/// separator, the encoding and the indentation (each a click offers the others), the language with its server's state,
/// and a lock while the file is read-only (a click offers to make it writable). File › File Properties' File Encoding, Line
/// Separators and File Indentation are the widgets' menus.</summary>
public sealed partial class EditorWindow
{
    private readonly Button statusMessage = new() { Classes = { StyleClasses.StatusMessage } };
    private readonly WorkingRing statusWorking = new()
    {
        Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0), IsVisible = false, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Panel breadcrumbHost = new() { VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
    private readonly PathIcon updateIcon = new()
    {
        Classes = { StyleClasses.Status }, Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly WorkingRing updateWorking = new() { Width = 12, Height = 12, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock updateText = new() { Classes = { StyleClasses.Status } };
    private readonly TextBlock updateVersion = new() { Classes = { StyleClasses.Status }, Opacity = 0.75 };
    private readonly Button updateButton = new()
    {
        Classes = { StyleClasses.StatusItem, StyleClasses.Reaching }, Focusable = false, IsVisible = false,
    };
    private readonly Button stopWorkButton = new()
    {
        Name = "StopWorkButton", Classes = { StyleClasses.StatusItem }, Focusable = false, IsVisible = false, Margin = new Thickness(-6, 0),
        Content = new PathIcon { Classes = { StyleClasses.Status }, Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center },
    };
    private readonly Button noticesButton = new()
    {
        Classes = { StyleClasses.StatusItem }, Focusable = false, IsVisible = false, Margin = new Thickness(-6, 0),
    };
    private readonly TextBlock noticesText = new() { Classes = { StyleClasses.Status }, VerticalAlignment = VerticalAlignment.Center };
    private readonly PathIcon agentIcon = new() { Classes = { StyleClasses.Status }, Width = 12, Height = 12, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock agentText = new() { Classes = { StyleClasses.Status }, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>The status bar's mark for connected agents, running agent work, or a waiting consent question.</summary>
    public Button AgentButton { get; } = new() { Classes = { StyleClasses.StatusItem }, Focusable = false, IsVisible = false };
    private readonly WorkingRing problemsWorking = new() { Width = 12, Height = 12, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock problemsText = new() { Classes = { StyleClasses.Status }, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button problemsButton = StatusWidget();
    private readonly Button caretButton = StatusWidget();
    private readonly Button lineSeparatorButton = StatusWidget();
    private readonly Button encodingButton = StatusWidget();
    private readonly Button indentButton = StatusWidget();

    private TextBlock caretText => (TextBlock)caretButton.Content!;
    private TextBlock lineEndingText => (TextBlock)lineSeparatorButton.Content!;
    private TextBlock encodingText => (TextBlock)encodingButton.Content!;
    private TextBlock indentText => (TextBlock)indentButton.Content!;
    private readonly TextBlock languageText = new() { Classes = { StyleClasses.Status }, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button readOnlyButton = new()
    {
        Classes = { StyleClasses.StatusItem }, Focusable = false, IsVisible = false, Margin = new Thickness(-6, 0),
        Content = new PathIcon { Classes = { StyleClasses.Status }, Width = 13, Height = 13 },
    };

    /// <summary>What the caret's words say: a move that changes none of it words nothing again.</summary>
    private (TextPosition At, int Carets, int Selected) shownCaret;

    /// <summary>The caret's place as the status bar words it ("12:5", "12:5 (8 chars)", "3 carets"); empty with no file.</summary>
    public string CaretShown => caretText.Text ?? string.Empty;

    /// <summary>The line separator as the status bar shows it ("CRLF"); empty with no file.</summary>
    public string LineSeparatorShown => lineEndingText.Text ?? string.Empty;

    /// <summary>The encoding as the status bar shows it ("UTF-8 BOM"); empty with no file.</summary>
    public string EncodingShown => encodingText.Text ?? string.Empty;

    /// <summary>The indentation as the status bar shows it ("4 spaces, from .editorconfig"); empty with no file.</summary>
    public string IndentShown => indentText.Text ?? string.Empty;

    /// <summary>The language as the status bar shows it, with its server's state ("Java · Importing…").</summary>
    public string LanguageShown => javaImportButton.IsVisible
        ? ((TextBlock)javaImportButton.Content!).Text ?? string.Empty : languageText.Text ?? string.Empty;

    /// <summary>What the language's tip says of its server.</summary>
    internal string LanguageTip => ToolTip.GetTip(languageText) as string ?? string.Empty;

    /// <summary>The shown file's problems summary in the status bar ("✓", "2E  1W"); empty for non-JVM files.</summary>
    public string ProblemsShown => problemsText.Text ?? string.Empty;

    /// <summary>Whether the status bar shows the read-only lock.</summary>
    public bool ReadOnlyShown => readOnlyButton.IsVisible;

    /// <summary>The file the editor shows, with how it is stored; null with none.</summary>
    public OpenDocument? ShownDocument => ShownFile;

    /// <summary>Whether the status bar's ring turns: work is under way.</summary>
    public bool WorkingShown => statusWorking.IsVisible;

    /// <summary>The status bar's widget: a frame under the pointer around words, reaching into the gap beside it so its words
    /// stand where the other items' do.</summary>
    private static Button StatusWidget() => new()
    {
        Classes = { StyleClasses.StatusItem }, Margin = new Thickness(-6, 0), Focusable = false, IsVisible = false,
        Content = new TextBlock { Classes = { StyleClasses.Status } },
    };

    /// <summary>The bar along the window's foot.</summary>
    private Border StatusBar()
    {
        ((PathIcon)readOnlyButton.Content!).Bind(PathIcon.DataProperty, readOnlyButton.GetResourceObservable(IconKeys.Lock));
        statusText.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(statusWorking, Dock.Left);
        statusMessage.Content = new DockPanel { Children = { statusWorking, statusText } };
        // The whole of what was said on hover, which a narrow bar cuts; a button to a screen reader only while clickable.
        Avalonia.Automation.AutomationProperties.SetAccessibilityView(statusMessage, Avalonia.Automation.AccessibilityView.Raw);
        statusText.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty)
            {
                string? said = statusText.Text;
                bool clickable = javaImportCompletionMessage is not null && said == javaImportCompletionMessage;
                Avalonia.Automation.AutomationProperties.SetAccessibilityView(statusMessage, clickable ? Avalonia.Automation.AccessibilityView.Default : Avalonia.Automation.AccessibilityView.Raw);
                Avalonia.Automation.AutomationProperties.SetName(statusMessage, said);
                ToolTip.SetTip(statusMessage, string.IsNullOrEmpty(said) ? null : said);
            }
        };
        StackPanel widgets = new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = 18,
            VerticalAlignment = VerticalAlignment.Center,
            // Stop Background Work first, so nothing beside it moves as it comes and goes.
            Children = { stopWorkButton, updateButton, noticesButton, AgentButton, problemsButton, branchButton, caretButton, lineSeparatorButton, encodingButton, indentButton, languageText, javaImportButton, readOnlyButton },
        };
        DockPanel.SetDock(widgets, Dock.Right);
        // A gap before the widgets, as between them, so neither a deep path nor what the bar says runs on against them.
        StatusLine line = new() { Margin = new Thickness(0, 0, 18, 0), Children = { breadcrumbHost, statusMessage } };
        Border bar = new()
        {
            Classes = { StyleClasses.StatusBar },
            Child = new DockPanel { Margin = new Thickness(12, 0), Children = { widgets, line } },
        };
        DockPanel.SetDock(bar, Dock.Bottom);
        statusBarFrame = bar;
        AddStatusBar();
        return bar;
    }

    private void AddStatusBar()
    {
        updateButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 5, Children = { updateIcon, updateWorking, updateText, updateVersion },
        };
        AddStopWork();
        Opened += (_, _) => RefreshUpdateButton();
        Closed += (_, _) => HandUpdatesOn();
        AddNoticesButton();
        agentIcon.Bind(PathIcon.DataProperty, agentIcon.GetResourceObservable(IconKeys.Notifications));
        AgentButton.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Gaps.Tight, Children = { agentIcon, agentText } };
        AgentButton.Click += (_, _) => OnAgentClicked();
        javaImportButton.Focusable = true;
        javaImportButton.Click += (_, _) => ShowJavaImportMenu(javaImportButton);
        statusMessage.Click += (_, _) =>
        {
            if (javaImportCompletionMessage is not null && StatusText == javaImportCompletionMessage)
                ShowJavaImportMenu(statusMessage);
        };
        updateButton.Click += (_, _) => IdeErrors.Observe(OpenUpdateNoticeAsync());
        problemsButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 5, Children = { problemsWorking, problemsText },
        };
        problemsButton.Click += (_, _) => ToolDock.Activate(ToolWindowIds.Problems);
        caretButton.Click += (_, _) => Actions.TryExecute(A.GoToLine);
        lineSeparatorButton.Click += (_, _) => ShowLineSeparatorMenu();
        encodingButton.Click += (_, _) => Actions.TryExecute(A.FileEncoding);
        indentButton.Click += (_, _) => Actions.TryExecute(A.FileIndentation);
        readOnlyButton.Click += (_, _) => IdeErrors.Observe(MakeWritableAsync());
        CaretsMoved += () =>
        {
            ShowCaret();
            ShowProblemsWidget();
            ShowBreadcrumbs();
            StructureFollowCaret();
        };
        splits.ForEachEditor(editor => editor.AddHandler(CodeEditor.TypingRefusedEvent, (_, _) => StatusText = editor.ReadOnlyWhy?.Shown));
        Actions.Registry.Work.Changed += (_, change) =>
        {
            statusWorking.IsVisible = Actions.Registry.Work.Latest is not null;
            ShowStopWork();
            if (!change.Ended)
            {
                StatusText = change.Work.Stage;
            }
        };
        Actions.Registry.Work.Told += (_, told) => StatusText = told.Said;
        AddFileProperties();
        AddBreadcrumbs();
        AddInlayHints();
    }

    /// <summary>Stop Background Work, and the bar's own button of it, there while work is under way that Stop leaves alone
    /// (<see cref="ActionWork.Background"/>), its tip saying what it ends.</summary>
    private void AddStopWork()
    {
        ActionWork work = Actions.Registry.Work;
        PathIcon icon = (PathIcon)stopWorkButton.Content!;
        icon.Bind(PathIcon.DataProperty, icon.GetResourceObservable(IconKeys.Stop));
        Actions.Add(new EditorAction(AppActions.StopWork, "Stop Background Work", () => work.Background is not null, () => work.Background?.Cancel())
        {
            WhyNot = () => work.Background is null ? Refusals.NoBackgroundWork : null,
            Words = ["Cancel Background Task", "Stop Export", "Stop Import"],
        });
        stopWorkButton.Click += (_, _) => Actions.TryExecute(AppActions.StopWork);
    }

    private void ShowStopWork()
    {
        Working? background = Actions.Registry.Work.Background;
        stopWorkButton.IsVisible = background is not null;
        if (background is not null)
        {
            ActionTips.Set(stopWorkButton, AppActions.StopWork, $"Stop Background Work: {background.Stage}");
        }
    }

    /// <summary>A file read from disk: the bar follows how it is stored, and it opens read-only when its file is.</summary>
    private void FileOpened(OpenDocument document)
    {
        document.Text.IsReadOnly = !document.HoldsText || FileText.IsReadOnly(document.Path) || IsContainerCopy(document.Path) || DatabaseDdl.IsCopy(document.Path);
        document.StorageChanged += (_, _) => FollowInGroups(document);
        document.WriteFailed += (_, why) => StatusText = why;
        document.Saved += (_, _) =>
        {
            FollowLanding(document);
            database?.FileBack(document.Path);
        };
        // An .editorconfig saved here: every open file reads what it says again.
        document.Saved += (_, _) =>
        {
            if (Path.GetFileName(document.Path) == EditorConfig.FileName)
            {
                foreach (OpenDocument open in documents.Values.ToList())
                {
                    open.ReadConventions();
                }
            }
        };
    }

    /// <summary>The file shown changed, or how it is stored: every widget worded again, the editor indenting as the file
    /// does, the path followed.</summary>
    private void FileShown()
    {
        OpenDocument? document = Editor.IsVisible || splits.Active.ShowsTable ? ShownFile : null;
        lineSeparatorButton.IsVisible = encodingButton.IsVisible = indentButton.IsVisible = document is not null;
        lineEndingText.Text = document?.Separator.ToString() ?? string.Empty;
        encodingText.Text = document?.EncodingName ?? string.Empty;
        ToolTip.SetTip(lineSeparatorButton, document?.SeparatorTip);
        ToolTip.SetTip(encodingButton, document?.EncodingTip);
        if (document is not null)
        {
            FileIndent indent = document.Indentation;
            indentText.Text = indent.Shown;
            ToolTip.SetTip(indentButton, indent.Tip(LanguageOf.ForPath(document.Path).Name));
        }
        else
        {
            indentText.Text = string.Empty;
        }
        FollowStorage(splits.Active);
        readOnlyButton.IsVisible = document?.IsReadOnly == true;
        ToolTip.SetTip(readOnlyButton, document is { IsReadOnly: true } ? $"{document.Name} is read-only. Click to make it writable" : null);
        shownCaret = default;
        caretText.Text = string.Empty;
        ShowCaret();
        ShowProblemsWidget();
        ShowLanguage();
        BreadcrumbsFollowFile();
        StructureFollowFile();
        DesignersFollowFile();
        HintsFollowFile();
        UsagesFollowFile();
        SelectionFollowFile();
        SignpostsFollowFile();
        LightBulbFollowFile();
        DiagnosticsFollowFile();
        RunMarksFollowFile();
        CoverageFollowsFile(splits.Active);
        HttpFollowsFile();
    }

    /// <summary>A group's editor indents as its file does, with its guides, and keeps from changes one that is read-only, as
    /// the find bar over it does.</summary>
    private void FollowStorage(Shell.Editors.EditorGroup group)
    {
        CodeEditor editor = group.Editor;
        if (FileIn(group) is { } document)
        {
            editor.Indent = document.Indentation.Options;
            editor.SetGuideSource(LanguageOf.ForPath(document.Path).Blocks, document.Conventions["max_line_length"]);
            editor.IsReadOnly = document.IsReadOnly;
            editor.ReadOnlyWhy = document.IsReadOnly ? $"{document.Name} is read-only: click the lock in the status bar to make it writable" : null;
        }
        else
        {
            editor.SetGuideSource(BlockReading.None, null);
            editor.IsReadOnly = false;
            editor.ReadOnlyWhy = null;
        }
        FollowFindBar(group);
    }

    /// <summary>The caret's line and column, the carets there are, or what is selected; nothing with no file shown.</summary>
    private void ShowCaret()
    {
        bool shown = Editor.IsVisible && SourcePath is not null;
        caretButton.IsVisible = shown;
        if (!shown)
        {
            caretText.Text = string.Empty;
            shownCaret = default;
            return;
        }
        TextPosition at = Editor.CaretPosition;
        int carets = Editor.Selections.Count;
        int selected = carets > 1 ? 0 : Editor.Selections.Primary.Length;
        if (shownCaret == (at, carets, selected) && caretText.Text is { Length: > 0 })
        {
            return;
        }
        shownCaret = (at, carets, selected);
        string position = $"{at.Line + 1}:{at.Column + 1}";
        caretText.Text = carets > 1 ? $"{carets} carets" : selected > 0 ? $"{position} ({Plural.Of(selected, "char")})" : position;
        ToolTip.SetTip(caretButton, "Go to Line:Column");
    }

    /// <summary>The shown file's language, with its server's state beside it while it is not ready: starting, importing (in
    /// the server's words on hover), or stopped.</summary>
    private void ShowLanguage()
    {
        RefreshJavaAdvice();
        var problem = Editor.IsVisible && SourcePath is { } source ? JavaImportProblemFor(source) : null;
        javaImportButton.IsVisible = problem is not null;
        languageText.IsVisible = problem is null;
        if (javaImportCompletionMessage is { } lastMessage && StatusText == lastMessage)
            StatusText = javaImportCompletionMessage = problem is null ? null : $"Java import failed. {problem.Summary}";
        if (problem is not null)
        {
            ((TextBlock)javaImportButton.Content!).Text = "Java · Import failed";
            ToolTip.SetTip(javaImportButton, problem.Summary);
            return;
        }
        if (!Editor.IsVisible || SourcePath is not { } path)
        {
            languageText.Text = string.Empty;
            ToolTip.SetTip(languageText, null);
            return;
        }
        string name = LanguageOf.ForPath(path).Name;
        (string? state, string tip) = Language(path) is { } served ? ServerState(served, name) : (null, name);
        if (state is null && Language(path) is not null && OutsideTheBuild(path) is { } outside) (state, tip) = ("Not in the build", outside);
        // The one shown is the first of several: the others are said.
        else if (Language(path) is not null && OwnersOf(path) is { Others: { } others } owners)
        {
            tip = $"{tip}\n{Path.GetFileName(path)} is shown as of {owners.Module!.Name} ({owners.First!.SetName}); it is also in {others}";
        }
        languageText.Text = state is null ? name : $"{name} · {state}";
        ToolTip.SetTip(languageText, tip);
    }

    /// <summary>Why a source file of the project shows no errors of types and finds none: no module of the build has it, or its patterns leave it out; null
    /// for one that has, and for one outside the project.</summary>
    private string? OutsideTheBuild(string path)
    {
        // Asked at every word of a server.
        Jvm.WorkspaceSnapshot? of = ModelAt(path);
        if (outsideTheBuild.Path != path || !ReferenceEquals(outsideTheBuild.Snapshot, of)) outsideTheBuild = (path, of, Why(path, of));
        return outsideTheBuild.Why;
    }

    private (string? Path, Jvm.WorkspaceSnapshot? Snapshot, string? Why) outsideTheBuild;

    private string? Why(string path, Jvm.WorkspaceSnapshot? of)
    {
        if (Session is not { IsTrusted: true } session || of is not { Modules.Count: > 0 } snapshot || BuildOf(path).WhyNot is not null || !PathNames.Within(path, session.Root)) return null;
        if (OwnersOf(path) is { IsLeftOut: true }) return $"{Path.GetFileName(path)} is left out of the build by a pattern of its source folder, so only its syntax is checked";
        if (snapshot.Has(path)) return null;
        string why = $"{Path.GetFileName(path)} is in no source folder of the build, so only its syntax is checked";
        if (snapshot.BuildSystem != Jvm.JvmBuildSystem.Maven) return why;
        if (!profilesOff.TryGetValue(snapshot, out System.Runtime.CompilerServices.StrongBox<bool>? off))
        {
            profilesOff.Add(snapshot, off = new(false));
            Shell.IdeErrors.Observe(LookAtProfilesAsync(session, snapshot, BuildOf(path).Build is { IsLink: true } ? snapshot.Root : session.Root, off));
        }
        return off.Value ? why + ". Its module may belong to a Maven profile that is off: see File › Project Structure › Project" : why;
    }

    /// <summary>Whether the POMs of each model that was asked of declare a profile that is off, once they were read; it goes with the model.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Jvm.WorkspaceSnapshot, System.Runtime.CompilerServices.StrongBox<bool>> profilesOff = [];

    /// <summary>Reads the POMs for a profile that is off, which every POM is read for, and says it in the status bar if they are still the project's.</summary>
    private async Task LookAtProfilesAsync(ProjectSession session, Jvm.WorkspaceSnapshot snapshot, string root, System.Runtime.CompilerServices.StrongBox<bool> found)
    {
        bool off = await Task.Run(() => Jvm.MavenProfiles.Of(root, snapshot).Any(profile => !profile.Active));
        if (!off || closing || Session != session) return;
        found.Value = true;
        // Another build's file, or a newer model's, is shown since: this is said when one of this model is again.
        if (!ReferenceEquals(outsideTheBuild.Snapshot, snapshot)) return;
        outsideTheBuild = default;
        ShowLanguage();
    }

    /// <summary>A language's server as the language widget words it: its state while it is not ready (null once it is), and
    /// the tip.</summary>
    private (string? State, string Tip) ServerState(string language, string name)
    {
        if (startingClients.TryGetValue(language, out Task<Jvm.JvmLanguageClient>? starting) && !starting.IsCompleted)
        {
            return ("Starting…", $"{name}: the language server is starting");
        }
        Jvm.JvmLanguageClient? client = languageClients.GetValueOrDefault(language) ?? LanguageSession.Running(language);
        if (client is null)
        {
            if (language == "kotlin" && expiredKotlinServer is { } expired)
            {
                return (expired is Jvm.KotlinLanguageServerExpiredException ? "Expired" : "Too old", expired.Message);
            }
            if (language == "kotlin" && kotlinWithoutModel is { } none) return ("No model", $"{name}: {none.Why.Message}");
            if (missingLanguageServers.Contains(language))
            {
                return ("Not installed", $"{name}: {Jvm.LanguageServerCatalogue.DisplayName(language)} is not installed");
            }
            return (null, Session is { IsTrusted: false } ? $"{name}: Safe Mode — starts once you trust this project" : $"{name}: the language server is not running");
        }
        if (client.HasExited)
        {
            if (language == "java" && javaOutOfMemory is { } ran) return ("Out of memory", $"{name}: {ran.Message}");
            return ("Stopped", $"{name}: the language server stopped; the next completion or rename starts it again");
        }
        if (!client.IsReady && !(language == "kotlin" && LanguageSession.KotlinState is { IsWorking: false }))
        {
            return ("Importing…", $"{name}: {client.Status ?? "the language server is importing the project"}");
        }
        return (language == "kotlin" ? KotlinServerState(name) : null) ?? (null, $"{name}: the language server is ready");
    }

    /// <summary>A language server started, said something of its state, or stopped: the language widget follows, and the
    /// path asks for the outline it may now have.</summary>
    internal void LanguageServerChanged()
    {
        ShowLanguage();
        // First, as it lets every kept outline go: the one asked for next is of the server as it is now.
        SignpostsWhenServerChanged();
        OutlineWhenUnseen();
        HintsWhenServerChanged();
        UsagesWhenServerChanged();
        LightBulbWhenServerChanged();
        FoldsWhenModelChanged();
        FollowActionButtons();
        FollowChecking();
    }

    /// <summary>The read-only lock clicked: asked, the file made writable and editable.</summary>
    private async Task MakeWritableAsync()
    {
        if (ShownFile is not { IsReadOnly: true } document)
        {
            return;
        }
        if (IsContainerCopy(document.Path))
        {
            StatusText = $"{document.Name} is a copy from the container engine: changing it would not change the container";
            return;
        }
        if (!await new ConfirmDialog("Make File Writable", $"{document.Name} is read-only on disk. Make it writable?", "Make Writable").ShowDialog<bool>(this))
        {
            return;
        }
        try
        {
            FileText.MakeWritable(document.Path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusText = $"{document.Name} could not be made writable: {error.Message}";
            return;
        }
        document.Text.IsReadOnly = FileText.IsReadOnly(document.Path);
        StatusText = document.IsReadOnly ? $"{document.Name} is still read-only" : $"{document.Name} is writable now";
        FollowInGroups(document);
        ShowUnsavedTextBanners();
    }

    /// <summary>The status bar's count of notices whose card was closed while what they tell of still holds; a click shows
    /// their cards again.</summary>
    private void AddNoticesButton()
    {
        PathIcon bell = new() { Classes = { StyleClasses.Status }, Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
        bell.Bind(PathIcon.DataProperty, bell.GetResourceObservable(IconKeys.Notifications));
        noticesButton.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { bell, noticesText } };
        noticesButton.Click += (_, _) => Notices.Reopen();
        Notices.ClosedChanged += (_, _) =>
        {
            int count = Notices.ClosedCount;
            noticesText.Text = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            noticesButton.IsVisible = count > 0;
            ToolTip.SetTip(noticesButton, count == 1 ? "Show the closed notification" : $"Show {count} closed notifications");
        };
    }
}
