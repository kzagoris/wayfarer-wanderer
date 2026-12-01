using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.Tests;

/// <summary>Linux display scaling passed to Avalonia's X11 backend: Hyprland monitor scales when XWayland leaves windows
/// unscaled (<c>force_zero_scaling</c>), <c>GDK_SCALE</c>/<c>GDK_DPI_SCALE</c> fallback when <c>Xft.dpi</c> is absent,
/// and never overriding explicit Avalonia/Qt settings or double-scaling.</summary>
public sealed class LinuxDisplayScaleTests
{
    [Fact]
    public void HyprlandForceZeroScalingUsesMonitorScales()
    {
        Dictionary<string, string?> env = new(StringComparer.Ordinal)
        {
            ["HYPRLAND_INSTANCE_SIGNATURE"] = "sig123",
            ["GDK_SCALE"] = "2",
        };
        string? Query(string command) => command switch
        {
            "j/getoption xwayland:force_zero_scaling" => """{"option": "xwayland:force_zero_scaling", "bool": true, "set": true}""",
            "j/monitors" => """[{"name": "eDP-1", "scale": 2, "disabled": false}]""",
            _ => null,
        };

        LinuxDisplayScale.Override? result = LinuxDisplayScale.Resolve(Get(env), Query, () => null);
        Assert.Equal(new LinuxDisplayScale.Override(LinuxDisplayScale.AvaloniaScreenScales, "eDP-1=2"), result);
    }

    [Fact]
    public void HyprlandLegacyIntOptionAndMixedFractionalMonitorsAreParsed()
    {
        Dictionary<string, string?> env = new(StringComparer.Ordinal)
        {
            ["HYPRLAND_INSTANCE_SIGNATURE"] = "sig123",
        };
        string? Query(string command) => command switch
        {
            "j/getoption xwayland:force_zero_scaling" => """{"option": "xwayland:force_zero_scaling", "int": 1, "set": true}""",
            "j/monitors" => """
                [
                  {"name": "eDP-1", "scale": 2, "disabled": false},
                  {"name": "DP-1", "scale": 1.5, "disabled": false},
                  {"name": "HDMI-A-1", "scale": 3, "disabled": true}
                ]
                """,
            _ => null,
        };

        LinuxDisplayScale.Override? result = LinuxDisplayScale.Resolve(Get(env), Query, () => null);
        Assert.Equal(new LinuxDisplayScale.Override(LinuxDisplayScale.AvaloniaScreenScales, "eDP-1=2;DP-1=1.5"), result);
    }

    [Theory]
    [InlineData("""{"option": "xwayland:force_zero_scaling", "bool": false, "set": false}""")]
    [InlineData("""{"option": "xwayland:force_zero_scaling", "int": 0, "set": false}""")]
    public void HyprlandWithoutForceZeroScalingDoesNotDoubleScale(string reply)
    {
        Dictionary<string, string?> env = new(StringComparer.Ordinal)
        {
            ["HYPRLAND_INSTANCE_SIGNATURE"] = "sig123",
            ["GDK_SCALE"] = "2",
        };
        string? Query(string command) => command == "j/getoption xwayland:force_zero_scaling" ? reply : null;

        Assert.Null(LinuxDisplayScale.Resolve(Get(env), Query, () => null));
    }

    [Fact]
    public void HyprlandUnityMonitorsDoNotFallBackToGdkScale()
    {
        Dictionary<string, string?> env = new(StringComparer.Ordinal)
        {
            ["HYPRLAND_INSTANCE_SIGNATURE"] = "sig123",
            ["GDK_SCALE"] = "2",
        };
        string? Query(string command) => command switch
        {
            "j/getoption xwayland:force_zero_scaling" => """{"bool": true}""",
            "j/monitors" => """[{"name": "DP-1", "scale": 1, "disabled": false}]""",
            _ => null,
        };

        Assert.Null(LinuxDisplayScale.Resolve(Get(env), Query, () => null));
    }

    [Fact]
    public void UnreachableHyprlandFallsBackToGdkScaleWhenXftDpiIsAbsent()
    {
        Dictionary<string, string?> env = new(StringComparer.Ordinal)
        {
            ["HYPRLAND_INSTANCE_SIGNATURE"] = "sig123",
            ["GDK_SCALE"] = "2",
        };

        LinuxDisplayScale.Override? result = LinuxDisplayScale.Resolve(Get(env), _ => null, () => null);
        Assert.Equal(new LinuxDisplayScale.Override(LinuxDisplayScale.AvaloniaGlobalScale, "2"), result);
    }

    [Fact]
    public void GdkScaleCombinesWithGdkDpiScaleAndSkipsWhenXftDpiAlreadyScales()
    {
        Dictionary<string, string?> env = new(StringComparer.Ordinal)
        {
            ["GDK_SCALE"] = "2",
            ["GDK_DPI_SCALE"] = "0.75",
        };

        Assert.Equal(
            new LinuxDisplayScale.Override(LinuxDisplayScale.AvaloniaGlobalScale, "1.5"),
            LinuxDisplayScale.Resolve(Get(env), _ => null, () => 96));
        Assert.Null(LinuxDisplayScale.Resolve(Get(env), _ => null, () => 192));
    }

    [Theory]
    [InlineData("AVALONIA_GLOBAL_SCALE_FACTOR", "1")]
    [InlineData("AVALONIA_SCREEN_SCALE_FACTORS", "eDP-1=1.25")]
    [InlineData("AVALONIA_USE_PHYSICAL_DPI", "1")]
    [InlineData("QT_SCALE_FACTOR", "1.5")]
    [InlineData("QT_SCREEN_SCALE_FACTORS", "eDP-1=2")]
    public void ExplicitAvaloniaOrQtScaleVariablesAreNeverOverridden(string variable, string value)
    {
        Dictionary<string, string?> env = new(StringComparer.Ordinal)
        {
            [variable] = value,
            ["GDK_SCALE"] = "2",
        };

        Assert.Null(LinuxDisplayScale.Resolve(Get(env), _ => null, () => null));
    }

    [Fact]
    public void IgnoringQtVariablesAllowsGdkFallback()
    {
        Dictionary<string, string?> env = new(StringComparer.Ordinal)
        {
            ["AVALONIA_SCREEN_SCALE_IGNORE_QT"] = "1",
            ["QT_SCALE_FACTOR"] = "1.5",
            ["GDK_SCALE"] = "2",
        };

        Assert.Equal(
            new LinuxDisplayScale.Override(LinuxDisplayScale.AvaloniaGlobalScale, "2"),
            LinuxDisplayScale.Resolve(Get(env), _ => null, () => null));
    }

    [Fact]
    public void ParseXftDpiReadsLastMatchingEntryAndIgnoresComments()
    {
        const string xrdb = """
            ! Xft.dpi: 288
            Xcursor.size: 24
            Xft.dpi: 144
            Xft.dpi: 192
            """;

        Assert.Equal(192, LinuxDisplayScale.ParseXftDpi(xrdb));
        Assert.Null(LinuxDisplayScale.ParseXftDpi("! Xft.dpi: 192\nXcursor.size: 24\n"));
        Assert.Null(LinuxDisplayScale.ParseXftDpi(null));
    }

    [Fact]
    public void HyprlandSocketPathPrefersXdgRuntimeDirAndFallsBackToTmp()
    {
        Dictionary<string, string?> env = new(StringComparer.Ordinal)
        {
            ["HYPRLAND_INSTANCE_SIGNATURE"] = "abc",
            ["XDG_RUNTIME_DIR"] = "/run/user/1000",
        };

        Assert.Equal(
            "/run/user/1000/hypr/abc/.socket.sock",
            LinuxDisplayScale.HyprlandSocketPath(Get(env), path => path == "/run/user/1000/hypr/abc/.socket.sock"));
        Assert.Equal(
            "/tmp/hypr/abc/.socket.sock",
            LinuxDisplayScale.HyprlandSocketPath(Get(env), path => path == "/tmp/hypr/abc/.socket.sock"));
        Assert.Null(LinuxDisplayScale.HyprlandSocketPath(Get(env), _ => false));
    }

    [Fact]
    public void ParseHyprlandMonitorsDeduplicatesAndSkipsMalformedEntries()
    {
        const string json = """
            [
              {"name": "eDP-1", "scale": 1.5},
              {"name": "eDP-1", "scale": 2},
              {"name": "bad=name", "scale": 2},
              {"name": "bad;name", "scale": 2},
              {"name": "DP-1", "scale": 0},
              {"name": "DP-2", "scale": -1}
            ]
            """;

        Assert.Equal([("eDP-1", 2.0)], LinuxDisplayScale.ParseHyprlandMonitors(json));
        Assert.Empty(LinuxDisplayScale.ParseHyprlandMonitors("{not json"));
    }

    private static Func<string, string?> Get(Dictionary<string, string?> values) =>
        key => values.TryGetValue(key, out string? value) ? value : null;
}
