using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The notice of Wayfarer's own files, and the project's under <c>.wayfarer</c>, that did not read: set aside under another
/// name, or left as they are.</summary>
public sealed partial class EditorWindow
{
    /// <summary>What was said of them and not put away yet, the oldest first, with the file each shows.</summary>
    private readonly List<(string Said, string Kept)> keptFilesNews = [];

    internal Border KeptFilesNotice { get; } = new() { IsVisible = false };

    internal TextBlock KeptFilesNoticeText { get; } = new() { TextWrapping = TextWrapping.Wrap };

    internal Button ShowKeptFileButton { get; } = new() { Content = "Open File" };

    internal Button DismissKeptFileButton { get; } = new() { Content = "Dismiss" };

    /// <summary>Has what the JVM side finds of its files said by a window. Before they are first read.</summary>
    internal static void HearOfKeptFiles() => KeptFiles.Told = (file, said, kept) =>
    {
        StateFile.Log($"{file}: {said}");
        StateFile.Tell(file, said, kept);
    };

    private Border MakeKeptFilesNotice()
    {
        ShowKeptFileButton.Click += (_, _) =>
        {
            if (keptFilesNews is [var first, ..]) TryOpen(first.Kept);
        };
        DismissKeptFileButton.Click += (_, _) =>
        {
            if (keptFilesNews.Count > 0) keptFilesNews.RemoveAt(0);
            ShowKeptFilesNews();
        };
        KeptFilesNotice.Child = NoticeStack.Body(KeptFilesNoticeText, ShowKeptFileButton, DismissKeptFileButton);
        void Heard() => Dispatcher.UIThread.Post(TakeKeptFilesNews);
        StateFile.NewsNow += Heard;
        Closed += (_, _) => StateFile.NewsNow -= Heard;
        Opened += (_, _) => TakeKeptFilesNews();
        return KeptFilesNotice;
    }

    /// <summary>Takes what is not said yet of the files in the state folder and the open project's.</summary>
    private void TakeKeptFilesNews()
    {
        // One not shown yet, or closed, leaves it to the next.
        if (!IsVisible || closed) return;
        int before = keptFilesNews.Count;
        if (KeptStateRoot is { } state) keptFilesNews.AddRange(StateFile.TakeUnsaid(state));
        if (Session?.Root is { } root) keptFilesNews.AddRange(StateFile.TakeUnsaid(Path.Combine(root, ".wayfarer")));
        if (keptFilesNews.Count == before) return;
        // A card that was closed shows again with something new.
        KeptFilesNotice.IsVisible = false;
        ShowKeptFilesNews();
    }

    private void ShowKeptFilesNews()
    {
        KeptFilesNoticeText.Text = keptFilesNews is [var first, ..]
            ? keptFilesNews.Count > 1 ? $"{first.Said}\n{keptFilesNews.Count - 1} more after this." : first.Said : null;
        KeptFilesNotice.IsVisible = keptFilesNews.Count > 0;
    }
}
