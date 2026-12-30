// From Passenger 1403602e3 tests/Passenger.Tests/AccessibilityBusTests.cs, MIT (notices/Passenger/LICENSE), over a window of the
// test's own.
using System.Reflection;
using System.Threading.Channels;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.AtSpi;
using Passenger.Editor;
using EditorActions = Passenger.Editor.EditorActions;

namespace WayfarerWanderer.Tests;

/// <summary>What Orca is told of a text on Linux's accessibility bus in the place of Avalonia's own answers (<see cref="AccessibilityBus"/>): over the peers themselves, so
/// a move of Avalonia's version that has the bridge otherwise fails here and not at a person's screen reader.</summary>
public sealed class AccessibilityBusTests
{
    [Fact]
    public void AvaloniasBridgeToTheAccessibilityBusIsAsOursStandOnIt()
    {
        Assert.Null(AccessibilityBus.Install());
        Assert.True(AccessibilityBus.Stands, "Avalonia's own answers are asked still, so Orca hears nothing of the caret");
    }

    [AvaloniaFact]
    public async Task OrcaReadsTheEditorsTextByItsPiecesAndHearsWhatAKeyChangedAndNoMore()
    {
        const string Text = "alpha beta\nsecond \U0001F469\u200D\U0001F4BB line\n";
        string longer = Text + string.Concat(Enumerable.Repeat("a line of a long file\n", 50_000));
        (Window window, CodeEditor editor) = Editing(longer);
        (BusText bus, List<string> told) = Heard(new AccessibleTextPeer(editor, editor.AccessibleText));

        // A place is read by its character, its word and its line, and a long file by the piece.
        Assert.Equal(("l", 1, 2), await bus.GetStringAtOffsetAsync(1, 0));
        Assert.Equal("beta", (await bus.GetStringAtOffsetAsync(7, 1)).Text.Trim());
        Assert.Equal("alpha beta", (await bus.GetStringAtOffsetAsync(7, 3)).Text.TrimEnd('\n'));
        Assert.Equal("\U0001F469\u200D\U0001F4BB", (await bus.GetStringAtOffsetAsync(18, 0)).Text);
        Assert.Equal("second", (await bus.GetTextAfterOffsetAsync(3, 5)).Text[..6]);
        Assert.Equal("alpha beta", (await bus.GetTextBeforeOffsetAsync(12, 5)).Text.TrimEnd('\n'));
        Assert.Equal(longer.Length, bus.CharacterCount);
        Assert.Equal(BusText.MostRead, (await bus.GetTextAsync(0, -1)).Length);

        // Past either end nothing is read, and nothing thrown.
        Assert.Equal(string.Empty, await bus.GetTextAsync(longer.Length + 5, longer.Length + 9));
        Assert.Equal(0, await bus.GetCharacterAtOffsetAsync(-1));
        Assert.Equal(0, await bus.GetCharacterAtOffsetAsync(longer.Length));

        // The caret, what is typed, deleted and chosen are told as they happen.
        Assert.True(editor.TryExecute(EditorActions.Right));
        Assert.Equal(["TextCaretMoved 1"], told);
        Assert.Equal(1, bus.CaretOffset);
        told.Clear();
        window.KeyTextInput("x");
        Assert.Equal(["TextChanged insert 1 1 x", "TextCaretMoved 2"], told);
        told.Clear();
        Assert.True(editor.TryExecute(EditorActions.Backspace));
        Assert.Equal(["TextChanged delete 1 1 x", "TextCaretMoved 1"], told);
        told.Clear();
        editor.Selections = Passenger.Text.SelectionSet.Single(new Passenger.Text.Selection(1, 2));
        Assert.Equal(["TextCaretMoved 2", "TextSelectionChanged"], told);
        Assert.Equal((1, 2), await bus.GetSelectionAsync(0));

        // Orca puts the caret somewhere and chooses for the person.
        Assert.True(await bus.SetCaretOffsetAsync(6));
        Assert.Equal(6, editor.Selections.Primary.Caret);
        Assert.True(await bus.SetSelectionAsync(0, 0, 5));
        Assert.Equal(1, await bus.GetNSelectionsAsync());

        // A field that is there no more tells nothing.
        bus.End();
        told.Clear();
        window.KeyTextInput("y");
        Assert.Empty(told);
        window.Close();
    }

    [AvaloniaFact]
    public void OfARowWrittenAnewOrcaHearsTheLetterThatIsNew()
    {
        (Window window, CodeEditor editor) = Editing("app$ ech\nsecond\n");
        (_, List<string> told) = Heard(new AccessibleTextPeer(editor, editor.AccessibleText));
        editor.AccessibleText.Replace(new Passenger.Text.TextRange(0, 9), "app$ echo\n");
        Assert.Contains("TextChanged insert 8 1 o", told);
        Assert.DoesNotContain(told, line => line.StartsWith("TextChanged delete", StringComparison.Ordinal));
        told.Clear();
        editor.AccessibleText.Replace(new Passenger.Text.TextRange(0, 10), "app$ echo\n");
        Assert.DoesNotContain(told, line => line.StartsWith("TextChanged", StringComparison.Ordinal));
        window.Close();
    }

    /// <summary>A key read by Orca reads what changed, never the whole text, however long the file.</summary>
    [AvaloniaFact]
    public void AKeyCostsNoMoreWithOrcaOnALongFileThanOnAShortOne()
    {
        long small = KeyBytes(40), large = KeyBytes(40_000);
        Assert.True(large - small < 64 * 1024, $"A key Orca hears allocated {large:N0} bytes in 40,000 lines against {small:N0} in 40: the text was read whole");

        static long KeyBytes(int lines)
        {
            (Window window, CodeEditor editor) = Editing(string.Concat(Enumerable.Repeat("a line of a file\n", lines)));
            (_, List<string> told) = Heard(new AccessibleTextPeer(editor, editor.AccessibleText));
            long least = long.MaxValue;
            for (int i = 0; i < 12; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                window.KeyTextInput("x");
                least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
            }
            Assert.Contains(told, line => line.StartsWith("TextChanged insert", StringComparison.Ordinal));
            window.Close();
            return least;
        }
    }

    [AvaloniaFact]
    public async Task OrcaReadsATextBoxAndOfAPasswordItsMarksAlone()
    {
        TextBox box = new() { Text = "one two" };
        (BusText bus, List<string> told) = Heard(ControlAutomationPeer.CreatePeerForElement(box));
        box.CaretIndex = 4;
        Assert.Contains("TextCaretMoved 4", told);
        Assert.Equal(("two", 4, 7), await bus.GetStringAtOffsetAsync(5, 1));
        told.Clear();
        box.Text = "one too";
        Assert.Contains("TextChanged delete 5 1 w", told);
        Assert.Contains("TextChanged insert 5 1 o", told);
        box.Text = "one\ntwo";
        Assert.Equal(("two", 4, 7), await bus.GetTextAfterOffsetAsync(1, 5));
        TextBox secret = new() { Text = "hidden", PasswordChar = '*' };
        (BusText marks, List<string> marked) = Heard(ControlAutomationPeer.CreatePeerForElement(secret));
        secret.Text = "hidden!";
        Assert.Equal("*******", await marks.GetTextAsync(0, -1));
        Assert.DoesNotContain(marked, line => line.Contains('!', StringComparison.Ordinal));
    }

    /// <summary>What leaves for the bus as Wayfarer tells a person something: Avalonia's bridge over a wire of the test's.</summary>
    [AvaloniaFact]
    public async Task OrcaIsToldOnceAndHowSoonWhatAWindowTellsAPerson()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The accessibility bus is Linux's");
        Small window = new() { Width = 400, Height = 300, Content = new DockPanel() };
        window.Show();
        using (BusWire wire = BusWire.Stand(window))
        {
            Announcer announcer = Announcer.Of(window) ?? throw new InvalidOperationException("the window tells nobody anything");
            // Met as Orca meets it, so that a bridge which announces its changed words by itself is on the wire too: then all would be said twice, and ours has to go.
            AccessibilityBus.MakeKnown(ControlAutomationPeer.CreatePeerForElement(window), ControlAutomationPeer.CreatePeerForElement(announcer.Region));
            announcer.Tell("3 files changed", Urgency.Polite);
            announcer.Tell("3 files changed", Urgency.Polite);
            announcer.FlushNow();
            announcer.Tell("the build failed", Urgency.Assertive);
            announcer.FlushNow();
            announcer.Tell("the end", Urgency.Polite);
            announcer.FlushNow();
            // The bridge sends from a thread of its own, one after another: with the last on the wire all before it are.
            await Wait.UntilAsync(() => wire.Announced.Contains(("the end", 1)), "the last to be on the wire");
            Assert.Equal([("3 files changed", 1), ("the build failed", 2), ("the end", 1)], wire.Announced);
            Assert.Contains(wire.Members, member => member == "PropertyChange");
        }
        window.Close();
    }

    private sealed class Small : IdeWindow;

    private static (Window Window, CodeEditor Editor) Editing(string text)
    {
        CodeEditor editor = new() { Document = new Passenger.Text.TextDocument(text) };
        Window window = new() { Width = 900, Height = 600, Content = editor };
        window.Show();
        StickyLinesTests.Settle(window);
        editor.Focus();
        return (window, editor);
    }

    /// <summary>A field's answers with what is told of it, as the bus' signals would carry it.</summary>
    private static (BusText Bus, List<string> Told) Heard(AutomationPeer peer)
    {
        List<string> told = [];
        BusText bus = new(BusTexts.Of(peer)!, (what, detail, first, second, words) => told.Add(string.Join(' ', new[] { what, detail, what == "TextSelectionChanged" ? string.Empty : $"{first}", second > 0 ? $"{second}" : string.Empty, words ?? string.Empty }.Where(part => part.Length > 0))))
        {
            Placed = (place, _) => place, InWindow = (at, _) => at,
        };
        return (bus, told);
    }
}

/// <summary>The accessibility bus in the place of a real one: Avalonia's bridge with a window in it, and each message that leaves it. The bridge is internal to Avalonia, so it is put up by
/// its members' names, and one that has them otherwise fails here.</summary>
internal sealed class BusWire : IDisposable
{
    public const string Bridge = "Avalonia.FreeDesktop.AtSpi";

    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly FieldInfo Known = typeof(AccessibilityBus).GetField("server", Any)!;

    private readonly Wire wire;

    private BusWire(Wire wire) => this.wire = wire;

    /// <summary>What was announced, and how soon it is to be said: 1 after what is being said, 2 at once.</summary>
    public IReadOnlyList<(string Words, int How)> Announced => [.. wire.Kept().Where(message => (string?)Of(message, "Member") == "Announcement").Select(message => (IReadOnlyList<object>)Of(message, "Body")!)
        .Select(body => ((string)Of(body[3], "Value")!, (int)body[1]))];

    /// <summary>The name of each signal and call that left.</summary>
    public IReadOnlyList<string?> Members => [.. wire.Kept().Select(message => (string?)Of(message, "Member"))];

    public static BusWire Stand(Window window)
    {
        Assembly bridge = Assembly.Load(Bridge);
        Type server = bridge.GetType(Bridge + ".AtSpiServer", throwOnError: true)!, connection = bridge.GetType("Avalonia.DBus.DBusConnection", throwOnError: true)!;
        object wire = DispatchProxy.Create(bridge.GetType("Avalonia.DBus.IDBusWireConnection", throwOnError: true)!, typeof(Wire)), made = Activator.CreateInstance(server, nonPublic: true)!;
        ((Wire)wire).Message = bridge.GetType("Avalonia.DBus.DBusMessage", throwOnError: true)!;
        Set("_a11yConnection", connection.GetConstructors(Any)[0].Invoke([wire, null]));
        Set("_appRoot", bridge.GetType(Bridge + ".ApplicationAtSpiNode", throwOnError: true)!.GetConstructors(Any)[0].Invoke([null]));
        Set("_syncContext", SynchronizationContext.Current);
        Set("_isEmbedded", true);
        server.GetMethod("AddWindow", Any)!.Invoke(made, [ControlAutomationPeer.CreatePeerForElement(window)]);
        Known.SetValue(null, made);
        return new BusWire((Wire)wire);

        void Set(string field, object? value) => (server.GetField(field, Any) ?? throw new MissingFieldException(server.Name, field)).SetValue(made, value);
    }

    public void Dispose() => Known.SetValue(null, null);

    private static object? Of(object from, string property) => from.GetType().GetProperty(property, Any)!.GetValue(from);

    /// <summary>The wire's far end, which nobody is at: what is sent is kept, and a question is never answered.</summary>
    internal class Wire : DispatchProxy
    {
        private readonly List<object> sent = [];

        public Type Message { get; set; } = typeof(object);

        public object[] Kept()
        {
            lock (sent)
            {
                return [.. sent];
            }
        }

        protected override object? Invoke(MethodInfo? asked, object?[]? with)
        {
            switch (asked!.Name)
            {
                case "SendAsync":
                    lock (sent)
                    {
                        sent.Add(with![0]!);
                    }
                    return Task.CompletedTask;
                case "SendWithReplyAsync":
                    object never = Activator.CreateInstance(typeof(TaskCompletionSource<>).MakeGenericType(Message))!;
                    return never.GetType().GetProperty("Task")!.GetValue(never);
                case "GetUniqueNameAsync":
                    return Task.FromResult<string?>(":1.1");
                case "get_ReceivingReader":
                    object nothing = typeof(Channel).GetMethod(nameof(Channel.CreateUnbounded), [])!.MakeGenericMethod(asked.ReturnType.GetGenericArguments()).Invoke(null, null)!;
                    return nothing.GetType().GetProperty("Reader")!.GetValue(nothing);
                default:
                    return asked.ReturnType == typeof(ValueTask) ? default(ValueTask) : null;
            }
        }
    }
}
