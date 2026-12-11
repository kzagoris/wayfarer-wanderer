// After Passenger 72f86ac4 Settings/TemplateChange.cs (MIT, notices/Passenger/LICENSE): what a person changed
// of a live template, kept in the settings under its key: of a built-in one only the parts that differ, of one
// they added every part. A part left out is the built-in one's, so what a later Wayfarer changes in it arrives,
// and a built-in template it adds is there at once.
using System.Text.Json.Serialization;
using WayfarerWanderer.App.Shell.Editors;

namespace WayfarerWanderer.App.Shell.Settings;

/// <summary>What a person changed of a live template, kept in the settings under its key.</summary>
public sealed record TemplateChange
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Abbreviation { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; init; }

    /// <summary>Where its shortcut may be typed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TemplateScope? Context { get; init; }

    /// <summary>Where Surround With offers it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SurroundScope? Surround { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TemplateVariable[]? Variables { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Enabled { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Live { get; init; }

    /// <summary>Its digit in Surround With's list; empty for none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Mnemonic { get; init; }

    /// <summary>The language it is for: "java", "kotlin", or empty for both.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Language { get; init; }

    /// <summary>The templates in force: the built-in ones with the person's changes, then those they added, in
    /// the order they were added. One added without a shortcut or a text, as a hand edit may leave it, is passed
    /// over.</summary>
    public static IReadOnlyList<LiveTemplate> Applied(IReadOnlyDictionary<string, TemplateChange>? changes)
    {
        changes ??= new Dictionary<string, TemplateChange>();
        List<LiveTemplate> templates = [.. LiveTemplates.BuiltIn.Select(t =>
            changes.TryGetValue(t.Key, out TemplateChange? change) && change is not null ? change.Over(t) : t)];
        foreach ((string key, TemplateChange change) in changes)
        {
            if (change is { Abbreviation.Length: > 0, Text: not null }
                && templates.All(t => t.Key != key))
            {
                templates.Add(change.Over(new LiveTemplate(change.Abbreviation, change.Description ?? string.Empty,
                    change.Context ?? TemplateScope.Statement, change.Text, change.Variables ?? [])
                {
                    Key = key,
                    Language = change.Language ?? string.Empty,
                }));
            }
        }
        return templates;
    }

    /// <summary>What to keep for templates as the person left them: for each built-in one that differs, its
    /// differences; for each of their own, the whole of it.</summary>
    public static Dictionary<string, TemplateChange> Of(IEnumerable<LiveTemplate> templates)
    {
        Dictionary<string, TemplateChange> changes = [];
        foreach (LiveTemplate template in templates)
        {
            LiveTemplate? shipped = template.BuiltIn ? LiveTemplates.BuiltIn.FirstOrDefault(t => t.Key == template.Key) : null;
            if (shipped is null || !shipped.SameAs(template))
            {
                changes[template.Key] = Between(shipped, template);
            }
        }
        return changes;
    }

    /// <summary>The parts of a template that differ from the built-in one, all of them for one of the person's
    /// own.</summary>
    private static TemplateChange Between(LiveTemplate? shipped, LiveTemplate now) => new()
    {
        Abbreviation = shipped?.Abbreviation == now.Abbreviation && shipped is not null ? null : now.Abbreviation,
        Description = shipped?.Description == now.Description && shipped is not null ? null : now.Description,
        Text = shipped?.Text == now.Text && shipped is not null ? null : now.Text,
        Context = shipped?.Scope == now.Scope && shipped is not null ? null : now.Scope,
        Surround = shipped?.Surround == now.Surround && shipped is not null ? null : now.Surround,
        Variables = shipped is not null && shipped.Variables.SequenceEqual(now.Variables) ? null : [.. now.Variables],
        Enabled = shipped?.Enabled == now.Enabled && shipped is not null ? null : now.Enabled,
        Live = shipped?.Live == now.Live && shipped is not null ? null : now.Live,
        Mnemonic = shipped is null ? now.Mnemonic?.ToString() ?? string.Empty
            : shipped.Mnemonic == now.Mnemonic ? null : now.Mnemonic?.ToString() ?? string.Empty,
        Language = shipped?.Language == now.Language && shipped is not null ? null : now.Language,
    };

    /// <summary>A template with this change's parts in place of its own.</summary>
    private LiveTemplate Over(LiveTemplate template) => template with
    {
        Abbreviation = Abbreviation ?? template.Abbreviation,
        Description = Description ?? template.Description,
        Text = Text ?? template.Text,
        Scope = Context ?? template.Scope,
        Surround = Surround ?? template.Surround,
        Variables = Variables ?? template.Variables,
        Enabled = Enabled ?? template.Enabled,
        Live = Live ?? template.Live,
        Mnemonic = Mnemonic is null ? template.Mnemonic : Mnemonic is [char digit] && char.IsAsciiDigit(digit) ? digit : null,
        Language = Language ?? template.Language,
    };

    /// <summary>The change with what this build cannot use left out: a context it does not know, a variable
    /// without a name.</summary>
    public TemplateChange Clamped() => this with
    {
        Context = Context is { } context && Enum.IsDefined(context) ? context : null,
        Surround = Surround is { } surround && Enum.IsDefined(surround) ? surround : null,
        Variables = Variables?.Where(v => v is { Name.Length: > 0 })
            .Select(v => v with { Macro = v.Macro ?? string.Empty, Parameter = v.Parameter ?? string.Empty }).ToArray(),
        Language = Language is "java" or "kotlin" or "" ? Language : null,
    };
}
