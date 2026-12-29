using System.Text.Json;
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App;

/// <summary>The documentation beside the completion list (<see cref="CompletionDocumentation"/>): the chosen suggestion's,
/// resolved once the choice rests a moment, as Passenger's shows it.</summary>
public sealed partial class EditorWindow
{
    /// <summary>How long a suggestion stays chosen before the server is asked to document it, so holding an arrow asks
    /// nothing.</summary>
    internal static TimeSpan CompletionDocumentationDelay { get; set; } = TimeSpan.FromMilliseconds(120);

    private CancellationTokenSource? describing;

    /// <summary>The suggestion the card is of, or was asked for.</summary>
    private CompletionChoice? described;

    /// <summary>The card beside the open suggestion list, or null where none showed yet: for tests.</summary>
    internal QuickDocCard? CompletionCard => Cards.CompletionDocumentation;

    private void AddCompletionDocumentation(CompletionPopup popup)
    {
        QuickDocCard card = new(Editor, popup);
        Cards.CompletionDocumentation = card;
        card.LinkClicked += uri =>
        {
            CloseCompletion();
            FollowQuickDocLink(uri);
        };
        popup.SelectionChanged += () => DescribeSelected(popup, card);
        popup.PlacementChanged += () =>
        {
            if (popup.IsOpen)
            {
                card.Follow();
            }
            else
            {
                StopDescribing(card);
            }
        };
    }

    private void StopDescribing(QuickDocCard card)
    {
        describing?.Cancel();
        describing = null;
        described = null;
        card.Close();
    }

    /// <summary>The list chose a suggestion, or listed itself again as its word grew. The card of the one it is of stays;
    /// an answer still awaited is asked for again, as the text it was asked in is gone.</summary>
    private void DescribeSelected(CompletionPopup popup, QuickDocCard card)
    {
        if (popup.Selected is not { } choice || completing is not { } session)
        {
            StopDescribing(card);
            return;
        }
        if (ReferenceEquals(choice, described) && describing is null)
        {
            return;
        }
        // A list asked for again has the same suggestion anew: its card stays until the new answer comes.
        bool isSame = described is { } was && (was.Label, was.Detail, was.Kind) == (choice.Label, choice.Detail, choice.Kind);
        describing?.Cancel();
        described = choice;
        if (!isSame)
        {
            card.Close();
        }
        UnawaitedWork.Observe(DescribeAsync(popup, card, session, choice));
    }

    private async Task DescribeAsync(CompletionPopup popup, QuickDocCard card, CompletionSession session, CompletionChoice choice)
    {
        using CancellationTokenSource ask = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
        CancellationToken cancel = ask.Token;
        describing = ask;
        TextSnapshot text = session.Document.Snapshot;
        // Of this choice, in the text it was asked in, in the list still open.
        bool IsCurrent() => !cancel.IsCancellationRequested && ReferenceEquals(completing, session) && ReferenceEquals(popup.Selected, choice)
            && SourcePath == session.Path && ReferenceEquals(session.Document.Snapshot, text) && session.Mark?.WhyNot is null;
        QuickDoc? doc = null;
        try
        {
            await Task.Delay(CompletionDocumentationDelay, cancel);
            JsonElement item = choice.Item;
            if (session.Client is { HasExited: false } client && session.Mark?.WhyNot is null && CompletionDocumentation.NeedsResolving(item))
            {
                JsonElement resolved = await client.RequestAsync("completionItem/resolve", item, cancel);
                if (resolved.ValueKind == JsonValueKind.Object)
                {
                    item = resolved;
                }
            }
            string language = Language(session.Path) ?? string.Empty;
            doc = await Task.Run(() => CompletionDocumentation.Of(choice, item, language), cancel);
        }
        catch (OperationCanceledException)
        {
            // Another suggestion chosen, or the list closed.
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or TimeoutException)
        {
            // A server that cannot document it now: no card.
        }
        finally
        {
            if (ReferenceEquals(describing, ask))
            {
                describing = null;
            }
        }
        if (!IsCurrent())
        {
            return;
        }
        if (doc is null)
        {
            card.Close();
        }
        else if (card.Document?.PlainText() != doc.PlainText())
        {
            // The same words again leave the card where its reader scrolled it.
            card.ShowBesideList(doc);
        }
    }
}
