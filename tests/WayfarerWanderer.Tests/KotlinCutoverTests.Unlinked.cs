using Avalonia.Headless.XUnit;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

// With nothing linked: how often the window gives the Kotlin server a model, and what it says of that meanwhile, as the code before linked builds did.
public sealed partial class KotlinCutoverTests
{
    /// <summary>What 4fb74d1c said, written by it with this very test: of each step the states, one after the other (what is in force of what was asked for), and how many models the server had by then.</summary>
    // Given once less than at the base from the reload of the same on: a server that has the very model, with the same on disk, is not told to read it again. The states are the base's.
    private const string StatesAtTheBase = """
        open:
        0 of 1, working   0
        0 of 1, working   2
        0 of 1   2
        0 of 1, working   2
        1 of 1, working   2
        1 of 1   2
        1 given to server 1
        reload:
        1 of 2, working   2
        2 of 2, working   2
        2 of 2   2
        2 given to server 1
        a reload that fails:
        2 given to server 1
        a reload of the same:
        2 of 3, working   2
        3 of 3, working   2
        3 of 3   2
        2 given to server 1
        a build that made nothing:
        2 given to server 1
        a build that made what was awaited:
        3 of 4, working   2
        4 of 4, working   2
        4 of 4   2
        3 given to server 1
        """;

    [AvaloniaFact]
    public async Task WithNoLinkTheModelsGivenAndTheStatesAreThoseOfTheBase()
    {
        await using Setting on = new();
        string generated = Path.Combine(on.Root, "build", "generated");
        on.Models.Answers.As = made => made with { Modules = [made.Modules[0] with { SourceSets = [made.Modules[0].SourceSets[0] with { Roots = [new(generated, JvmSourceKind.Generated)] }] }] };
        await on.OpenAsync("one");
        JvmLanguageSession session = on.Window.LanguageSession;
        List<string> said = [];
        string last = "";
        static string Line(KotlinModelState? state) => state is null ? "none"
            : $"{state.InForce} of {state.Asked}{(state.IsWorking ? ", working" : "")}{(state.NeedsRestart ? ", to be replaced" : "")} {state.Reason} {state.LeftOut} {state.Gaps.Count}";
        session.KotlinModelChanged += () =>
        {
            lock (said)
                if (Line(session.KotlinState) is var now && now != last) said.Add(last = now);
        };
        async Task StepAsync(string step, Func<Task> what, string has)
        {
            lock (said) said.Add(step + ":");
            await what();
            await on.HasAsync(has, step);
            await Wait.UntilAsync(() => { lock (said) return last == Line(session.KotlinState); }, "the last state to be told", cancel: Cancel);
            lock (said) said.Add($"{on.Stand.Options(on.Stand.Count - 1).Length} given to server {on.Stand.Count}");
        }
        await StepAsync("open", on.AskAsync, "one");
        await StepAsync("reload", () => on.ImportAsync("two"), "two");
        await StepAsync("a reload that fails", async () =>
        {
            on.Models.Before = () => throw new InvalidDataException("bad build");
            await Record.ExceptionAsync(() => on.ImportAsync("worse"));
            await Wait.UntilAsync(() => on.State == "Kotlin · Out of date", "the older model to be told", now: () => on.State ?? "", cancel: Cancel);
            on.Models.Before = () => Task.CompletedTask;
        }, "two");
        await StepAsync("a reload of the same", () => on.ImportAsync("two"), "two");
        await StepAsync("a build that made nothing", async () =>
        {
            await on.Window.Session!.BuildAsync(".", cancellationToken: Cancel);
            await session.TakeBuiltAsync(Cancel);
        }, "two");
        await StepAsync("a build that made what was awaited", async () =>
        {
            int before = on.Stand.Options(0).Length;
            Directory.CreateDirectory(generated);
            await on.Window.Session!.BuildAsync(".", cancellationToken: Cancel);
            await Wait.UntilAsync(() => on.Stand.Options(0).Length > before, "the server to be told of the folder", cancel: Cancel);
        }, "two");
        string all;
        lock (said) all = string.Join('\n', said);
        if (Environment.GetEnvironmentVariable("WAYFARER_UNLINKED_DUMP") is { Length: > 0 } dump) await File.WriteAllTextAsync(Path.Combine(dump, "kotlin-states.txt"), all, Cancel);
        else Assert.Equal(StatesAtTheBase.ReplaceLineEndings("\n"), all);
    }
}
