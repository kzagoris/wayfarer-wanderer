using Avalonia.Controls;
using Avalonia.Media;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App;

/// <summary>The notice of a file of Gradle runs that does not read, which is never written over: the ways out of it.</summary>
public sealed partial class EditorWindow
{
    internal Border GradleRunsNotice { get; } = new() { IsVisible = false };

    internal TextBlock GradleRunsNoticeText { get; } = new() { TextWrapping = TextWrapping.Wrap };

    internal Button OpenGradleRunsButton { get; } = new() { Content = "Open File" };

    internal Button ReadGradleRunsButton { get; } = new() { Content = "Read Again" };

    internal Button SetGradleRunsAsideButton { get; } = new() { Content = "Set Aside…" };

    /// <summary>Asks before the file is set aside. A test sets another.</summary>
    internal Func<Task<bool>> ConfirmSetAside { get; set; } = null!;

    internal static ConfirmDialog SetAsideQuestion(bool ofLinks = false) => new("Set Aside the Gradle Runs?",
        ofLinks ? "The file gets another name beside its old one. The Gradle runs of linked builds in it are not listed any more. The next one you save is kept in a new file. The opened folder's own stay."
            : "The file gets another name beside its old one. The Gradle runs in it are not listed any more, and none is chosen. The next run you save or choose is kept in a new file. Those of linked builds stay.", "Set Aside",
        detail: new TextBlock { Text = "No file is deleted.", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });

    private Border MakeGradleRunsNotice()
    {
        ConfirmSetAside = () => SetAsideQuestion(ofLinks: Session?.GradleRuns.WhyNotOwn is null).ShowDialog<bool>(this);
        OpenGradleRunsButton.Click += (_, _) =>
        {
            if (Session?.GradleRuns.UnreadFile is { } file) TryOpen(file);
        };
        ReadGradleRunsButton.Click += (_, _) => ChangeGradleRuns(() => Session?.GradleRuns.Reload());
        SetGradleRunsAsideButton.Click += (_, _) => UnawaitedWork.Observe(SetGradleRunsAsideAsync());
        GradleRunsNotice.Child = NoticeStack.Body(GradleRunsNoticeText, OpenGradleRunsButton, ReadGradleRunsButton, SetGradleRunsAsideButton);
        return GradleRunsNotice;
    }

    private async Task SetGradleRunsAsideAsync()
    {
        if (Session is not { } session || !await ConfirmSetAside() || Session != session) return;
        ChangeGradleRuns(session.GradleRuns.SetAside);
    }

    /// <summary>Shows the notice while a file of Gradle runs does not read, and puts it away once both do.</summary>
    private void ShowGradleRunsNotice()
    {
        string? whyNot = Session?.GradleRuns.WhyNotRead;
        GradleRunsNoticeText.Text = whyNot;
        GradleRunsNotice.IsVisible = whyNot is not null;
    }
}
