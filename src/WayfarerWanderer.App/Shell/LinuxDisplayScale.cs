using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace WayfarerWanderer.App.Shell;

/// <summary>Supplies Avalonia's X11 backend with the display scale on Linux desktops where it would otherwise fall back to
/// 1×. Avalonia.X11 reads <c>AVALONIA_*</c>, <c>QT_*</c> and X11's <c>Xft.dpi</c> resource, but ignores Hyprland's monitor
/// scales and <c>GDK_SCALE</c>; on Omarchy and other Hyprland setups with <c>xwayland:force_zero_scaling = true</c>,
/// XWayland exposes native physical pixels with no <c>Xft.dpi</c>, leaving the window half-sized. Applied only while
/// Avalonia initializes its X11 screens and cleared immediately afterward so child processes keep the original
/// environment.</summary>
public static partial class LinuxDisplayScale
{
    public const string AvaloniaGlobalScale = "AVALONIA_GLOBAL_SCALE_FACTOR";
    public const string AvaloniaScreenScales = "AVALONIA_SCREEN_SCALE_FACTORS";

    private const double StandardDpi = 96.0;
    private const double UnityEpsilon = 0.001;
    private const int SocketTimeoutMs = 500;
    private const int MaxIpcBytes = 256 * 1024;

    /// <summary>An environment variable for Avalonia.X11's screen scaling provider to read at startup.</summary>
    public sealed record Override(string Variable, string Value);

    /// <summary>Detects a Linux display scale override and sets it in the process environment until the returned handle is
    /// disposed; returns null when Avalonia's own detection already applies or no scaling is needed.</summary>
    public static IDisposable? Apply()
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }
        Override? chosen = Resolve(
            Environment.GetEnvironmentVariable,
            command => QueryHyprland(Environment.GetEnvironmentVariable, command),
            ReadX11XftDpi);
        if (chosen is null)
        {
            return null;
        }
        Environment.SetEnvironmentVariable(chosen.Variable, chosen.Value);
        return new ClearVariable(chosen.Variable);
    }

    /// <summary>Resolves the scaling override to pass to Avalonia.X11, or null when Avalonia's own settings or 1× scaling
    /// should be left untouched.</summary>
    public static Override? Resolve(
        Func<string, string?> environment,
        Func<string, string?> queryHyprland,
        Func<double?> readXftDpi)
    {
        if (HasExplicitScale(environment))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(environment("HYPRLAND_INSTANCE_SIGNATURE")))
        {
            bool? forceZeroScaling = ParseForceZeroScaling(queryHyprland("j/getoption xwayland:force_zero_scaling"));
            if (forceZeroScaling == false)
            {
                // XWayland scales the window itself; adding a client scale would double-scale it.
                return null;
            }
            if (forceZeroScaling == true)
            {
                IReadOnlyList<(string Name, double Scale)> monitors = ParseHyprlandMonitors(queryHyprland("j/monitors"));
                if (monitors.Count > 0)
                {
                    if (monitors.All(monitor => IsUnity(monitor.Scale)))
                    {
                        return null;
                    }
                    string factors = string.Join(';', monitors.Select(monitor =>
                        $"{monitor.Name}={monitor.Scale.ToString(CultureInfo.InvariantCulture)}"));
                    return new Override(AvaloniaScreenScales, factors);
                }
            }
        }

        double? gdkScale = ParsePositiveDouble(environment("GDK_SCALE"));
        double? gdkDpiScale = ParsePositiveDouble(environment("GDK_DPI_SCALE"));
        if (gdkScale is null && gdkDpiScale is null)
        {
            return null;
        }
        double combined = (gdkScale ?? 1.0) * (gdkDpiScale ?? 1.0);
        if (!double.IsFinite(combined) || combined <= 0 || IsUnity(combined))
        {
            return null;
        }
        // AVALONIA_GLOBAL_SCALE_FACTOR multiplies XrdbScalingProvider (Xft.dpi / 96), so skip it when Xft.dpi already
        // supplies a non-unity scale.
        if (readXftDpi() is double xftDpi && xftDpi > 0 && !IsUnity(xftDpi / StandardDpi))
        {
            return null;
        }
        return new Override(AvaloniaGlobalScale, combined.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Parses Hyprland's <c>j/getoption xwayland:force_zero_scaling</c> JSON reply: modern Hyprland reports
    /// <c>bool</c>, older releases <c>int</c>.</summary>
    public static bool? ParseForceZeroScaling(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            if (document.RootElement.TryGetProperty("bool", out JsonElement boolean))
            {
                if (boolean.ValueKind == JsonValueKind.True)
                {
                    return true;
                }
                if (boolean.ValueKind == JsonValueKind.False)
                {
                    return false;
                }
            }
            if (document.RootElement.TryGetProperty("int", out JsonElement integer) && integer.TryGetInt64(out long value))
            {
                return value != 0;
            }
        }
        catch (JsonException)
        {
        }
        return null;
    }

    /// <summary>Parses enabled monitor names and scale factors from Hyprland's <c>j/monitors</c> JSON reply.</summary>
    public static IReadOnlyList<(string Name, double Scale)> ParseHyprlandMonitors(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }
            Dictionary<string, double> byName = new(StringComparer.Ordinal);
            List<string> order = [];
            foreach (JsonElement monitor in document.RootElement.EnumerateArray())
            {
                if (monitor.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                if (monitor.TryGetProperty("disabled", out JsonElement disabled) && disabled.ValueKind == JsonValueKind.True)
                {
                    continue;
                }
                if (!monitor.TryGetProperty("name", out JsonElement nameElement) || nameElement.ValueKind != JsonValueKind.String)
                {
                    continue;
                }
                string? name = nameElement.GetString()?.Trim();
                if (string.IsNullOrEmpty(name) || name.Contains('=', StringComparison.Ordinal) || name.Contains(';', StringComparison.Ordinal))
                {
                    continue;
                }
                if (!monitor.TryGetProperty("scale", out JsonElement scaleElement)
                    || scaleElement.ValueKind != JsonValueKind.Number
                    || !scaleElement.TryGetDouble(out double scale)
                    || !double.IsFinite(scale)
                    || scale <= 0)
                {
                    continue;
                }
                if (!byName.ContainsKey(name))
                {
                    order.Add(name);
                }
                byName[name] = scale;
            }
            return [.. order.Select(name => (name, byName[name]))];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Extracts <c>Xft.dpi</c> from an X11 <c>RESOURCE_MANAGER</c> string, matching how Avalonia's Xrdb provider
    /// reads it.</summary>
    public static double? ParseXftDpi(string? resourceManager)
    {
        if (string.IsNullOrWhiteSpace(resourceManager))
        {
            return null;
        }
        double? found = null;
        foreach (string rawLine in resourceManager.Split('\n'))
        {
            ReadOnlySpan<char> line = rawLine.AsSpan().Trim();
            if (line.IsEmpty || line[0] == '!')
            {
                continue;
            }
            int colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }
            if (!line[..colon].Trim().Equals("Xft.dpi", StringComparison.Ordinal))
            {
                continue;
            }
            if (double.TryParse(line[(colon + 1)..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double dpi)
                && double.IsFinite(dpi)
                && dpi > 0)
            {
                found = dpi;
            }
        }
        return found;
    }

    /// <summary>Finds Hyprland's IPC socket from the session environment, preferring <c>XDG_RUNTIME_DIR</c> over the
    /// legacy <c>/tmp/hypr</c> path.</summary>
    public static string? HyprlandSocketPath(Func<string, string?> environment, Func<string, bool> exists)
    {
        string? signature = environment("HYPRLAND_INSTANCE_SIGNATURE");
        if (string.IsNullOrWhiteSpace(signature))
        {
            return null;
        }
        if (environment("XDG_RUNTIME_DIR") is { Length: > 0 } runtimeDir)
        {
            // Linux paths: joined with '/' rather than Path.Combine, so the result is the same on any host.
            string modern = $"{runtimeDir.TrimEnd('/')}/hypr/{signature}/.socket.sock";
            if (exists(modern))
            {
                return modern;
            }
        }
        string legacy = $"/tmp/hypr/{signature}/.socket.sock";
        return exists(legacy) ? legacy : null;
    }

    private static bool HasExplicitScale(Func<string, string?> environment)
    {
        if (!string.IsNullOrWhiteSpace(environment(AvaloniaGlobalScale))
            || !string.IsNullOrWhiteSpace(environment(AvaloniaScreenScales))
            || environment("AVALONIA_USE_PHYSICAL_DPI") == "1")
        {
            return true;
        }
        if (environment("AVALONIA_SCREEN_SCALE_IGNORE_QT") == "1")
        {
            return false;
        }
        return !string.IsNullOrWhiteSpace(environment("QT_SCALE_FACTOR"))
            || !string.IsNullOrWhiteSpace(environment("QT_SCREEN_SCALE_FACTORS"))
            || environment("QT_USE_PHYSICAL_DPI") == "1"
            || environment("QT_AUTO_SCREEN_SCALE_FACTOR") == "1";
    }

    private static double? ParsePositiveDouble(string? raw) =>
        !string.IsNullOrWhiteSpace(raw)
        && double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
        && double.IsFinite(value)
        && value > 0
            ? value
            : null;

    private static bool IsUnity(double value) => Math.Abs(value - 1.0) < UnityEpsilon;

    private static string? QueryHyprland(Func<string, string?> environment, string command)
    {
        if (HyprlandSocketPath(environment, Path.Exists) is not { } socketPath)
        {
            return null;
        }
        try
        {
            using Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.SendTimeout = SocketTimeoutMs;
            socket.ReceiveTimeout = SocketTimeoutMs;
            socket.Connect(new UnixDomainSocketEndPoint(socketPath));
            byte[] request = Encoding.UTF8.GetBytes(command);
            int sent = 0;
            while (sent < request.Length)
            {
                sent += socket.Send(request, sent, request.Length - sent, SocketFlags.None);
            }
            using MemoryStream response = new();
            byte[] buffer = new byte[4096];
            while (response.Length < MaxIpcBytes)
            {
                int read = socket.Receive(buffer, 0, Math.Min(buffer.Length, MaxIpcBytes - (int)response.Length), SocketFlags.None);
                if (read <= 0)
                {
                    break;
                }
                response.Write(buffer, 0, read);
            }
            return Encoding.UTF8.GetString(response.GetBuffer(), 0, (int)response.Length);
        }
        catch (Exception error) when (error is SocketException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static double? ReadX11XftDpi()
    {
        try
        {
            nint display = XOpenDisplay(null);
            if (display == 0)
            {
                return null;
            }
            try
            {
                nint raw = XResourceManagerString(display);
                return raw == 0 ? null : ParseXftDpi(Marshal.PtrToStringUTF8(raw));
            }
            finally
            {
                _ = XCloseDisplay(display);
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    [LibraryImport("libX11.so.6", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint XOpenDisplay(string? displayName);

    [LibraryImport("libX11.so.6")]
    private static partial nint XResourceManagerString(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial int XCloseDisplay(nint display);

    private sealed class ClearVariable(string variable) : IDisposable
    {
        private bool cleared;

        public void Dispose()
        {
            if (cleared)
            {
                return;
            }
            cleared = true;
            Environment.SetEnvironmentVariable(variable, null);
        }
    }
}
