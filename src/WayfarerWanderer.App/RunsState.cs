using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App;

/// <summary>A run configuration of a shell's script, a file or commands typed in place (after Passenger's shell command configurations).</summary>
internal sealed record ShellRunConfiguration
{
    /// <summary>The name its entry has in the file, which holds it once more in no field.</summary>
    [JsonIgnore]
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = string.Empty;

    /// <summary>Whether it runs <see cref="Commands"/> rather than <see cref="ScriptFile"/>.</summary>
    public bool TypedInPlace { get; init; }

    /// <summary>The script file, from the open folder where it is inside it.</summary>
    public string ScriptFile { get; init; } = string.Empty;

    /// <summary>The commands typed in place, a line each.</summary>
    public string Commands { get; init; } = string.Empty;

    /// <summary>What the script is given, as one line (<see cref="Shell.Terminal.CommandLine"/>).</summary>
    public string Arguments { get; init; } = string.Empty;

    /// <summary>Where it runs, from the open folder; empty for that folder.</summary>
    public string WorkingDirectory { get; init; } = string.Empty;

    /// <summary>The shell that runs it, with arguments of its own; empty for what the script says, else the system's.</summary>
    public string Shell { get; init; } = string.Empty;

    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>What a later Wayfarer keeps with it, written back as it was read.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; init; }

    /// <summary>Whether it names nothing to run.</summary>
    [JsonIgnore]
    public bool RunsNothing => string.IsNullOrWhiteSpace(TypedInPlace ? Commands : ScriptFile);

    /// <summary>What it runs, on one line: its script's path or the first command.</summary>
    [JsonIgnore]
    public string Summary => TypedInPlace ? Commands.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0 && !line.StartsWith('#')) ?? Commands.Trim() : ScriptFile;

    public ShellRunConfiguration Clamped() => this with
    {
        Name = Name ?? string.Empty, ScriptFile = ScriptFile ?? string.Empty, Commands = Commands ?? string.Empty, Arguments = Arguments ?? string.Empty,
        WorkingDirectory = WorkingDirectory ?? string.Empty, Shell = Shell?.Trim() ?? string.Empty, Environment = Environment ?? new Dictionary<string, string>(StringComparer.Ordinal),
    };
}

/// <summary>A configuration as another names it to run before or after it: a kept one by its id, which a new name leaves as it is, or a main class.</summary>
internal sealed record RunStepRef
{
    /// <summary>The id of a Gradle or shell configuration; null for a main class.</summary>
    public Guid? Id { get; init; }

    /// <summary>What it was called as it was chosen, to say which is gone.</summary>
    public string Name { get; init; } = string.Empty;

    public string? Module { get; init; }

    public string? MainClass { get; init; }

    /// <summary>The folder of the build the main class is of, from the opened one; null for that folder's own.</summary>
    public string? Build { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; init; }

    /// <summary>What a configuration's steps are kept under, and what tells it from every other.</summary>
    [JsonIgnore]
    public string Key => Id is { } id ? id.ToString("D") : MainKey(Build, Module, MainClass);

    public static string MainKey(string? build, string? module, string? mainClass) => $"main {build ?? "."}|{module}|{mainClass}";
}

/// <summary>What one configuration runs before its program starts and after it has ended, in that order.</summary>
internal sealed record RunStepsKept
{
    public IReadOnlyList<RunStepRef> Before { get; init; } = [];

    public IReadOnlyList<RunStepRef> After { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; init; }

    [JsonIgnore]
    public bool IsEmpty => Before.Count == 0 && After.Count == 0;

    public RunStepsKept Clamped() => this with { Before = Read(Before), After = Read(After) };

    private static IReadOnlyList<RunStepRef> Read(IReadOnlyList<RunStepRef>? steps) => [.. (steps ?? []).OfType<RunStepRef>().Select(step => step with { Name = step.Name ?? string.Empty })];
}

/// <summary>A folder's shell command configurations, and what each of its configurations of any kind runs before and after itself. The person's own, in
/// the state's folder of the opened one and never in the project, so nothing a project brings with it adds a command to what Run starts. A file of its own
/// beside the Gradle runs', which an older Wayfarer reads as it did; which configuration is chosen is said there.</summary>
internal sealed record RunsState : IStateDocument<RunsState>
{
    public const string FileName = "run-configurations.json";

    /// <summary>The shell command configurations by their ids.</summary>
    public IReadOnlyDictionary<string, ShellRunConfiguration> Shell { get; init; } = new Dictionary<string, ShellRunConfiguration>(StringComparer.Ordinal);

    /// <summary>The steps, by the key of the configuration that runs them (<see cref="RunStepRef.Key"/>).</summary>
    public IReadOnlyDictionary<string, RunStepsKept> Steps { get; init; } = new Dictionary<string, RunStepsKept>(StringComparer.Ordinal);

    public static IReadOnlyList<Action<JsonObject>> Upgrades { get; } = [StateStore.Unversioned];

    public RunsState Clamped() => this with
    {
        Shell = (Shell ?? new Dictionary<string, ShellRunConfiguration>()).Where(one => one.Value is not null && Guid.TryParse(one.Key, out _))
            .ToDictionary(one => one.Key, one => one.Value.Clamped() with { Id = Guid.Parse(one.Key) }, StringComparer.Ordinal),
        Steps = (Steps ?? new Dictionary<string, RunStepsKept>()).Where(one => one.Value is not null).ToDictionary(one => one.Key, one => one.Value.Clamped(), StringComparer.Ordinal),
    };
}

/// <summary>The kept <see cref="RunsState"/> of an opened folder; in memory alone where it has no file.</summary>
internal sealed class KeptRuns(string? file)
{
    private readonly StateDocument<RunsState>? document = file is null ? null : new(file);
    private RunsState unkept = new();

    private RunsState Now
    {
        get => document?.Value ?? unkept;
        set
        {
            if (document is null)
            {
                unkept = value;
                return;
            }
            document.Set(value);
            // Chosen in a dialog, so seldom, and another window of the folder or the next start reads it.
            document.Flush();
        }
    }

    /// <summary>The shell command configurations by name.</summary>
    public IReadOnlyList<ShellRunConfiguration> Shells => [.. Now.Shell.Values.OrderBy(shell => shell.Name, StringComparer.CurrentCultureIgnoreCase)];

    public ShellRunConfiguration? Shell(Guid? id) => id is { } one ? Now.Shell.GetValueOrDefault(one.ToString("D")) : null;

    public RunStepsKept Steps(string key) => Now.Steps.GetValueOrDefault(key) ?? new();

    public void Save(ShellRunConfiguration shell) => Now = Now with { Shell = new Dictionary<string, ShellRunConfiguration>(Now.Shell, StringComparer.Ordinal) { [shell.Id.ToString("D")] = shell } };

    /// <summary>Takes a configuration's own steps away with it; what names it as a step says that it is gone.</summary>
    public void Remove(Guid id)
    {
        string key = id.ToString("D");
        Now = Now with
        {
            Shell = Now.Shell.Where(one => one.Key != key).ToDictionary(one => one.Key, one => one.Value, StringComparer.Ordinal),
            Steps = Now.Steps.Where(one => one.Key != key).ToDictionary(one => one.Key, one => one.Value, StringComparer.Ordinal),
        };
    }

    public void SaveSteps(string key, RunStepsKept steps)
    {
        Dictionary<string, RunStepsKept> all = new(Now.Steps, StringComparer.Ordinal);
        if (steps.IsEmpty && steps.Unknown is null) all.Remove(key);
        else all[key] = steps;
        Now = Now with { Steps = all };
    }

    /// <summary>A script file or folder of the project has another place now: what named it names it there.</summary>
    public void Moved(string from, string to, string root)
    {
        foreach (ShellRunConfiguration shell in Shells)
        {
            ShellRunConfiguration now = shell with { ScriptFile = At(shell.ScriptFile), WorkingDirectory = At(shell.WorkingDirectory) };
            if (now.ScriptFile != shell.ScriptFile || now.WorkingDirectory != shell.WorkingDirectory) Save(now);
        }

        string At(string kept)
        {
            if (string.IsNullOrWhiteSpace(kept) || kept.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return kept;
            string full = Path.GetFullPath(kept, root);
            if (!Passenger.Core.PathNames.Within(full, from)) return kept;
            string moved = Passenger.Core.PathNames.Moved(full, from, to);
            return Path.IsPathRooted(kept) ? moved : ShellCommands.Shown(moved, root);
        }
    }
}
