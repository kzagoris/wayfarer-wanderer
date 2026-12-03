using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App;

internal sealed record GradleRunConfiguration(Guid Id, string Name, string Task, string[] Arguments);

/// <summary>Named Gradle launches and the toolbar selection in this workspace's local state.</summary>
internal sealed class GradleRunConfigurations
{
    internal sealed record Contents(GradleRunConfiguration[] Configurations, Guid? Selected);

    private readonly string? file;
    private Contents current;

    public GradleRunConfigurations(string? file)
    {
        this.file = file;
        current = ReadFile();
    }

    public Contents Read() => current;

    public Contents Reload() => file is null ? current : current = ReadFile();

    private Contents ReadFile()
    {
        if (file is null)
        {
            return new([], null);
        }
        try
        {
            using FileStream stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<Contents>(stream, StateFile.Options) is { Configurations: not null } read
                ? read : new([], null);
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or JsonException)
        {
            return new([], null);
        }
    }

    public void Save(GradleRunConfiguration configuration) => Change(current =>
        new([.. current.Configurations.Where(item => item.Id != configuration.Id), configuration], configuration.Id));

    public void Select(Guid? id) => Change(current => current with { Selected = id });

    public void Remove(Guid id) => Change(current =>
        new([.. current.Configurations.Where(item => item.Id != id)], current.Selected == id ? null : current.Selected));

    private void Change(Func<Contents, Contents> change)
    {
        if (file is null)
        {
            current = change(current);
            return;
        }
        lock (StateFile.Lock(file))
        {
            using FileStream held = StateFile.Hold(file, StateFile.HeldFor);
            Contents updated = change(ReadFile());
            AtomicFile.Write(file, JsonSerializer.SerializeToUtf8Bytes(updated, StateFile.Options));
            current = updated;
        }
    }
}
