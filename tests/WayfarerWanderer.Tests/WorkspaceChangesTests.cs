using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What <see cref="WorkspaceChanges"/> says of two revisions. A field that it forgot would leave a server or a window with what is no longer so, which nothing else
/// would tell: so each field of the model is found by reflection, and each is changed by itself.</summary>
public sealed class WorkspaceChangesTests(ITestOutputHelper said)
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static readonly string Folder = Path.GetFullPath("changes");
    private static readonly JvmOwnerKey Owner = new(JvmBuildSystem.Gradle, Folder, "settings.gradle");
    private static readonly JvmBuildKey Build = new(Owner, Folder);
    private static readonly Dictionary<(Type, string), WorkspaceField> Fields = WorkspaceFields.All.ToDictionary(field => (field.Of, field.Name));

    // 1. The table and the records.

    [Fact]
    public void EveryFieldOfTheModelIsDecided()
    {
        HashSet<(Type, string)> reached = Reached(typeof(WorkspaceSnapshot));
        Assert.Equal([], Undecided(reached));
        Assert.Equal([], Fields.Keys.Where(key => !reached.Contains(key)).Select(key => $"{key.Item1.Name}.{key.Item2} is decided and is not there"));
        // The walk goes all the way down.
        Assert.Contains((typeof(JvmKotlinPluginOption), "Value"), reached);
        Assert.Contains((typeof(JvmOptionSource), "Overrides"), reached);
        Assert.Contains((typeof(JvmModule), "classpath"), reached);
        Assert.All(Fields.Values.Where(field => field.Role == WorkspaceFieldRole.Derived), field =>
        {
            Assert.NotEmpty(field.From);
            Assert.All(field.From, from => Assert.True(Fields.TryGetValue((field.Of, from), out WorkspaceField? source) && source.Role != WorkspaceFieldRole.Derived, $"{field.Name} is made of {from}"));
        });
    }

    private sealed record Unlisted(JvmSourceRoot Root)
    {
        private readonly int hidden = 1;

        private string Said => $"{hidden}";

        public override string ToString() => Said;
    }

    private sealed record Holder(IReadOnlyList<Unlisted> Inner);

    [Fact]
    public void AFieldWithNoDecisionIsNamed() => Assert.Equal(["Holder.Inner", "Unlisted.Root", "Unlisted.Said", "Unlisted.hidden"], Undecided(Reached(typeof(Holder))));

    private static string[] Undecided(IEnumerable<(Type Of, string Name)> reached) =>
        [.. reached.Where(key => !Fields.ContainsKey(key)).Select(key => $"{key.Of.Name}.{key.Name}").Order(StringComparer.Ordinal)];

    private static bool IsRecord(Type type) => type.GetMethod("<Clone>$", BindingFlags.Instance | BindingFlags.Public) is not null;

    private static HashSet<(Type, string)> Reached(Type root)
    {
        HashSet<(Type, string)> found = [];
        HashSet<Type> seen = [];
        Queue<Type> next = new([root]);
        // What is made of other fields has nothing of its own in it.
        void Into((Type, string) key, Type type)
        {
            if (Fields.GetValueOrDefault(key)?.Role != WorkspaceFieldRole.Derived) next.Enqueue(type);
        }
        while (next.TryDequeue(out Type? type))
        {
            if (!seen.Add(type)) continue;
            if (type.IsArray) next.Enqueue(type.GetElementType()!);
            foreach (Type argument in type.GetGenericArguments()) next.Enqueue(argument);
            if (!IsRecord(type)) continue;
            foreach (PropertyInfo property in type.GetProperties(Members).Where(property => property.Name != "EqualityContract"))
            {
                found.Add((type, property.Name));
                Into((type, property.Name), property.PropertyType);
            }
            foreach (FieldInfo field in type.GetFields(Members).Where(field => !field.Name.StartsWith('<')))
            {
                found.Add((type, field.Name));
                Into((type, field.Name), field.FieldType);
            }
        }
        return found;
    }

    // 2 and 3. Each field changed by itself.

    /// <summary>One change of one field: where, what the table says of it, and the model with it.</summary>
    /// <param name="IsPartial">A value, or an entry of a list, was taken away, and whatever that had with it.</param>
    private sealed record Flip(string Path, WorkspaceField Field, WorkspaceFieldRole Role, Enum? Kind, WorkspaceSnapshot Model, bool IsPartial, bool IsSwap);

    [Fact]
    public void EachFieldChangedByItselfIsFoundForWhatItIs()
    {
        WorkspaceSnapshot model = Model();
        Assert.True(WorkspaceChanges.Between(model, Model()).IsNone);
        List<string> wrong = [];
        HashSet<(Type, string)> changed = [];
        int count = 0;
        foreach (Flip flip in Flips(model).Where(flip => !flip.IsSwap))
        {
            count++;
            changed.Add((flip.Field.Of, flip.Field.Name));
            if (Wrong(flip, WorkspaceChanges.Between(model, flip.Model)) is { } why) wrong.Add($"{flip.Path}: {why}");
        }
        said.WriteLine($"{count} changes of {changed.Count} fields");
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {count}\n" + string.Join("\n", wrong.Take(25)));
        Assert.Equal([], Fields.Values.Where(field => field.Role != WorkspaceFieldRole.Derived && !changed.Contains((field.Of, field.Name))).Select(field => $"{field.Of.Name}.{field.Name} was not changed"));
    }

    [Fact]
    public void AnOrderIsFoundWhereItCounts()
    {
        WorkspaceSnapshot model = Model();
        List<string> wrong = [];
        HashSet<(Type, string)> swapped = [];
        foreach (Flip flip in Flips(model).Where(flip => flip.IsSwap))
        {
            swapped.Add((flip.Field.Of, flip.Field.Name));
            WorkspaceChanges changes = WorkspaceChanges.Between(model, flip.Model);
            if (changes.IsNone != flip.Field.IsUnordered || changes.IsWhole) wrong.Add($"{flip.Path}: {changes}");
        }
        Assert.Equal([], wrong);
        Assert.Equal([], Fields.Values.Where(field => field.Role != WorkspaceFieldRole.Derived && !swapped.Contains((field.Of, field.Name))
            && field.Of.GetProperty(field.Name, Members)!.PropertyType is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)).Select(field => $"{field.Of.Name}.{field.Name} was not swapped"));

        WorkspaceChanges moved = WorkspaceChanges.Between(model, model with { Modules = [model.Modules[1], model.Modules[0]] });
        Assert.Equal([model.Modules[1].Key, model.Modules[0].Key], moved.Modules.Reordered);
        Assert.Equal((0, 0, 0), (moved.Modules.Added.Count, moved.Modules.Removed.Count, moved.Modules.Changed.Count));
        Assert.True(moved.SourceSets.IsNone);
        // One that is added before the others moves none of them.
        WorkspaceChanges added = WorkspaceChanges.Between(model with { Modules = [model.Modules[1]] }, model);
        Assert.Equal([model.Modules[0].Key], added.Modules.Added);
        Assert.Empty(added.Modules.Reordered);
        Assert.Equal(model.Modules[0].SourceSets.Select(set => set.Key), added.SourceSets.Added);
        Assert.Equal(model.Modules[0].Platforms!.Compilations.Select(one => one.Key), added.PlatformCompilations.Added);
    }

    private static string? Wrong(Flip flip, WorkspaceChanges changes)
    {
        if (flip.Role == WorkspaceFieldRole.Stamp) return changes.IsNone ? null : $"a stamp, but {changes}";
        if (changes.IsNone) return "not found";
        // The first build's owner says whose the model is.
        if (changes.IsWhole) return flip.Path.StartsWith("Builds[0].Key.Owner", StringComparison.Ordinal) ? null : "another owner's";
        WorkspaceChangeKinds kinds = Kinds(changes);
        bool isPlaced = changes.Modules.Added.Count + changes.SourceSets.Added.Count + changes.Compilations.Added.Count + changes.Platforms.Added.Count + changes.PlatformSourceSets.Added.Count
            + changes.PlatformCompilations.Added.Count + changes.Modules.Removed.Count + changes.SourceSets.Removed.Count + changes.Compilations.Removed.Count + changes.Platforms.Removed.Count
            + changes.PlatformSourceSets.Removed.Count + changes.PlatformCompilations.Removed.Count > 0;
        if (flip.Path.IndexOf('.') < 0 && !flip.Path.StartsWith("Modules", StringComparison.Ordinal) || flip.Kind is WorkspaceOwnerChanges)
        {
            WorkspaceOwnerChanges owner = flip.Role switch
            {
                WorkspaceFieldRole.Label => WorkspaceOwnerChanges.Labels,
                WorkspaceFieldRole.Health => WorkspaceOwnerChanges.Health,
                _ => (WorkspaceOwnerChanges)flip.Kind!,
            };
            return changes.Owner == owner && kinds == WorkspaceChangeKinds.None && !isPlaced ? null : $"{owner} expected, but {changes}";
        }
        if (changes.Owner != WorkspaceOwnerChanges.None) return $"of the owner: {changes.Owner}";
        if (flip.Role is WorkspaceFieldRole.Label or WorkspaceFieldRole.Health)
        {
            WorkspaceChangeKinds only = flip.Role == WorkspaceFieldRole.Label ? WorkspaceChangeKinds.Labels : WorkspaceChangeKinds.Health;
            return kinds == only && !isPlaced ? null : $"{only} alone expected, but {kinds} and {changes}";
        }
        if (flip.Kind is not WorkspaceChangeKinds expected) return isPlaced ? null : $"another part expected, but {kinds}";
        // What is taken away takes its health and labels along, and a set whose compilation is no longer its own is compiled otherwise.
        bool isMore = flip.IsPartial || flip.Path.Contains("].Sets", StringComparison.Ordinal);
        return kinds.HasFlag(expected) && !isPlaced && (isMore || kinds == expected) ? null : $"{expected} expected, but {kinds} and {changes}";
    }

    private static WorkspaceChangeKinds Kinds(WorkspaceChanges changes) => changes.Modules.Changed.Select(one => one.Kinds).Concat(changes.SourceSets.Changed.Select(one => one.Kinds))
        .Concat(changes.Compilations.Changed.Select(one => one.Kinds)).Concat(changes.Platforms.Changed.Select(one => one.Kinds)).Concat(changes.PlatformSourceSets.Changed.Select(one => one.Kinds))
        .Concat(changes.PlatformCompilations.Changed.Select(one => one.Kinds)).Aggregate(WorkspaceChangeKinds.None, (all, one) => all | one);

    private static IEnumerable<Flip> Flips(WorkspaceSnapshot model) => Flips(model, "", null, null, value => (WorkspaceSnapshot)value);

    private static IEnumerable<Flip> Flips(object record, string path, WorkspaceFieldRole? within, Enum? kindWithin, Func<object, WorkspaceSnapshot> put)
    {
        foreach (WorkspaceField field in WorkspaceFields.All.Where(field => field.Of == record.GetType() && field.Role != WorkspaceFieldRole.Derived))
        {
            // Derived there: of the sets, and of the compilation, whose own fields are changed.
            if (record is JvmModule { SourceSets.Count: > 0 } && field.Name is "SourceRoots" or "Classpath") continue;
            if (record is JvmSourceSet { Compile: not null } && field.Name is "Compiler" or "Jdk" && !path.Contains("Platforms", StringComparison.Ordinal)) continue;
            PropertyInfo property = field.Of.GetProperty(field.Name, Members)!;
            if (property.GetValue(record) is not { } value) continue;
            string at = path + field.Name;
            WorkspaceFieldRole role = within is { } outer && outer != WorkspaceFieldRole.Meaning ? outer : field.Role;
            Enum? kind = field.Kind ?? kindWithin;
            WorkspaceSnapshot With(object? changed) => put(Changed(record, property, changed));
            foreach (Flip flip in Of(value, at, With)) yield return flip;
            if (new NullabilityInfoContext().Create(property).ReadState == NullabilityState.Nullable) yield return new(at + " = null", field, role, kind, With(null), IsPartial: true, IsSwap: false);

            IEnumerable<Flip> Of(object one, string where, Func<object?, WorkspaceSnapshot> with)
            {
                if (Another(one) is { } scalar)
                {
                    yield return new(where, field, role, kind, with(scalar), IsPartial: false, IsSwap: false);
                }
                else if (one is IReadOnlyDictionary<string, string> map)
                {
                    (string key, string had) = map.First();
                    yield return new(where + "{}", field, role, kind, with(new Dictionary<string, string>(map) { [key] = had + "~" }), IsPartial: false, IsSwap: false);
                    yield return new(where + "{-}", field, role, kind, with(map.Skip(1).ToDictionary()), IsPartial: true, IsSwap: false);
                }
                else if (one is IReadOnlySet<JvmModuleKey> set)
                {
                    yield return new(where + "{-}", field, role, kind, with(set.Skip(1).ToHashSet()), IsPartial: true, IsSwap: false);
                }
                else if (one is IEnumerable list)
                {
                    object?[] items = [.. list.Cast<object?>()];
                    if (items.Length == 0) yield break;
                    Type of = one.GetType().IsArray ? one.GetType().GetElementType()! : one.GetType().GetGenericArguments()[0];
                    Array Listed(IEnumerable<object?> all)
                    {
                        object?[] taken = [.. all];
                        Array made = Array.CreateInstance(of, taken.Length);
                        taken.CopyTo(made, 0);
                        return made;
                    }
                    for (int index = 0; index < items.Length; index++)
                    {
                        int place = index;
                        if (items[place] is not { } item) continue;
                        foreach (Flip flip in Of(item, $"{where}[{place}]", changed => with(Listed(items.Select((had, i) => i == place ? changed : had))))) yield return flip;
                    }
                    yield return new(where + "[-]", field, role, kind, with(Listed(items.SkipLast(1))), IsPartial: true, IsSwap: false);
                    yield return new(where + "[^]", field, role, kind, with(Listed([items[1], items[0], .. items.Skip(2)])), IsPartial: false, IsSwap: true);
                }
                else
                {
                    Assert.True(IsRecord(one.GetType()), $"{where} is a {one.GetType()}");
                    // That a field was changed is said by what is in it, too.
                    int inner = 0;
                    foreach (Flip flip in Flips(one, where + ".", role, kind, changed => with(changed)))
                    {
                        if (inner++ == 0) yield return flip with { Field = field, Role = flip.Role, IsSwap = false, IsPartial = flip.IsPartial || flip.IsSwap };
                        yield return flip;
                    }
                }
            }
        }
    }

    /// <summary>Another value of the same type; null for what is no plain value.</summary>
    private static object? Another(object value) => value switch
    {
        string text => text + "~",
        bool flag => !flag,
        int number => number + 1,
        long number => number + 1,
        Enum word => Enum.GetValues(word.GetType()).Cast<object>().First(other => !other.Equals(word)),
        _ => null,
    };

    private static object Changed(object record, PropertyInfo property, object? value)
    {
        object copy = record.GetType().GetMethod("<Clone>$")!.Invoke(record, null)!;
        Set(copy, property, value);
        return copy;
    }

    private static void Set(object record, PropertyInfo property, object? value)
    {
        if (property.GetSetMethod(nonPublic: true) is { } set) set.Invoke(record, [value]);
        else record.GetType().GetField($"<{property.Name}>k__BackingField", Members)!.SetValue(record, value);
    }

    /// <summary>A model with something in every field, all of it other than any other, and the same each time: a module that has sets, a compilation and platforms, and one that has no sets.</summary>
    private static WorkspaceSnapshot Model()
    {
        int next = 0;
        object Filled(Type type)
        {
            next++;
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type == typeof(string)) return $"value{next}";
            if (type == typeof(int)) return next;
            if (type == typeof(long)) return (long)next;
            if (type == typeof(bool)) return true;
            if (type.IsEnum) return Enum.GetValues(type).GetValue(1)!;
            if (type == typeof(IReadOnlyDictionary<string, string>)) return new Dictionary<string, string> { [$"key{next}"] = "a", [$"other{next}"] = "b" };
            if (type == typeof(IReadOnlySet<JvmModuleKey>)) return new HashSet<JvmModuleKey> { One<JvmModuleKey>(), One<JvmModuleKey>() };
            if (type.IsArray || type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            {
                Type of = type.IsArray ? type.GetElementType()! : type.GetGenericArguments()[0];
                // An array is one of origins, which has a place for each setting.
                Array list = Array.CreateInstance(of, type.IsArray ? 21 : 2);
                for (int at = 0; at < 2; at++) list.SetValue(Filled(of), at);
                return list;
            }
            Assert.True(IsRecord(type), type.ToString());
            object record = RuntimeHelpers.GetUninitializedObject(type);
            foreach (WorkspaceField field in WorkspaceFields.All.Where(field => field.Of == type && field.Role != WorkspaceFieldRole.Derived))
            {
                PropertyInfo property = type.GetProperty(field.Name, Members)!;
                Set(record, property, Filled(property.PropertyType));
            }
            return record;
        }
        T One<T>() => (T)Filled(typeof(T));

        JvmModuleKey key = new(Build, ":full");
        JvmSourceSetKey main = new(key, "main"), extra = new(key, "extra");
        JvmCompilation java = One<JvmCompilation>() with { Key = new(key, "compileJava"), Language = "java", Sets = [main, extra] };
        JvmCompilation kotlin = One<JvmCompilation>() with { Key = new(key, "compileKotlin"), Language = "kotlin", Sets = [extra, main] };
        JvmModule full = One<JvmModule>() with
        {
            Key = key,
            SourceSets = [One<JvmSourceSet>() with { Key = main, Compile = java.Key }, One<JvmSourceSet>() with { Key = extra, Compile = null }],
            Compilations = [java, kotlin],
        };
        JvmModule bare = One<JvmModule>() with { Key = new(Build, ":bare"), SourceSets = [], Compilations = [] };
        return new(1, Folder, JvmBuildSystem.Gradle, "settings.gradle", One<JvmToolchain>(), [full, bare])
        {
            Builds = [new(Build, ":"), new(new(Owner, Path.Combine(Folder, "tools")), ":tools")], OutputRoot = "out", AndroidVariant = "debug", AndroidSettings = "settings",
            BuildInputs = [One<JvmBuildInput>(), One<JvmBuildInput>()], IsPartlyOld = true, Retained = One<IReadOnlySet<JvmModuleKey>>(),
        };
    }

    [Fact]
    public void AModuleThatLostItsSetsHasFailed()
    {
        WorkspaceSnapshot model = Model();
        JvmModule full = model.Modules[0];
        Assert.False(full.Failed);
        WorkspaceChanges changes = WorkspaceChanges.Between(model, model with { Modules = [full with { SourceSets = [], Compilations = [] }, model.Modules[1]] });
        Assert.Equal(WorkspaceChangeKinds.Health, changes.Modules.KindsOf(full.Key));
        Assert.Equal(full.SourceSets.Select(set => set.Key), changes.SourceSets.Removed);
    }

    // 4. Equal data.

    [Fact]
    public void TwoModelsOfEqualDataAreNoChangeAndOneWordMoreIs()
    {
        WorkspaceSnapshot before = Built(), after = Built();
        Assert.NotSame(before.Modules[1].SourceSets[0].CompileClasspath, after.Modules[1].SourceSets[0].CompileClasspath);
        Assert.NotEqual(before, after);
        WorkspaceChanges none = after.Queries.ChangesSince(before);
        Assert.True(none.IsNone, none.ToString());
        Assert.False(none.IsWhole);
        Assert.False(none.ConcernsAll);
        Assert.Empty(none.AffectedSets());

        JvmModule app = after.Module("app")!;
        WorkspaceSnapshot renamed = after with { Generation = 9, Modules = [.. after.Modules.Select(module => module == app ? module with { Name = "Application" } : module)] };
        WorkspaceChanges label = renamed.Queries.ChangesSince(before);
        Assert.False(label.IsNone);
        Assert.Equal([new WorkspaceChanged<JvmModuleKey>(app.Key, WorkspaceChangeKinds.Labels)], label.Modules.Changed);
        Assert.True(label.SourceSets.IsNone);
    }

    // 5. Dependents.

    private static JvmModuleKey ModuleKey(string name) => new(Build, ":" + name);

    private static JvmSourceSetKey MainOf(string name) => new(ModuleKey(name), "main");

    private static string Classes(string name) => Path.Combine(Folder, name, "classes");

    private static JvmClasspathEntry Of(string name) => new(Classes(name), null, name + ":main") { Target = MainOf(name) };

    private static readonly JvmToolchain Java = new("jdk", 25, null);

    private static JvmModule Module(string name, JvmClasspathEntry[]? compile = null, JvmClasspathEntry[]? runtime = null, JvmCompilerSettings? options = null)
    {
        JvmCompilation own = new(new(ModuleKey(name), "compileJava"), "java", "jvm", false, [MainOf(name)]) { Options = options ?? new() { Release = 21, Arguments = ["-g"] } };
        return new(name, name, Path.Combine(Folder, name), [], new([], [], []), Java, Java, Java, ["build"], [])
        {
            Key = ModuleKey(name), Compilations = [own],
            SourceSets = [new(name + ":main", "main", false, [new(Path.Combine(Folder, name, "src"), JvmSourceKind.MainJava)], [Classes(name)], compile ?? [], runtime ?? []) { Key = MainOf(name), Compile = own.Key }],
        };
    }

    private static WorkspaceSnapshot Snapshot(params JvmModule[] modules) => new(1, Folder, JvmBuildSystem.Gradle, "settings.gradle", Java, modules) { Builds = [new(Build, ":")] };

    /// <summary>app runs with lib, which is compiled with base; other has nothing of them.</summary>
    private static WorkspaceSnapshot Built() => Snapshot(Module("base"), Module("lib", compile: [Of("base")]), Module("app", runtime: [Of("lib")]), Module("other"));

    private static WorkspaceSnapshot WithSet(WorkspaceSnapshot model, string name, Func<JvmSourceSet, JvmSourceSet> change) =>
        model with { Modules = [.. model.Modules.Select(module => module.Id == name ? module with { SourceSets = [change(module.SourceSets[0])] } : module)] };

    private static string[] Names(IEnumerable<JvmSourceSetKey> sets) => [.. sets.Select(set => set.Module.Path[1..]).Order(StringComparer.Ordinal)];

    [Fact]
    public void WhatUsesAChangedSetIsWhatTheChangeReaches()
    {
        WorkspaceSnapshot before = Built();
        void Reaches(WorkspaceSnapshot after, string set, WorkspaceChangeKinds kinds, string[] dependents, string[] affected)
        {
            WorkspaceChanges changes = WorkspaceChanges.Between(before, after);
            Assert.Equal(kinds, changes.SourceSets.KindsOf(MainOf(set)));
            Assert.Equal(dependents, Names(changes.DependentsOf(MainOf(set))));
            Assert.Equal(affected, Names(changes.AffectedSets()));
        }
        JvmSourceRoot more = new(Path.Combine(Folder, "more"), JvmSourceKind.MainJava);
        Reaches(WithSet(before, "base", set => set with { Roots = [.. set.Roots, more] }), "base", WorkspaceChangeKinds.Roots, ["lib"], ["base", "lib"]);
        Reaches(WithSet(before, "lib", set => set with { Roots = [.. set.Roots, more] }), "lib", WorkspaceChangeKinds.Roots, [], ["lib"]);
        Reaches(WithSet(before, "base", set => set with { Outputs = [.. set.Outputs, more.Path] }), "base", WorkspaceChangeKinds.Outputs, ["app", "lib"], ["app", "base", "lib"]);
        Reaches(WithSet(before, "base", set => set with { CompileClasspath = [new("a.jar", "a:a:1", null)] }), "base", WorkspaceChangeKinds.CompileDependencies, [], ["base"]);
        Reaches(WithSet(before, "base", set => set with { RuntimeClasspath = [new("a.jar", "a:a:1", null)] }), "base", WorkspaceChangeKinds.RuntimeDependencies, [], ["base"]);
        Reaches(WithSet(before, "base", set => set with { Unresolved = [new("compile", null, "why")] }), "base", WorkspaceChangeKinds.Health, [], ["base"]);
        Reaches(WithSet(before, "base", set => set with { Id = "called:main" }), "base", WorkspaceChangeKinds.Labels, [], ["base"]);
        // How it is compiled is its compilation's change, and that one's users have its classes and none of its settings.
        WorkspaceSnapshot compiled = Snapshot([Module("base", options: new() { Release = 25, Arguments = ["-g"] }), .. before.Modules.Skip(1)]);
        Reaches(compiled, "base", WorkspaceChangeKinds.None, [], ["base"]);
        Assert.Equal([new WorkspaceChanged<JvmCompilationKey>(new(ModuleKey("base"), "compileJava"), WorkspaceChangeKinds.Settings)], WorkspaceChanges.Between(before, compiled).Compilations.Changed);

        // Gone, and those that had it no longer say so: the older revision does.
        WorkspaceSnapshot without = Snapshot(Module("lib"), Module("app", runtime: [Of("lib")]), Module("other"));
        Reaches(without, "base", WorkspaceChangeKinds.All, ["app", "lib"], ["app", "base", "lib"]);
        Assert.Equal([ModuleKey("base")], WorkspaceChanges.Between(before, without).Modules.Removed);
        WorkspaceChanges added = WorkspaceChanges.Between(without, before);
        Assert.Equal([MainOf("base")], added.SourceSets.Added);
        Assert.Equal(["app", "lib"], Names(added.DependentsOf(MainOf("base"))));
        Assert.Empty(added.DependentsOf(MainOf("other")));
    }

    [Fact]
    public void ACycleEndsAndWhatIsOfTheOwnerConcernsAll()
    {
        WorkspaceSnapshot cycle = Snapshot(Module("base", runtime: [Of("app")]), Module("lib", compile: [Of("base")]), Module("app", runtime: [Of("lib")]), Module("other"));
        WorkspaceChanges changes = WorkspaceChanges.Between(cycle, WithSet(cycle, "base", set => set with { Outputs = ["elsewhere"] }));
        Assert.Equal(["app", "lib"], Names(changes.DependentsOf(MainOf("base"))));

        WorkspaceChanges owner = WorkspaceChanges.Between(cycle, cycle with { AndroidVariant = "release" });
        Assert.True(owner.ConcernsAll);
        Assert.False(owner.IsWhole);
        Assert.Equal(["app", "base", "lib", "other"], Names(owner.AffectedSets()));
        // Another file to watch, or one that is an earlier import's, is no other model.
        WorkspaceChanges watched = WorkspaceChanges.Between(cycle, cycle with { BuildInputs = [new("gradle.properties", 1, 1)], IsPartlyOld = true });
        Assert.Equal(WorkspaceOwnerChanges.Inputs | WorkspaceOwnerChanges.Health, watched.Owner);
        Assert.Empty(watched.AffectedSets());
    }

    [Fact]
    public void KotlinSetsAreReachedByWhatTheyRefineAndSee()
    {
        JvmModuleKey shared = ModuleKey("shared"), phone = ModuleKey("phone");
        JvmSourceSetKey common = new(shared, "commonMain"), middle = new(shared, "webMain"), leaf = new(shared, "jsMain"), test = new(shared, "commonTest"), user = new(phone, "phoneMain"), by = new(phone, "byModule");
        JvmSourceSet Set(JvmSourceSetKey key, JvmKotlinSet? kotlin = null, params JvmClasspathEntry[] compile) =>
            new(key.Name, key.Name, false, [new(Path.Combine(Folder, key.Name), JvmSourceKind.MainKotlin)], [Path.Combine(Folder, key.Name, "out")], compile, []) { Key = key, Kotlin = kotlin ?? new() };
        JvmCompilation js = new(new(shared, "compileKotlinJs", "js"), "kotlin", "js", false, [common]) { Kotlin = new() { LanguageVersion = "2.3" } };
        JvmModule Of(string name, JvmPlatforms platforms) => Module(name) with { Platforms = platforms };
        WorkspaceSnapshot Of2(Func<JvmSourceSet, JvmSourceSet> change, JvmCompilation compilation) => Snapshot(
            Of("shared", new([new("js", "js")], [change(Set(common)), Set(middle, new() { DependsOn = [common] }), Set(leaf, new() { DependsOn = [middle] }), Set(test, new() { Friends = [new(common, null)] })], [compilation])),
            Of("phone", new([], [Set(user, null, new JvmClasspathEntry("js.klib", null, null) { MadeBy = js.Key }), Set(by)], [])));
        WorkspaceSnapshot before = Of2(set => set, js);
        string[] Reached(WorkspaceSnapshot after) => [.. WorkspaceChanges.Between(before, after).DependentsOf(common).Select(set => set.Name).Order(StringComparer.Ordinal)];

        WorkspaceSnapshot settings = Of2(set => set, js with { Kotlin = new() { LanguageVersion = "2.4" } });
        Assert.Equal(["commonTest", "jsMain", "webMain"], Reached(settings));
        Assert.True(WorkspaceChanges.Between(before, settings) is { Compilations.IsNone: true, SourceSets.IsNone: true, PlatformSourceSets.IsNone: true, PlatformCompilations.IsNone: false });
        Assert.Equal(["commonTest", "jsMain", "phoneMain", "webMain"], Reached(Of2(set => set with { Roots = [] }, js)));
        Assert.Equal(["commonTest", "jsMain", "phoneMain", "webMain"], Reached(Of2(set => set with { Outputs = [] }, js)));
        Assert.Empty(Reached(Of2(set => set with { Unresolved = [new("compile", null, "why")] }, js)));
    }

    [Fact]
    public void OnlyWhatIsAskedOfDependentsMakesAnIndex()
    {
        WorkspaceSnapshot before = Built(), after = WithSet(Built(), "base", set => set with { Outputs = ["elsewhere"] });
        StrongBox<int> made = new();
        WorkspaceQueries.Counting.Value = made;
        try
        {
            WorkspaceChanges changes = WorkspaceChanges.Between(before, after);
            Assert.False(changes.IsNone);
            _ = changes.ToString();
            Assert.Equal(0, made.Value);
            Assert.Equal(["app", "lib"], Names(changes.DependentsOf(MainOf("base"))));
            Assert.Equal(2, made.Value);
        }
        finally
        {
            WorkspaceQueries.Counting.Value = null;
        }
    }

    // 6. Secrets.

    [Fact]
    public void NoValueOfAnOptionIsSaid()
    {
        WorkspaceSnapshot Said(string secret)
        {
            JvmModule module = Module("base", options: new() { Arguments = ["-Akey=" + secret], ProcessorOptions = new Dictionary<string, string> { ["key"] = secret } }) with { Problem = "refused " + secret };
            return Snapshot(module with
            {
                Compilations = [.. module.Compilations, new(new(module.Key, "compileKotlin"), "kotlin", "jvm", false, [MainOf("base")]) { Kotlin = new() { PluginOptions = [new("plugin", "key", secret)] } }],
            });
        }
        WorkspaceChanges changes = WorkspaceChanges.Between(Said("hunter2-old"), Said("hunter2-new"));
        Assert.Equal([WorkspaceChangeKinds.Settings, WorkspaceChangeKinds.Settings], changes.Compilations.Changed.Select(one => one.Kinds));
        Assert.Equal(WorkspaceChangeKinds.Health, changes.Modules.KindsOf(ModuleKey("base")));
        string json = JsonSerializer.Serialize(changes);
        Assert.Contains("compileKotlin", json, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", json, StringComparison.Ordinal);
        Assert.Contains("Compilations = +0 -0 ~2 ^0", changes.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", changes + string.Concat(changes.Compilations.Changed) + string.Concat(changes.Modules.Changed), StringComparison.Ordinal);
    }

    // 7. Where nothing can be said.

    [Fact]
    public void WithNothingToCompareEverythingChanged()
    {
        WorkspaceSnapshot model = Built();
        static void IsWhole(WorkspaceChanges changes)
        {
            Assert.True(changes.IsWhole);
            Assert.True(changes.ConcernsAll);
            Assert.False(changes.IsNone);
            Assert.Equal(WorkspaceOwnerChanges.All, changes.Owner);
        }
        WorkspaceChanges first = WorkspaceChanges.Between(null, model);
        IsWhole(first);
        Assert.Equal(model.Modules.Select(module => module.Key), first.Modules.Added);
        Assert.Equal(["app", "base", "lib", "other"], Names(first.AffectedSets()));
        Assert.Equal(["app", "lib", "other"], Names(first.DependentsOf(MainOf("base"))));

        JvmOwnerKey elsewhere = Owner with { Root = Path.GetFullPath("elsewhere") };
        IsWhole(WorkspaceChanges.Between(model, model with { Builds = [new(new(elsewhere, elsewhere.Root), ":")] }));
        IsWhole(WorkspaceChanges.Between(model with { Builds = [], Modules = [] }, model with { Root = elsewhere.Root, Builds = [], Modules = [] }));
        Assert.True(WorkspaceChanges.Between(model with { Builds = [], Modules = [] }, model with { Builds = [], Modules = [] }).IsNone);

        WorkspaceSnapshot twice = Snapshot([.. model.Modules, Module("base")]);
        IsWhole(WorkspaceChanges.Between(model, twice));
        IsWhole(WorkspaceChanges.Between(twice, model));
        IsWhole(WorkspaceChanges.Between(twice, twice));
        Assert.All(WorkspaceChanges.Between(twice, twice).SourceSets.Changed, one => Assert.Equal(WorkspaceChangeKinds.All, one.Kinds));
        JvmModule one = Module("base");
        IsWhole(WorkspaceChanges.Between(model, Snapshot(one with { SourceSets = [one.SourceSets[0], one.SourceSets[0] with { Id = "again" }] })));
        JvmPlatforms platforms = new([], [], [one.Compilations[0], one.Compilations[0]]);
        IsWhole(WorkspaceChanges.Between(model, Snapshot(one with { Platforms = platforms })));
        // One key in Java's view and in the platforms' is one set seen twice.
        Assert.False(WorkspaceChanges.Between(model, Snapshot(one with { Platforms = new([], one.SourceSets, one.Compilations) })).IsWhole);
    }

    [Fact]
    public void AModelOfHundredsOfModulesIsComparedInMilliseconds()
    {
        string[] jars = [.. Enumerable.Range(0, 200).Select(at => Path.Combine(Folder, "libraries", $"library-{at}", "1.0", $"library-{at}-1.0.jar"))];
        string[] coordinates = [.. Enumerable.Range(0, 200).Select(at => $"group:library-{at}:1.0")];
        WorkspaceSnapshot Large(string last) => Snapshot([.. Enumerable.Range(0, 500).Select(at => Module($"module{at}",
            [.. jars.Select((jar, entry) => new JvmClasspathEntry(jar, coordinates[entry], null))],
            [.. jars.Select((jar, entry) => new JvmClasspathEntry(jar, at == 499 && entry == 199 ? last : coordinates[entry], null))]))]);
        WorkspaceSnapshot before = Large(coordinates[199]);
        List<double> took = [];
        for (int run = 0; run < 7; run++)
        {
            WorkspaceSnapshot equal = Large(coordinates[199]);
            long start = Stopwatch.GetTimestamp();
            WorkspaceChanges changes = WorkspaceChanges.Between(before, equal);
            took.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            Assert.True(changes.IsNone);
        }
        said.WriteLine($"500 modules, 200 + 200 entries each: first {took[0]:0.0} ms, middle {took.Order().ElementAt(3):0.0} ms, longest {took.Max():0.0} ms");
        Assert.Equal([new WorkspaceChanged<JvmSourceSetKey>(MainOf("module499"), WorkspaceChangeKinds.RuntimeDependencies)], WorkspaceChanges.Between(before, Large("group:library-199:2.0")).SourceSets.Changed);
    }
}
