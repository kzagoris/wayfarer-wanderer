// From Passenger bf8e6c201 src/Passenger.App/Debugging/ExceptionCard.cs, MIT (notices/Passenger/LICENSE)
// The exception and frames of a JDI stop.
using Avalonia.Controls;
using Avalonia.Input;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Debugging;

internal sealed class ExceptionCard : UserControl, IAnswers<JvmDebugFrame?>
{
    public event EventHandler<JvmDebugFrame?>? Done;
    internal ExceptionCard(JvmDebugPause pause, Action copy)
    {
        Width = PopupFrame.Medium;
        Focusable = true;
        StackPanel content = new() { Spacing = Gaps.Small };
        content.Children.Add(DialogFooter.Paragraph(pause.Exception!));
        foreach (var frame in pause.Frames.Take(5))
        {
            var link = PopupFrame.Action(frame.Display, _ => Done?.Invoke(this, frame));
            link.IsEnabled = frame.Path != null;
            content.Children.Add(link);
        }
        content.Children.Add(PopupFrame.Action("Copy", _ => copy()));
        Content = new Border { Classes = { StyleClasses.Popup }, Padding = PopupFrame.CardInset, Child = content };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Done?.Invoke(this, null);
        };
    }
}
