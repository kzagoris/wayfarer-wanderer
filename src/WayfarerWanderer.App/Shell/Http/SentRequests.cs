// After Passenger 72381699e src/Passenger.App/Endpoints/SentRequests.cs, MIT (notices/Passenger/LICENSE): the last exchange
// of each named request, read here from the list of everything sent, which holds only so many and so much.
using System.Collections.ObjectModel;
using System.ComponentModel;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Http;

/// <summary>One request sent, and what came of it once something did.</summary>
public sealed class SentRequest(HttpCall call) : INotifyPropertyChanged
{
    public HttpCall Call { get; } = call;

    public DateTime At { get; } = DateTime.Now;

    /// <summary>What came back, or why nothing did; null while it is under way.</summary>
    public HttpAnswer? Answer
    {
        get;
        internal set
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Answer)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>About how many bytes its answer's body holds, as it came and as it is shown.</summary>
    internal long Held => Answer is { LetGo: false } answer ? answer.Bytes.LongLength + 2L * answer.Pretty.Length : 0;

    /// <summary>About how many bytes its own body holds, sent and shown.</summary>
    internal long Sent => 2L * (Call.WrittenBody.Length + Call.ShownBody.Length + Call.Body.Sum(p => (long)p.Text.Length));
}

/// <summary>The requests a folder's session sent, newest first, in memory alone and gone with it: the last hundred, their
/// bodies let go of, oldest first, past 64 MiB. Later requests' request variables read the answered ones by name
/// (<see cref="RequestVariables"/>).</summary>
public sealed class SentRequests
{
    public const int Most = 100;

    public const long MostHeld = 64L * 1024 * 1024;

    private readonly ObservableCollection<SentRequest> entries = [];

    public SentRequests() => Entries = new ReadOnlyObservableCollection<SentRequest>(entries);

    public ReadOnlyObservableCollection<SentRequest> Entries { get; }

    public SentRequest Add(HttpCall call)
    {
        UiThread.Check();
        SentRequest entry = new(call);
        entries.Insert(0, entry);
        Trim();
        return entry;
    }

    /// <summary>What came of a request sent, the oldest bodies let go of for its own.</summary>
    public void Answered(SentRequest entry, HttpAnswer answer)
    {
        UiThread.Check();
        entry.Answer = answer;
        Trim();
    }

    public void Clear()
    {
        UiThread.Check();
        entries.Clear();
    }

    /// <summary>A file's named requests' last answered exchanges by name, as they stand now, for work off the window's
    /// thread.</summary>
    public IReadOnlyDictionary<string, SentExchange> Of(string file)
    {
        UiThread.Check();
        Dictionary<string, SentExchange> named = new(StringComparer.Ordinal);
        foreach (SentRequest entry in entries.Where(e => e.Call.Name.Length > 0 && e.Answer is { Error: null } && PathNames.Same(e.Call.File, file)))
        {
            named.TryAdd(entry.Call.Name, new SentExchange(entry.Call, entry.Answer!));
        }
        return named;
    }

    private void Trim()
    {
        while (entries.Count > Most)
        {
            entries.RemoveAt(entries.Count - 1);
        }
        long held = entries.Sum(e => e.Held + e.Sent);
        for (int i = entries.Count - 1; i > 0 && held > MostHeld; i--)
        {
            if (entries[i] is { Held: > 0 } old)
            {
                held -= old.Held;
                old.Answer = old.Answer! with { Bytes = [], Pretty = "This body is no longer held: later answers took its room. Send the request again to read it.", PrettyAs = "body.txt", LetGo = true };
            }
        }
        // What was sent is all that is left to let go of: the oldest go whole.
        while (held > MostHeld && entries.Count > 1)
        {
            held -= entries[^1].Sent;
            entries.RemoveAt(entries.Count - 1);
        }
    }
}
