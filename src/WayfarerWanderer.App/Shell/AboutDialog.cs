using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell;

/// <summary>Help › About: Wayfarer's mark and name centred over its version (What's new beside it, the release's notes),
/// what it is, the website's and the GitHub repository's tiles side by side, the commit it was built from and the .NET it
/// runs on, and the open-source software it carries and its licence. Copy details puts the version, commit, runtime and
/// system on the clipboard for a bug report; Close, Enter or Escape closes it.</summary>
public sealed class AboutDialog : IdeWindow
{
    // Wayfarer's own icons (Theme/Icons.axaml), which Passenger's IconKeys does not name.
    private const string GlobeIcon = "Icon.Globe";
    private const string GitHubIcon = "Icon.GitHub";
    private const string OpenExternalIcon = "Icon.OpenExternal";

    public static readonly Uri Website = new("https://wayfarer-wanderer-ide.net/");
    public static readonly Uri Repository = new("https://github.com/kzagoris/wayfarer-wanderer");
    public static readonly Uri License = new("https://github.com/kzagoris/wayfarer-wanderer/blob/main/LICENSE");

    /// <summary>The notes of a release, as the release's tag links them (docs/releases/0.2.1.md).</summary>
    public static Uri ReleaseNotes(string version) => new($"https://github.com/kzagoris/wayfarer-wanderer/blob/main/docs/releases/{version}.md");

    /// <summary>The notices of what Wayfarer carries, with their licences, which its build copies beside it.</summary>
    public static string Notices => Path.Combine(AppContext.BaseDirectory, "notices");

    public AboutDialog()
    {
        Title = $"About {Product.Name}";
        Width = DialogWidths.Question;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        Image mark = new() { Classes = { ShellClasses.AboutMark }, Source = new Bitmap(AssetLoader.Open(new Uri("avares://WayfarerWanderer.App/Shell/Assets/wayfarer.png"))) };
        RenderOptions.SetBitmapInterpolationMode(mark, BitmapInterpolationMode.HighQuality);
        TextBlock name = new() { Classes = { ShellClasses.AboutName }, Text = Product.Name };

        WhatsNewLink = Link("What's new", ReleaseNotes(OwnVersion.Shown));
        StackPanel version = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = Gaps.Normal,
            Children =
            {
                new Border { Classes = { ShellClasses.AboutVersion }, Child = new TextBlock { Classes = { ShellClasses.AboutVersionText }, Text = $"Version {OwnVersion.Shown}" } },
                WhatsNewLink,
            },
        };
        TextBlock tagline = new() { Classes = { ShellClasses.AboutTagline }, Text = "An open IDE for Java and Kotlin" };

        WebsiteLink = Tile(GlobeIcon, "Website", Website, Website.Host);
        RepositoryLink = Tile(GitHubIcon, "GitHub", Repository, Repository.AbsolutePath.Trim('/'));
        Grid tiles = new() { ColumnDefinitions = new ColumnDefinitions($"*,{Gaps.Wide},*") };
        tiles.Children.Add(WebsiteLink);
        tiles.Children.Add(RepositoryLink);
        Grid.SetColumn(RepositoryLink, 2);

        Facts = new TextBlock
        {
            Classes = { StyleClasses.Caption, StyleClasses.Muted },
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, Gaps.Page, 0, 0),
            Text = string.Join("  ·  ", new[] { OwnVersion.Commit is { } commit ? $"Commit {commit[..Math.Min(7, commit.Length)]}" : null, Product.Runtime }.OfType<string>()),
        };
        NoticesLink = Link("open-source software", null);
        NoticesLink.Click += (_, _) => FileManager.Show(this, Notices);
        LicenseLink = Link("MIT License", License);
        StackPanel credit = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, Gaps.Tight, 0, 0),
            Children = { Caption("Built with "), NoticesLink, Caption("  ·  "), LicenseLink },
        };

        StackPanel page = new()
        {
            Margin = new Thickness(Gaps.Screen, Gaps.Page + Gaps.Small, Gaps.Screen, Gaps.Page),
            Children = { mark, name, version, tagline, tiles, Facts, credit },
        };

        Button close = DialogFooter.Default("Close");
        close.IsCancel = true;
        close.Click += (_, _) => Close();
        CopyDetails = new CopyButton("Copy details") { Text = Details };
        Content = DialogFooter.Page(page, DialogFooter.Bar(DialogFooter.Of(close, null), CopyDetails));
    }

    /// <summary>What a link opens: the system's browser, unless a test listens instead.</summary>
    public Action<Uri>? Opening { get; set; }

    public Button WhatsNewLink { get; }
    public Button WebsiteLink { get; }
    public Button RepositoryLink { get; }
    public Button NoticesLink { get; }
    public Button LicenseLink { get; }
    public TextBlock Facts { get; }
    public CopyButton CopyDetails { get; }

    /// <summary>What Copy details copies: enough for a bug report to say which build ran where.</summary>
    public static string Details =>
        $"{Product.Name} {OwnVersion.Shown}\nCommit: {OwnVersion.Commit ?? "unknown"}\nRuntime: {Product.Runtime}\nOS: {RuntimeInformation.OSDescription}";

    private void Open(Uri address)
    {
        if (Opening is { } listening)
        {
            listening(address);
            return;
        }
        IdeErrors.Observe(Launcher.LaunchUriAsync(address));
    }

    /// <summary>A link in running words, its address its tooltip.</summary>
    private Button Link(string words, Uri? address)
    {
        Button link = new() { Classes = { StyleClasses.Link, StyleClasses.Caption }, Content = words, VerticalAlignment = VerticalAlignment.Center };
        if (address is not null)
        {
            ToolTip.SetTip(link, address.ToString());
            link.Click += (_, _) => Open(address);
        }
        return link;
    }

    /// <summary>A tile that opens an address: its icon, its title and an arrow out of the window over what it opens.</summary>
    private Button Tile(string icon, string title, Uri address, string shown)
    {
        Grid top = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        PathIcon glyph = new() { Classes = { ShellClasses.AboutLinkIcon } };
        glyph.Bind(PathIcon.DataProperty, glyph.GetResourceObservable(icon));
        TextBlock words = new() { Classes = { StyleClasses.DialogTitle }, Text = title, VerticalAlignment = VerticalAlignment.Center, [Grid.ColumnProperty] = 1 };
        PathIcon arrow = new() { Classes = { ShellClasses.AboutLinkArrow }, [Grid.ColumnProperty] = 2 };
        arrow.Bind(PathIcon.DataProperty, arrow.GetResourceObservable(OpenExternalIcon));
        top.Children.AddRange([glyph, words, arrow]);
        Button tile = new()
        {
            Classes = { ShellClasses.AboutLink },
            Content = new StackPanel { Children = { top, new TextBlock { Classes = { ShellClasses.AboutLinkAddress }, Text = shown } } },
        };
        ToolTip.SetTip(tile, address.ToString());
        Avalonia.Automation.AutomationProperties.SetName(tile, $"{title}, {shown}");
        tile.Click += (_, _) => Open(address);
        return tile;
    }

    private static TextBlock Caption(string words) =>
        new() { Classes = { StyleClasses.Caption, StyleClasses.Muted }, Text = words, VerticalAlignment = VerticalAlignment.Center };
}
