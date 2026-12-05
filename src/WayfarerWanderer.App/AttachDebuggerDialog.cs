using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App;

/// <summary>The JDWP socket target chosen in <see cref="AttachDebuggerDialog"/>.</summary>
public sealed record JdwpAttachTarget(string Host, int Port);

/// <summary>Attach to JVM dialog: asks for the JDWP host and port (default <c>127.0.0.1:5005</c>) to attach the
/// debugger to an already-running Java or Kotlin process.</summary>
public sealed class AttachDebuggerDialog : IdeWindow
{
    private readonly TextBox hostBox;
    private readonly TextBox portBox;
    private readonly TextBlock problem = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button attach = DialogFooter.Default("Attach");

    public AttachDebuggerDialog(string initialHost = "127.0.0.1", int initialPort = 5005)
    {
        hostBox = new TextBox
        {
            Text = initialHost,
            Classes = { StyleClasses.Form },
            [Avalonia.Automation.AutomationProperties.NameProperty] = "Host",
        };
        portBox = new TextBox
        {
            Text = initialPort.ToString(CultureInfo.InvariantCulture),
            Classes = { StyleClasses.Form },
            Width = 140,
            HorizontalAlignment = HorizontalAlignment.Left,
            [Avalonia.Automation.AutomationProperties.NameProperty] = "Port",
        };
        problem.Bind(TextBlock.ForegroundProperty, problem.GetResourceObservable(TokenKeys.Error));
        attach.Click += (_, _) => TryAttach();
        hostBox.TextChanged += (_, _) => Validate();
        portBox.TextChanged += (_, _) => Validate();
        Button cancel = DialogFooter.Cancel(() => Close(null));
        StackPanel form = new()
        {
            Spacing = Gaps.Normal,
            Children =
            {
                FormRows.Of("Host", hostBox),
                FormRows.Of("Port", portBox),
                FormRows.Of(null, FormRows.Note("Start the JVM with -agentlib:jdwp=transport=dt_socket,server=y,suspend=n,address=*:5005. Stopping detaches without ending the JVM.")),
                problem,
            },
        };
        FormRows.Scope(form);
        DialogFooter.Question(this, "Attach to JVM", [form], DialogFooter.Of(attach, cancel));
        Width = 520;
        Validate();
        Opened += (_, _) => portBox.Focus();
    }

    public string HostText
    {
        get => hostBox.Text ?? string.Empty;
        set => hostBox.Text = value;
    }

    public string PortText
    {
        get => portBox.Text ?? string.Empty;
        set => portBox.Text = value;
    }

    private void Validate()
    {
        string? error = ValidationError(hostBox.Text, portBox.Text, out _);
        attach.IsEnabled = error is null;
        problem.Text = error ?? string.Empty;
        problem.IsVisible = error is not null;
    }

    public void TryAttach()
    {
        if (ValidationError(hostBox.Text, portBox.Text, out JdwpAttachTarget? target) is null && target is not null)
        {
            Close(target);
        }
    }

    public static string? ValidationError(string? host, string? portText, out JdwpAttachTarget? target)
    {
        target = null;
        string trimmedHost = host?.Trim() ?? string.Empty;
        if (trimmedHost.Length == 0)
        {
            return "Host must not be empty.";
        }
        if (!int.TryParse(portText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535)
        {
            return "Port must be an integer between 1 and 65535.";
        }
        target = new JdwpAttachTarget(trimmedHost, port);
        return null;
    }
}
