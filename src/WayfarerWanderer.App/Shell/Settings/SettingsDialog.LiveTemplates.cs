// After Passenger 72f86ac4 Settings/LiveTemplatesPane.cs and PostfixTemplatesPane.cs (MIT,
// notices/Passenger/LICENSE): each as a page of its own. The list down the left beside what the chosen
// template shows; every edit is kept as a change of the settings (TemplateChange's differences from the
// built-in ones), put in force by OK or Apply as every other setting here.
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell.Editors;

namespace WayfarerWanderer.App.Shell.Settings;

/// <summary>The Live Templates and Postfix Completion pages: the templates in force as Settings leaves them,
/// each turned on or off, edited, added after one's own, or restored to what shipped.</summary>
public sealed partial class SettingsDialog
{
    /// <summary>The Live Templates page, under Editor.</summary>
    public const string LiveTemplatesPage = "Live Templates";

    /// <summary>The Postfix Completion page, under Editor.</summary>
    public const string PostfixCompletionPage = "Postfix Completion";

    private void AddLiveTemplates()
    {
        AddPage(LiveTemplatesPage, () => new LiveTemplatesPane(TemplateSet.Of(Working).All, () => Working, Change),
            "abbreviation shortcut expand tab snippet surround variables macro java kotlin", nameof(AppSettings.LiveTemplates));
    }

    private void AddPostfixTemplates()
    {
        AddPage(PostfixCompletionPage, () => new PostfixTemplatesPane(() => Working, Change),
            "postfix dot expression wrap var sout if for return null java kotlin",
            nameof(AppSettings.PostfixTemplates), nameof(AppSettings.PostfixCompletion), nameof(AppSettings.PostfixInCompletion));
    }

    /// <summary>The Live Templates page: the templates down the left, what the chosen one is and writes beside
    /// it, its variables as rows (name, macro and its argument, whether Tab stops at it).</summary>
    private sealed class LiveTemplatesPane : ListPane
    {
        private static readonly string[] Scopes = ["Statement", "Member", "Type", "None"];
        private static readonly string[] Surrounds = ["None", "Statements", "Expression", "Lines", "Everywhere"];
        private static readonly string[] Languages = ["Java", "Kotlin", "Both"];

        /// <summary>The templates as the settings now have them, which the list follows.</summary>
        private readonly AvaloniaList<LiveTemplate> working;
        private readonly Func<AppSettings> settings;
        private readonly Action<Func<AppSettings, AppSettings>> change;
        private readonly ListBox list = new() { Classes = { StyleClasses.Tree } };
        private readonly TextBox abbreviation = new();
        private readonly TextBox description = new();
        private readonly TextBox text = new() { AcceptsReturn = true, MinHeight = 110, TextWrapping = TextWrapping.Wrap };
        private readonly TextBox mnemonic = new() { Width = 60 };
        private readonly ComboBox context = new() { ItemsSource = Scopes };
        private readonly ComboBox surround = new() { ItemsSource = Surrounds };
        private readonly ComboBox language = new() { ItemsSource = Languages };
        private readonly CheckBox enabled = new() { Content = "Enabled" };
        private readonly CheckBox live = new() { Content = "Expand by shortcut or completion" };
        private readonly StackPanel variables = new() { Spacing = Gaps.Small };
        private readonly Button delete = new() { Content = "Delete" };
        private readonly Button restore = new() { Content = "Restore Default" };
        private LiveTemplate? selected;
        private bool filling;

        /// <summary>Whether the chosen template is being replaced in the list by what it was changed to, still the one chosen.</summary>
        private bool replacing;

        public LiveTemplatesPane(IReadOnlyList<LiveTemplate> templates, Func<AppSettings> settings, Action<Func<AppSettings, AppSettings>> change)
        {
            working = [.. templates];
            this.settings = settings;
            this.change = change;
            list.ItemTemplate = new FuncDataTemplate<LiveTemplate>((template, _) => new TextBlock
            {
                Text = template is null ? string.Empty
                    : $"{(template.Language.Length == 0 ? string.Empty : template.Language + " ")}{template.Abbreviation} — {template.Description}{(template.Enabled ? string.Empty : " (off)")}",
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            }, supportsRecycling: false);
            list.ItemsSource = working;
            list.SelectionChanged += (_, _) =>
            {
                if (replacing)
                {
                    return;
                }
                selected = list.SelectedItem as LiveTemplate;
                Fill();
            };

            TextBox AbbreviationChanged(TextBox box, Action<string> set)
            {
                box.TextChanged += (_, _) =>
                {
                    if (!filling && selected is not null)
                    {
                        set(box.Text ?? string.Empty);
                    }
                };
                return box;
            }

            AbbreviationChanged(abbreviation, value => Update(t => t with { Abbreviation = value.Trim() }));
            AbbreviationChanged(description, value => Update(t => t with { Description = value }));
            AbbreviationChanged(text, value => Update(t => t with { Text = value }));
            AbbreviationChanged(mnemonic, value => Update(t => t with { Mnemonic = value.Trim() is [char digit] && char.IsAsciiDigit(digit) ? digit : null }));
            context.SelectionChanged += (_, _) =>
            {
                if (!filling && selected is not null && context.SelectedItem is string word)
                {
                    Update(t => t with { Scope = Enum.Parse<TemplateScope>(word) });
                }
            };
            surround.SelectionChanged += (_, _) =>
            {
                if (!filling && selected is not null && surround.SelectedItem is string word)
                {
                    Update(t => t with { Surround = Enum.Parse<SurroundScope>(word) });
                }
            };
            language.SelectionChanged += (_, _) =>
            {
                if (!filling && selected is not null && language.SelectedItem is string word)
                {
                    Update(t => t with { Language = word switch { "Java" => "java", "Kotlin" => "kotlin", _ => string.Empty } });
                }
            };
            enabled.IsCheckedChanged += (_, _) =>
            {
                if (!filling && selected is not null)
                {
                    Update(t => t with { Enabled = enabled.IsChecked == true });
                }
            };
            live.IsCheckedChanged += (_, _) =>
            {
                if (!filling && selected is not null)
                {
                    Update(t => t with { Live = live.IsChecked == true });
                }
            };

            Button addVariable = new() { Content = "Add Variable", HorizontalAlignment = HorizontalAlignment.Left };
            addVariable.Click += (_, _) =>
            {
                if (selected is null)
                {
                    return;
                }
                int n = selected.Variables.Count + 1;
                string name = $"VAR{n}";
                while (selected.Variables.Any(v => v.Name == name))
                {
                    name = $"VAR{++n}";
                }
                Update(t => t with { Variables = [.. t.Variables, new TemplateVariable(name)] });
            };
            Button newTemplate = new() { Content = "New Template" };
            newTemplate.Click += (_, _) =>
            {
                LiveTemplate created = new("temp", "My template", TemplateScope.Statement, "$END$", [])
                {
                    Key = $"user:{Guid.NewGuid():N}",
                    Language = "java",
                };
                working.Add(created);
                Keep();
                list.SelectedItem = created;
            };
            delete.Click += (_, _) =>
            {
                if (selected is { BuiltIn: false } gone)
                {
                    int at = working.IndexOf(gone);
                    working.Remove(gone);
                    Keep();
                    if (working.Count > 0)
                    {
                        list.SelectedIndex = Math.Min(at, working.Count - 1);
                    }
                    selected = list.SelectedItem as LiveTemplate;
                    Fill();
                }
            };
            restore.Click += (_, _) =>
            {
                if (selected is { BuiltIn: true, Key: var key } now
                    && LiveTemplates.BuiltIn.FirstOrDefault(t => t.Key == key) is { } shipped
                    && working.IndexOf(now) is var at and >= 0)
                {
                    working[at] = shipped;
                    Keep();
                    list.SelectedItem = shipped;
                    Fill();
                }
            };

            Control Row(string label, Control editor)
            {
                TextBlock name = new() { Text = label, Width = 150, VerticalAlignment = VerticalAlignment.Center };
                Grid row = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 0, 0, Gaps.Small) };
                row.Children.Add(name);
                Grid.SetColumn(editor, 1);
                row.Children.Add(editor);
                return row;
            }

            StackPanel editor = new()
            {
                Spacing = Gaps.Small,
                Children =
                {
                    Row("Abbreviation", abbreviation),
                    Row("Description", description),
                    Row("Context", context),
                    Row("Language", language),
                    Row("Text", text),
                    Row("Variables", variables),
                    addVariable,
                    enabled,
                    live,
                    Row("Surround with", surround),
                    Row("Digit in Surround With", mnemonic),
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = Gaps.Normal,
                        Margin = new Thickness(0, Gaps.Normal, 0, 0),
                        Children = { newTemplate, delete, restore },
                    },
                },
            };
            Children.Add(list);
            Children.Add(editor);
            Lay(list, editor, 280, 520);
            if (working.Count > 0)
            {
                list.SelectedIndex = 0;
            }
        }

        /// <summary>The chosen template shown in the editors.</summary>
        private void Fill()
        {
            filling = true;
            try
            {
                bool any = selected is not null;
                abbreviation.IsEnabled = description.IsEnabled = text.IsEnabled = context.IsEnabled
                    = surround.IsEnabled = mnemonic.IsEnabled = enabled.IsEnabled = live.IsEnabled = any;
                language.IsEnabled = selected is { BuiltIn: false };
                delete.IsEnabled = selected is { BuiltIn: false };
                FollowRestore();
                if (selected is not { } template)
                {
                    variables.Children.Clear();
                    return;
                }
                SetText(abbreviation, template.Abbreviation);
                SetText(description, template.Description);
                SetText(text, template.Text);
                SetText(mnemonic, template.Mnemonic?.ToString() ?? string.Empty);
                context.SelectedItem = template.Scope.ToString();
                surround.SelectedItem = template.Surround.ToString();
                language.SelectedItem = template.Language switch { "java" => "Java", "kotlin" => "Kotlin", _ => "Both" };
                enabled.IsChecked = template.Enabled;
                live.IsChecked = template.Live;
                FillVariables(template);
            }
            finally
            {
                filling = false;
            }

            static void SetText(TextBox box, string value)
            {
                if (box.Text != value)
                {
                    box.Text = value;
                }
            }
        }

        /// <summary>The chosen template's variables as rows: name, macro, its argument, whether Tab stops.</summary>
        private void FillVariables(LiveTemplate template)
        {
            variables.Children.Clear();
            IReadOnlyList<TemplateVariable> shown = template.VariablesInText();
            for (int i = 0; i < shown.Count; i++)
            {
                TemplateVariable variable = shown[i];
                int at = i;
                TextBox name = new() { Text = variable.Name, Width = 130, PlaceholderText = "Name" };
                TextBox macro = new() { Text = variable.Macro, Width = 170, PlaceholderText = "Macro: constant, typeName, guid…" };
                TextBox parameter = new() { Text = variable.Parameter, Width = 150, PlaceholderText = "Argument" };
                CheckBox stops = new() { Content = "Tab", IsChecked = variable.Editable, VerticalAlignment = VerticalAlignment.Center };
                Button remove = ToolButtons.Of(IconKeys.Close, "Remove variable", () =>
                {
                    if (selected is not null)
                    {
                        Update(t => t with { Variables = [.. t.VariablesInText().Where((_, j) => j != at)] });
                    }
                });
                void Changed()
                {
                    if (filling || selected is null)
                    {
                        return;
                    }
                    TemplateVariable now = new(name.Text?.Trim() ?? string.Empty, macro.Text?.Trim() ?? string.Empty,
                        parameter.Text ?? string.Empty, stops.IsChecked == true);
                    if (selected.VariablesInText().ElementAtOrDefault(at) == now)
                    {
                        return;
                    }
                    Update(t => t with
                    {
                        Variables = [.. t.VariablesInText().Select((v, j) => j == at ? now : v)],
                    }, rebuildVariables: false);
                }
                name.TextChanged += (_, _) => Changed();
                macro.TextChanged += (_, _) => Changed();
                parameter.TextChanged += (_, _) => Changed();
                stops.IsCheckedChanged += (_, _) => Changed();
                StackPanel row = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Small, Children = { name, macro, parameter, stops, remove } };
                variables.Children.Add(row);
            }
        }

        /// <summary>The chosen template replaced in the working list and the settings changed to match; the
        /// variable rows rebuilt unless the change came from one of them (which that row is being typed in).</summary>
        private void Update(Func<LiveTemplate, LiveTemplate> changeTemplate, bool rebuildVariables = true)
        {
            if (selected is not { } now || filling)
            {
                return;
            }
            int at = working.IndexOf(now);
            if (at < 0)
            {
                return;
            }
            LiveTemplate updated = changeTemplate(now);
            if (updated == now)
            {
                // A box tells of the text it was given a moment later, as of one typed.
                return;
            }
            selected = updated;
            replacing = true;
            working[at] = updated;
            list.SelectedIndex = at;
            replacing = false;
            Keep();
            FollowRestore();
            // The editors keep what was typed (Fill is not called); only the list's words and, where the change
            // was not in a variable row itself, the variable rows follow.
            if (rebuildVariables)
            {
                FillVariables(updated);
            }
        }

        /// <summary>Restore Default lit for a built-in template changed from what shipped, else greyed, saying why.</summary>
        private void FollowRestore() => ToolButtons.Grey(restore, selected switch
        {
            null => "No template is chosen",
            { BuiltIn: false } => "You added this template",
            { Key: var key } when !SettingMembers.FromDefaults(settings(), [[MemberOf(nameof(AppSettings.LiveTemplates)), key]]) => "The template is as it shipped",
            _ => null,
        });

        /// <summary>Keeps the settings as the working list stands.</summary>
        private void Keep() => change(s => s with { LiveTemplates = TemplateChange.Of(working) });
    }

    /// <summary>The Postfix Completion page: the switch and the list's, then each postfix template turned on or
    /// off, Java's and Kotlin's below one another.</summary>
    private sealed class PostfixTemplatesPane : ListPane
    {
        private readonly ListBox list = new() { Classes = { StyleClasses.Tree } };
        private readonly TextBlock example = new() { TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock templateText = new() { TextWrapping = TextWrapping.Wrap };
        private readonly CheckBox enabled = new() { Content = "Enabled" };
        private readonly CheckBox completion = new() { Content = "Postfix Completion" };
        private readonly CheckBox inCompletion = new() { Content = "Show postfix templates in completion" };
        private readonly Action<Func<AppSettings, AppSettings>> change;
        private PostfixTemplate? selected;
        private bool filling;

        public PostfixTemplatesPane(Func<AppSettings> current, Action<Func<AppSettings, AppSettings>> change)
        {
            this.change = change;
            AppSettings settings = current();
            list.ItemTemplate = new FuncDataTemplate<PostfixTemplate>((template, _) => new TextBlock
            {
                Text = template is null ? string.Empty : $"{template.Language} .{template.Name} — {template.Example}",
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            }, supportsRecycling: false);
            list.ItemsSource = LiveTemplates.PostfixBuiltIn;
            list.SelectionChanged += (_, _) =>
            {
                selected = list.SelectedItem as PostfixTemplate;
                Fill(current());
            };
            completion.IsChecked = settings.PostfixCompletion;
            inCompletion.IsChecked = settings.PostfixInCompletion;
            completion.IsCheckedChanged += (_, _) =>
            {
                if (!filling)
                {
                    change(s => s with { PostfixCompletion = completion.IsChecked == true });
                    Follow();
                }
            };
            inCompletion.IsCheckedChanged += (_, _) =>
            {
                if (!filling)
                {
                    change(s => s with { PostfixInCompletion = inCompletion.IsChecked == true });
                }
            };
            enabled.IsCheckedChanged += (_, _) =>
            {
                if (!filling && selected is { } template)
                {
                    string key = $"{template.Language}:{template.Name}";
                    bool on = enabled.IsChecked == true;
                    change(s =>
                    {
                        Dictionary<string, bool> map = new(s.PostfixTemplates);
                        // On is what shipped, so it is kept as nothing.
                        if (on)
                        {
                            map.Remove(key);
                        }
                        else
                        {
                            map[key] = false;
                        }
                        return s with { PostfixTemplates = map };
                    });
                }
            };
            StackPanel editor = new()
            {
                Spacing = Gaps.Small,
                Children =
                {
                    completion,
                    inCompletion,
                    new TextBlock { Text = "Each template, by the switch below it:", Classes = { StyleClasses.Muted }, Margin = new Thickness(0, Gaps.Normal, 0, 0) },
                    enabled,
                    example,
                    templateText,
                },
            };
            Children.Add(list);
            Children.Add(editor);
            Lay(list, editor, 300, 420);
            if (LiveTemplates.PostfixBuiltIn.Count > 0)
            {
                list.SelectedIndex = 0;
            }
            Follow();

            void Follow()
            {
                bool on = completion.IsChecked == true;
                list.IsEnabled = inCompletion.IsEnabled = enabled.IsEnabled = on;
            }

            void Fill(AppSettings current)
            {
                filling = true;
                try
                {
                    if (selected is { } template)
                    {
                        example.Text = template.Example;
                        templateText.Text = template.Text;
                        enabled.IsChecked = current.PostfixTemplates.GetValueOrDefault($"{template.Language}:{template.Name}", true);
                    }
                    else
                    {
                        example.Text = string.Empty;
                        templateText.Text = string.Empty;
                    }
                }
                finally
                {
                    filling = false;
                }
                Follow();
            }
        }
    }
}
