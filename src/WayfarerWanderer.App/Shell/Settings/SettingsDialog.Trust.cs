// From Passenger 2044e49b src/Passenger.App/Settings/SettingsDialog.Trust.cs, MIT (notices/Passenger/LICENSE).
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Passenger.Core;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App.Shell.Settings;

/// <summary>What the person answered of the folders they opened, as Settings shows it and what puts a change of it in force:
/// the answers as kept (<see cref="TrustState"/>), and <see cref="Apply"/> given those Settings showed and those it has now,
/// answering those kept then.</summary>
public sealed record TrustAnswers(TrustState Kept, Func<TrustState, TrustState, TrustState> Apply);

/// <summary>The Trusted Folders page: each folder the person trusted or opened in Safe Mode, an Add Folder… action to
/// pre-trust a projects directory (such as a course folder), its Trusted box trusting or revoking trust, and Forget so
/// the folder asks again next time it opens; each put in force by OK or Apply.</summary>
public sealed partial class SettingsDialog
{
    public const string TrustPage = "Trusted Folders";

    /// <summary>The page's table of folders; empty where the window keeps no answers.</summary>
    public TrustedFoldersTable TrustedFolders { get; } = new();

    /// <summary>Opens a folder picker to pre-trust a projects directory.</summary>
    public Button AddTrustedFolderButton { get; } = new()
    {
        Content = "Add Folder…",
        HorizontalAlignment = HorizontalAlignment.Left,
    };

    /// <summary>Inline validation or normalization message under the Add Folder… button.</summary>
    public TextBlock TrustedFolderNote { get; } = new()
    {
        Classes = { StyleClasses.Caption },
        TextWrapping = TextWrapping.Wrap,
        IsVisible = false,
    };

    /// <summary>What the window keeps of the answers and puts a change of them in force; null where it keeps none.</summary>
    private readonly TrustAnswers? trust;

    /// <summary>The answers as the dialog opened on them or last applied them.</summary>
    private TrustState trustApplied = new();

    /// <summary>Validates and adds <paramref name="folder"/> to the Trusted Folders table, returning null on success or
    /// the refusal message when the path is too broad (such as the home folder or a drive root).</summary>
    public string? TryAddTrustedFolder(string folder)
    {
        if (ProjectTrustDialog.WhyCannotTrustLocation(folder) is { } refused)
        {
            TrustedFolderNote.Text = refused;
            TrustedFolderNote.Bind(TextBlock.ForegroundProperty, TrustedFolderNote.GetResourceObservable(TokenKeys.Warning));
            TrustedFolderNote.IsVisible = true;
            return refused;
        }
        string canonical = PathNames.Canonical(folder);
        string target = WorkspaceTrust.FolderToTrust(canonical);
        TrustedFolders.AddTrusted(target);
        if (PathNames.IsUnder(canonical, target))
        {
            TrustedFolderNote.Text = $"Added the enclosing Git repository {target}.";
            TrustedFolderNote.Bind(TextBlock.ForegroundProperty, TrustedFolderNote.GetResourceObservable(TokenKeys.TextMuted));
            TrustedFolderNote.IsVisible = true;
        }
        else
        {
            TrustedFolderNote.Text = null;
            TrustedFolderNote.IsVisible = false;
        }
        return null;
    }

    private void AddTrust()
    {
        if (trust is null)
        {
            return;
        }
        trustApplied = trust.Kept;
        TrustedFolders.Set(trust.Kept);
        AddTrustedFolderButton.Click += (_, _) => UnawaitedWork.Observe(PickTrustedFolderAsync());

        StackPanel panel = new()
        {
            MaxWidth = OptionRow.EditorWidth,
            Spacing = Gaps.Normal,
            Children = { TrustedFolders, AddTrustedFolderButton, TrustedFolderNote },
        };

        Add(TrustPage, "Trusted folders", panel,
            "workspace trust trusted untrusted restricted safe mode folders locations add forget stop trusting code runs security",
            "Every project inside a trusted folder opens with builds, tests, debugging, and code assistance enabled. "
            + "Projects you create in Wayfarer are trusted automatically; other folders ask before opening. "
            + "Use Add Folder… to trust a parent directory such as a course folder, uncheck Trusted to open a folder in Safe Mode, "
            + "or click Forget to be asked again next time it opens.");
    }

    private async Task PickTrustedFolderAsync()
    {
        IReadOnlyList<IStorageFolder> picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Add Trusted Folder",
        });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is { } folder)
        {
            TryAddTrustedFolder(folder);
        }
    }

    /// <summary>The answers' change put in force, from those applied last to those the table has now.</summary>
    private void ApplyTrust()
    {
        if (trust is null)
        {
            return;
        }
        TrustState now = TrustedFolders.Answers();
        if (!Alike(now.Trusted, trustApplied.Trusted) || !Alike(now.Untrusted, trustApplied.Untrusted))
        {
            TrustState from = trustApplied;
            TrustState kept = trust.Apply(from, now);
            trustApplied = kept;
            if (!Alike(kept.Trusted, now.Trusted) || !Alike(kept.Untrusted, now.Untrusted))
            {
                TrustedFolders.Set(kept);
            }
        }

        static bool Alike(IReadOnlyList<string> one, IReadOnlyList<string> other) => new HashSet<string>(one, PathNames.Comparer).SetEquals(other);
    }
}
