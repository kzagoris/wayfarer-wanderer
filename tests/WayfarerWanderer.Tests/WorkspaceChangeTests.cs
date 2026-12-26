using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>
/// The oracle: whatever is done to an opened folder and the builds linked in it, what the window has is what one opened anew on the same builds would have. That is compared
/// after each step, by a comparison of the test's own and never by <see cref="WorkspaceChanges"/>, which is judged here too. A wrong result is a model, a health, an owner or
/// a server's file that is not the new window's, an evaluation too many or too few, or a model replaced by an equal one, or kept where it is another.
/// </summary>
public sealed partial class WorkspaceChangeTests(ITestOutputHelper output)
{
    private const int Length = 18;

    private static readonly string[] Kinds =
    [
        "add", "remove", "reorder", "rename", "dependency", "undepend", "swap", "option", "root", "output", "label", "touch", "reload",
        "cancel", "fail", "break", "repair", "unlink", "link", "trust", "late", "claim",
        "platforms", "target", "set", "compile", "variant", "reopen",
    ];

    /// <summary>What only the Kotlin server is told of.</summary>
    private static readonly string[] PlatformKinds = ["platforms", "target", "set", "compile", "variant"];

    /// <summary>What happens on disk alone, put between the others.</summary>
    private static readonly string[] DiskKinds = ["burst", "disk"];

    /// <summary>What a step is named, the steps before it, the step, how often its owner is evaluated in it, and whether its owner has another model then.</summary>
    private static readonly (string Name, Step[] First, Step Step, int Times, bool IsAnother)[] Cases =
    [
        ("add a module", [], new("add"), 1, true),
        ("remove a module", [], new("remove", Pick: 1), 1, true),
        ("reorder modules", [], new("reorder"), 1, true),
        ("rename a module that another uses", [], new("rename"), 1, true),
        ("add a dependency", [], new("dependency", Pick: 1), 1, true),
        ("remove a dependency", [], new("undepend", Pick: 1), 1, true),
        ("reorder dependencies", [], new("swap"), 1, true),
        ("change an option", [], new("option"), 1, true),
        ("change a source root", [], new("root"), 1, true),
        ("change an output", [], new("output"), 1, true),
        ("change a label", [], new("label"), 1, true),
        ("touch a build file", [], new("touch"), 1, false),
        ("write a build file five times", [], new("burst"), 1, false),
        ("build a library anew", [], new("disk", Pick: 0), 1, false),
        ("generate a source", [], new("disk", Pick: 1), 1, false),
        ("generate it anew", [new("disk", Pick: 1)], new("disk", Pick: 1), 1, false),
        ("take what is generated away", [new("disk", Pick: 1)], new("disk", Pick: 2), 1, false),
        ("write a class", [], new("disk", Pick: 3), 1, false),
        ("reload with no change", [], new("reload"), 1, false),
        ("cancel an import that answers all the same", [], new("cancel", Pick: 0), 1, false),
        ("cancel an import", [], new("cancel", Pick: 1), 1, false),
        ("import what a cancelled import left", [new("cancel")], new("reload"), 1, true),
        ("fail", [], new("fail"), 1, false),
        ("find the same model after a failure", [new("fail")], new("reload"), 1, false),
        ("find another model after a failure", [new("fail")], new("add"), 1, true),
        ("fail a module", [], new("break"), 1, true),
        ("fail a module again", [new("break")], new("reload"), 1, false),
        ("repair a module", [new("break")], new("repair"), 1, true),
        ("repair a module that changed meanwhile", [new("break"), new("option")], new("repair"), 1, true),
        ("take trust back and give it again", [], new("trust"), 1, true),
        ("give trust again to a build with a failed module", [new("break")], new("trust"), 1, true),
        ("an import superseded by one with more", [], new("late", Pick: 0), 2, true),
        ("an import told of after a newer one with more", [], new("late", Pick: 1), 2, true),
        ("an import superseded by one of the same", [], new("late", Pick: 2), 2, true),
        ("an import told of after a newer one of the same", [], new("late", Pick: 3), 2, true),
        ("make a module multiplatform", [], new("platforms", Pick: 1), 1, true),
        ("make a module what it was", [new("platforms", Pick: 1)], new("platforms", Pick: 1), 1, true),
        ("add a target", [new("platforms", Pick: 1)], new("target", Pick: 1), 1, true),
        ("reorder targets", [new("platforms", Pick: 1)], new("target", Pick: 3), 1, true),
        ("remove a target", [new("platforms", Pick: 1)], new("target", Pick: 5), 1, true),
        ("put a set between", [new("platforms", Pick: 1)], new("set", Pick: 1), 1, true),
        ("move a platform's sources", [new("platforms", Pick: 1)], new("set", Pick: 3), 1, true),
        ("change a platform's compilation", [new("platforms", Pick: 1)], new("compile", Pick: 1), 1, true),
        ("make a module Android's", [], new("variant", Pick: 1), 1, true),
        ("select another variant", [new("variant", Pick: 1)], new("variant", Pick: 1), 1, true),
        ("fail an Android module", [new("variant", Pick: 1)], new("break", Pick: 1), 1, true),
        ("write a script while an Android module fails", [new("variant", Pick: 1), new("break", Pick: 1)], new("touch"), 1, true),
        ("open again", [], new("reopen"), 0, false),
        ("open again after a file was touched", [new("touch")], new("reopen"), 0, false),
        ("open again with platforms", [new("platforms", Pick: 1), new("variant")], new("reopen"), 0, false),
        ("open again after a failure", [new("fail")], new("reopen"), 0, false),
        ("open again after a cancelled import", [new("cancel")], new("reopen"), 0, false),
        ("open again with a failed module", [new("break")], new("reopen"), 1, false),
        ("add a module in a window opened again", [new("swap"), new("reopen")], new("add"), 1, true),
        ("open again on files written meanwhile", [], new("reopen", Pick: 1), 1, true),
    ];

    public static TheoryData<string, bool> Named
    {
        get
        {
            TheoryData<string, bool> rows = [];
            foreach (var one in Cases)
                foreach (bool several in new[] { false, true }) rows.Add(one.Name, several);
            return rows;
        }
    }

    /// <summary>One owner is the opened folder's build, with no link. Of several it is the link a that the step is of, and the others are left alone.</summary>
    [Theory]
    [MemberData(nameof(Named))]
    public async Task AStepLeavesWhatAWindowOpenedAnewHas(string name, bool several)
    {
        await AllAsync();
        (await NamedAtOnce.Value)[(name, several)]?.Throw();
    }

    /// <summary>The long tests, begun together with the named steps: most of what they take is waiting for the disk.</summary>
    private static readonly Lazy<(Dictionary<(bool Several, int First, int Count), Task<string>> Sequences, Dictionary<bool, Task<string>> Comparisons)> LongAtOnce = new(() => (
        new[] { (false, 2, 5), (true, 38, 7) }.ToDictionary(one => one, one => Task.Run(() => SequenceAsync(one.Item1, one.Item2, one.Item3))),
        new[] { false, true }.ToDictionary(several => several, several => Task.Run(() => ComparisonAsync(several)))));

    /// <summary>Until all that is done at once is over, well or not: none goes on past the test that began it.</summary>
    private static async Task AllAsync() =>
        await Task.WhenAll([NamedAtOnce.Value, .. LongAtOnce.Value.Sequences.Values, .. LongAtOnce.Value.Comparisons.Values]).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    /// <summary>What came of each named step, null for all well. They are done at once, by the first test that asks and before it ends: each has a folder of its own.</summary>
    private static readonly Lazy<Task<ConcurrentDictionary<(string, bool), ExceptionDispatchInfo?>>> NamedAtOnce = new(async () =>
    {
        ConcurrentDictionary<(string, bool), ExceptionDispatchInfo?> came = [];
        await Parallel.ForEachAsync(Cases.SelectMany(one => new[] { (one.Name, false), (one.Name, true) }), new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, async (one, _) =>
        {
            try
            {
                await StepAsync(one.Item1, one.Item2);
                came[one] = null;
            }
            catch (Exception wrong)
            {
                came[one] = ExceptionDispatchInfo.Capture(wrong);
            }
        });
        return came;
    });

    private static async Task StepAsync(string name, bool several)
    {
        var (_, first, step, times, isAnother) = Cases.Single(one => one.Name == name);
        int owner = several ? 1 : 0;
        // A link that is trusted again opens with what was kept of it.
        if (step.Kind == "trust" && several && first.Length == 0) times = 0;
        await using World world = new();
        await world.OpenAsync(several);
        foreach (Step one in first) await world.DoAsync(one with { Owner = owner });
        var before = world.Last!;
        await world.DoAsync(step with { Owner = owner });
        Assert.Equal(several ? [0, times, 0] : [times, 0, 0], world.Evaluated);
        // Another window has models and servers of its own, and each server is given its model once.
        if (step.Kind == "reopen")
        {
            Assert.Equal([false, false, false], world.Kept);
            Assert.Equal((!isAnother, !isAnother), (before.Java == world.Last!.Java, before.Kotlin == world.Last.Kotlin));
            Assert.Equal((1, 1), (world.JavaAsked, world.KotlinAsked));
            return;
        }
        Assert.Equal(several ? [true, !isAnother, true] : [!isAnother, false, false], world.Kept);
        // What the servers are given shows the change, so that their agreement above says something.
        if (step.Kind is "add" or "remove" or "rename" or "dependency" or "undepend" or "swap" or "option" or "root" || step is { Kind: "late", Pick: < 2 })
        {
            Assert.False(before.Java == world.Last!.Java, "the Java server's projects are as they were");
            Assert.False(before.Kotlin == world.Last.Kotlin, "the Kotlin server's workspace is as it was");
        }
        if (PlatformKinds.Contains(step.Kind))
        {
            Assert.True(before.Java == world.Last!.Java, "the Java server's projects are others");
            Assert.False(before.Kotlin == world.Last.Kotlin, "the Kotlin server's workspace is as it was");
            // Android's own classes are on the disk that is looked at for both servers: the Java server is asked once as they come, though its file is the same.
            Assert.Equal((step.Kind == "variant" && first.Length == 0 ? 1 : 0, 1), (world.JavaAsked, world.KotlinAsked));
            // The tree marks the folders of platforms too, and nothing of how they are compiled.
            Assert.Equal(step.Kind != "compile", world.IsMarked);
            return;
        }
        // The model says nothing of the disk: only a folder that came or went is another project, and both servers look again for all of it.
        if (step.Kind == "disk")
        {
            bool isFolder = step.Pick == 2 || step.Pick == 1 && first.Length == 0;
            Assert.Equal(!isFolder, before.Java == world.Last!.Java);
            Assert.False(world.IsMarked);
            Assert.Equal((1, 1), (world.JavaAsked, world.KotlinAsked));
            return;
        }
        if (!isAnother) Assert.Equal(before, world.Last);
        // The project tree is marked again for what its rows say. The two that are swapped are a module and a library: what each place calls its module is a label, which is marked too.
        if (!isAnother || step.Kind is "dependency" or "undepend" or "option") Assert.False(world.IsMarked);
        else if (step.Kind is "add" or "remove" or "reorder" or "rename" or "swap" or "root" or "output" or "label" or "break") Assert.True(world.IsMarked);
        // The Java server is asked for other projects and after a loss of trust, and not for the same ones.
        if (before.Java != world.Last!.Java || step.Kind == "trust") Assert.Equal(1, world.JavaAsked);
        else if (!isAnother || step.Kind == "label") Assert.Equal(0, world.JavaAsked);
        // So is the Kotlin server; that of a link which lost its trust may have been given the others meanwhile.
        if (step.Kind == "trust") Assert.InRange(world.KotlinAsked, 1, several ? 2 : 1);
        else if (before.Kotlin != world.Last.Kotlin) Assert.Equal(1, world.KotlinAsked);
        else if (!isAnother || step.Kind == "label") Assert.Equal(0, world.KotlinAsked);
    }

    /// <summary>With the opened folder alone, the one link comes and goes; with two, one of them.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABuildIsUnlinkedAndLinkedAgain(bool several)
    {
        await using World world = new();
        await world.OpenAsync(several);
        if (!several) await world.DoAsync(new("link", 1));
        await world.DoAsync(new("add", 1));
        await world.DoAsync(new("unlink", 1));
        Assert.Equal([0, 0, 0], world.Evaluated);
        Assert.Equal([true, false, several], world.Kept);
        Assert.Equal(several ? 2 : 1, world.Held.View.Slices.Count);
        await world.DoAsync(new("link", 1));
        Assert.Equal([0, 1, 0], world.Evaluated);
        Assert.Equal([true, false, several], world.Kept);
        Assert.Equal(several ? 3 : 2, world.Held.View.Slices.Count);
    }

    /// <summary>The opened folder's build comes to have a link's folder, and lets it go: the link is evaluated then only where it was asked for meanwhile.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFolderOfTwoBuildsIsTheFirstsUntilThatLetsGo(bool isAskedFor)
    {
        await using World world = new();
        await world.OpenAsync(several: true);
        await world.DoAsync(new("claim"));
        Assert.Equal([1, 0, 0], world.Evaluated);
        Assert.Equal(SliceState.Conflict, world.Held.View.Slices[1].Health.State);
        Assert.Equal(2, world.Held.Hold()!.Owners.Count);
        if (isAskedFor) await world.DoAsync(new("option", 1));
        Assert.Equal(isAskedFor ? [0, 0, 0] : [1, 0, 0], world.Evaluated);
        await world.DoAsync(new("claim"));
        Assert.Equal([1, isAskedFor ? 1 : 0, 0], world.Evaluated);
        Assert.Equal(3, world.Held.Hold()!.Owners.Count);
    }

    /// <summary>Twelve sequences, the same in every run: five of the opened folder alone, seven with two links. Each has a folder of its own, so they run at once.</summary>
    [Theory]
    [InlineData(false, 2, 5)]
    [InlineData(true, 38, 7)]
    public async Task ASequenceLeavesWhatAWindowOpenedAnewHas(bool several, int first, int count)
    {
        await AllAsync();
        output.WriteLine(await LongAtOnce.Value.Sequences[(several, first, count)]);
    }

    private static async Task<string> SequenceAsync(bool several, int first, int count)
    {
        ConcurrentDictionary<string, int> done = [];
        int[] seeds = [.. Enumerable.Range(first, count)];
        string?[] failures = await Task.WhenAll(seeds.Select(seed => Task.Run(() => FailureAsync(StepsAndDisk(seed, several), several, done: done), TestContext.Current.CancellationToken)));
        if (Array.FindIndex(failures, failure => failure is not null) is >= 0 and var at)
        {
            (Step[] least, string why) = await ShrunkAsync(StepsAndDisk(seeds[at], several), several, failures[at]!);
            Assert.Fail($"seed {seeds[at]}: {string.Join(", ", least.AsEnumerable())}\n{why}");
        }
        // A step that cannot be done where it comes says nothing: each kind was done somewhere, and two thirds of the steps were.
        Assert.Equal((several ? Kinds : Kinds.Except(["unlink", "link", "claim"])).Concat(DiskKinds).Order(), done.Keys.Order());
        int all = StepsAndDisk(first, several).Length;
        Assert.InRange(done.Values.Sum(), count * all * 2 / 3, count * all);
        return string.Join(", ", done.OrderBy(one => one.Key).Select(one => $"{one.Key} {one.Value}"));
    }

    /// <summary>A comparison that takes dependencies in another order for the same ones is found, and told of in three steps at most. The right one passes the same steps.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AComparisonThatForgetsAnOrderIsFound(bool several)
    {
        await AllAsync();
        output.WriteLine(await LongAtOnce.Value.Comparisons[several]);
    }

    private static async Task<string> ComparisonAsync(bool several)
    {
        static bool Wrong(WorkspaceSnapshot last, WorkspaceSnapshot next) => WorkspaceChanges.Between(last, next).IsNone || Deep.Of(last, isOrdered: false) == Deep.Of(next, isOrdered: false);
        Step[] steps = [.. Steps(3, several).Where(step => step.Kind != "swap").Take(8), new("swap", several ? 2 : 0), .. Steps(4, several).Take(4)];
        string?[] failures = await Task.WhenAll(new[] { null, (Func<WorkspaceSnapshot, WorkspaceSnapshot, bool>)Wrong }.Select(equal => Task.Run(() => FailureAsync(steps, several, equal), TestContext.Current.CancellationToken)));
        Assert.True(failures[0] is null, failures[0]);
        string? failure = failures[1];
        Assert.NotNull(failure);
        (Step[] least, string why) = await ShrunkAsync(steps, several, failure, Wrong);
        Assert.InRange(least.Length, 1, 3);
        Assert.Contains(least, step => step.Kind == "swap");
        return $"{string.Join(", ", least.AsEnumerable())}\n{why}";
    }

    /// <summary>The test's own comparison tells every kind of change from none, or its agreement would say nothing.</summary>
    [Fact]
    public void WhatComparesIsNoneOfTheProducts()
    {
        JvmModuleKey key = new(new(new(JvmBuildSystem.Maven, "/r", "pom.xml"), "/r"), "core/pom.xml");
        JvmSourceSet set = new("core:main", "main", false, [], ["/out"], [new("/one.jar", null, null), new("/two.jar", null, null)], []) { Key = new(key, "main") };
        string of = Deep.Of(set);
        Assert.True(of == Deep.Of(set with { Outputs = ["/out"] }), "an equal set is another");
        Assert.All((JvmSourceSet[])[set with { Outputs = ["/other"] }, set with { Id = "x" }, set with { CompileClasspath = [.. set.CompileClasspath.Reverse()] }, set with { Compiler = new() }, set with { Key = new(key, "test") }],
            other => Assert.False(of == Deep.Of(other), "another set is the same"));
        Assert.Equal(Deep.Of(new JvmBuildInput("/pom.xml", 1, 2)), Deep.Of(new JvmBuildInput("/pom.xml", 3, 4)));
    }

    private static Step[] Steps(int seed, bool several)
    {
        Random random = new(seed);
        string[] kinds = several ? Kinds : [.. Kinds.Except(["unlink", "link", "claim"])];
        return [.. Enumerable.Range(0, Length).Select(_ => new Step(kinds[random.Next(kinds.Length)], several ? random.Next(3) : 0, random.Next(12)))];
    }

    /// <summary>The same with builds outside the IDE, and build files written over and over, after every third.</summary>
    private static Step[] StepsAndDisk(int seed, bool several)
    {
        Random random = new(seed);
        return [.. Steps(seed, several).Chunk(3).SelectMany(three => three.Append(new(DiskKinds[random.Next(DiskKinds.Length)], several ? random.Next(3) : 0, random.Next(12))))];
    }

    /// <summary>What is wrong after the first step that leaves something wrong; null where none does.</summary>
    private static async Task<string?> FailureAsync(IReadOnlyList<Step> steps, bool several, Func<WorkspaceSnapshot, WorkspaceSnapshot, bool>? equal = null, ConcurrentDictionary<string, int>? done = null)
    {
        await using World world = new(equal);
        await world.OpenAsync(several);
        foreach (Step step in steps)
        {
            try
            {
                int links = world.Held.View.Slices.Count;
                await world.DoAsync(step);
                if (world.Evaluated.Sum() > 0 || links != world.Held.View.Slices.Count) done?.AddOrUpdate(step.Kind, 1, (_, before) => before + 1);
            }
            catch (Exception wrong) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
            {
                return $"after {step}: {(wrong.Message.Length > 1500 ? wrong.Message[..1500] : wrong.Message)}";
            }
        }
        return null;
    }

    /// <summary>The steps that are left once none can be left out and something is wrong still.</summary>
    private static async Task<(Step[] Steps, string Why)> ShrunkAsync(Step[] steps, bool several, string why, Func<WorkspaceSnapshot, WorkspaceSnapshot, bool>? equal = null)
    {
        for (int size = steps.Length / 2; size > 0;)
        {
            bool isLess = false;
            // The first part that can be left out is, as if they were tried one after the other: they are tried at once.
            for (int from = 0; from < steps.Length;)
            {
                Step[] all = steps;
                (int At, Step[] Fewer)[] tries = [.. Enumerable.Range(0, (all.Length - from + size - 1) / size).Select(part => from + part * size)
                    .Select(at => (at, (Step[])[.. all[..at], .. all[Math.Min(at + size, all.Length)..]])).Where(one => one.Item2.Length > 0)];
                string?[] still = await Task.WhenAll(tries.Select(one => Task.Run(() => FailureAsync(one.Fewer, several, equal), TestContext.Current.CancellationToken)));
                int first = Array.FindIndex(still, failure => failure is not null);
                if (first < 0) break;
                (steps, why, isLess, from) = (tries[first].Fewer, still[first]!, true, tries[first].At);
            }
            if (!isLess || size > 1) size /= 2;
        }
        return (steps, why);
    }

    /// <summary>A model as text, by reflection: each property that is given, lists in their order, and no stamp.</summary>
    private static class Deep
    {
        private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Properties = [];
        private static readonly HashSet<string> Stamps = ["Generation", "Modified", "Length"], Unordered = ["Builds", "BuildInputs", "Retained"];

        public static string Of(object? value, bool isOrdered = true, params string[] without)
        {
            StringBuilder to = new();
            Write(to, value, isOrdered, true, without);
            return to.ToString();
        }

        public static void Same(object expected, object actual)
        {
            string[] wanted = Of(expected).Split('\n'), has = Of(actual).Split('\n');
            int at = wanted.Zip(has).TakeWhile(pair => pair.First == pair.Second).Count();
            if (at < wanted.Length || at < has.Length) Assert.Fail($"the model is not the new window's, first at line {at}");
        }

        private static void Write(StringBuilder to, object? value, bool isOrdered, bool inOrder, string[] without)
        {
            switch (value)
            {
                case null:
                    to.Append("null\n");
                    break;
                case string or Enum or IFormattable or bool:
                    to.Append(value).Append('\n');
                    break;
                case IEnumerable list:
                    List<string> parts = [.. list.Cast<object?>().Select(one => Of(one, isOrdered))];
                    if (!inOrder) parts.Sort(StringComparer.Ordinal);
                    to.Append('[').Append(parts.Count).Append('\n').AppendJoin("", parts).Append("]\n");
                    break;
                default:
                    Type type = value.GetType();
                    to.Append(type.Name).Append('\n');
                    foreach (PropertyInfo property in Properties.GetOrAdd(type, Given))
                    {
                        if (without.Contains(property.Name)) continue;
                        to.Append('.').Append(property.Name).Append('=');
                        Write(to, property.GetValue(value), isOrdered, !Unordered.Contains(property.Name) && (isOrdered || property.Name is not ("CompileClasspath" or "RuntimeClasspath" or "Compile" or "Test" or "Runtime")), []);
                    }
                    break;
            }
        }

        private static PropertyInfo[] Given(Type type)
        {
            PropertyInfo[] all = [.. type.GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(property => property.GetIndexParameters().Length == 0 && !Stamps.Contains(property.Name))];
            return all.Any(property => property.CanWrite) ? [.. all.Where(property => property.CanWrite)] : all;
        }
    }

    /// <summary>Holds what <see cref="WorkspaceChanges"/> tells of two revisions to the two.</summary>
    private static class Changes
    {
        public static void Hold(WorkspaceSnapshot before, WorkspaceSnapshot after)
        {
            WorkspaceChanges told = WorkspaceChanges.Between(before, after);
            Assert.False(told.IsWhole);
            Assert.Equal(Deep.Of(before) == Deep.Of(after), told.IsNone);
            Parts(told.Modules, before.Modules, after.Modules, module => module.Key, module => module.SourceSets.Count > 0 ? ["SourceSets", "Compilations", "Platforms", "SourceRoots", "Classpath"] : ["Compilations", "Platforms", "SourceSets"]);
            // The order of sets and compilations is told within a module, as that of the modules is theirs.
            foreach (JvmModuleKey key in before.Modules.Concat(after.Modules).Select(module => module.Key).Distinct())
            {
                JvmModule? was = before.Modules.FirstOrDefault(module => module.Key == key), now = after.Modules.FirstOrDefault(module => module.Key == key);
                Parts(Within(told.SourceSets, set => set.Module == key), was?.SourceSets ?? [], now?.SourceSets ?? [], set => set.Key, set => set.Compile is null ? [] : ["Compiler", "Jdk"]);
                Parts(Within(told.Compilations, one => one.Module == key), was?.Compilations ?? [], now?.Compilations ?? [], one => one.Key, _ => []);
                Parts(Within(told.PlatformSourceSets, set => set.Module == key), was?.Platforms?.SourceSets ?? [], now?.Platforms?.SourceSets ?? [], set => set.Key, _ => []);
                Parts(Within(told.PlatformCompilations, one => one.Module == key), was?.Platforms?.Compilations ?? [], now?.Platforms?.Compilations ?? [], one => one.Key, _ => []);
            }
            JvmModule[] Platforms(WorkspaceSnapshot of) => [.. of.Modules.Where(module => module.Platforms is not null)];
            // Their order is that of the modules, which is told there.
            Assert.Empty(told.Platforms.Reordered);
            Parts(told.Platforms, Platforms(before), Platforms(after), module => module.Key, _ => ["SourceSets", "Compilations"], module => module.Platforms!, isOrdered: false);
            Assert.Equal(told.Owner == WorkspaceOwnerChanges.None, Deep.Of(before, true, "Modules", "MainClasses", "Tasks") == Deep.Of(after, true, "Modules", "MainClasses", "Tasks"));
        }

        private static WorkspacePartChanges<TKey> Within<TKey>(WorkspacePartChanges<TKey> told, Func<TKey, bool> isIts) where TKey : notnull =>
            new([.. told.Added.Where(isIts)], [.. told.Removed.Where(isIts)], [.. told.Changed.Where(one => isIts(one.Key))], [.. told.Reordered.Where(isIts)]);

        private static void Parts<TKey, TPart>(WorkspacePartChanges<TKey> told, IReadOnlyList<TPart> before, IReadOnlyList<TPart> after, Func<TPart, TKey> keyOf, Func<TPart, string[]> without,
            Func<TPart, object>? valueOf = null, bool isOrdered = true) where TKey : notnull
        {
            TKey[] was = [.. before.Select(keyOf)], now = [.. after.Select(keyOf)];
            Assert.Equal(was.Except(now).ToHashSet(), told.Removed.ToHashSet());
            Assert.Equal(now.Except(was).ToHashSet(), told.Added.ToHashSet());
            // What is said of the older list makes the newer one: those that stay keep their places among them, but for those said to have moved.
            TKey[] stayed = [.. was.Except(told.Removed)], wanted = [.. now.Except(told.Added)];
            HashSet<TKey> moved = [.. told.Reordered];
            Queue<TKey> next = new(wanted.Where(moved.Contains));
            if (isOrdered) Assert.Equal(wanted, stayed.Select(key => moved.Contains(key) ? next.Dequeue() : key));
            Dictionary<TKey, TPart> older = before.ToDictionary(keyOf);
            HashSet<TKey> changed = [.. told.Changed.Select(one => one.Key)];
            foreach (TPart part in after)
            {
                if (!older.TryGetValue(keyOf(part), out TPart? had)) continue;
                bool isSame = Deep.Of(valueOf?.Invoke(had) ?? had, true, without(had)) == Deep.Of(valueOf?.Invoke(part) ?? part, true, without(part));
                Assert.True(isSame != changed.Contains(keyOf(part)), $"{keyOf(part)} is told as {told.KindsOf(keyOf(part))} and is {(isSame ? "the same" : "another")}");
            }
        }
    }
}
