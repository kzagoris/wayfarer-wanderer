using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Forms;

/// <summary>What New GUI Form closes with: the form's name (its file's, without <c>.form</c>), its root's layout manager,
/// whether a class is made and bound to it, and that class's name.</summary>
public sealed record NewGuiForm(string FormName, string LayoutManager, bool BoundClass, string ClassName);

/// <summary>New GUI Form, as IntelliJ's Swing UI Designer asks for one: the form's name, the base layout manager
/// (GridLayoutManager first, then IntelliJ's others), Create bound class (ticked) and the class's name, which follows the
/// form's name until it is typed. OK stays open saying why while <c>refuse</c> refuses what was asked; closes with the
/// form asked for, or null.</summary>
public sealed class NewGuiFormDialog : IdeWindow
{
    private readonly Func<NewGuiForm, string?> refuse;
    private readonly TextBlock problem = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button ok = DialogFooter.Default();
    private bool following = true;
    private bool naming;

    /// <param name="refuse">Why a form asked for cannot be made, or null where it can.</param>
    public NewGuiFormDialog(Func<NewGuiForm, string?> refuse)
    {
        this.refuse = refuse;
        AutomationProperties.SetName(FormName, "Form name");
        AutomationProperties.SetName(Layout, "Base layout manager");
        AutomationProperties.SetName(ClassName, "Class name");
        problem.Bind(TextBlock.ForegroundProperty, problem.GetResourceObservable(TokenKeys.Warning));
        // Followed as the text is set, typed or not (TextChanged comes later, once the box is shown).
        FormName.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty)
            {
                return;
            }
            if (following)
            {
                naming = true;
                ClassName.Text = FormName.Text;
                naming = false;
            }
            Refresh();
        };
        ClassName.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty)
            {
                return;
            }
            // Typed in, the class's name no longer follows the form's.
            following &= naming || ClassName.Text == FormName.Text;
            Refresh();
        };
        BoundClass.IsCheckedChanged += (_, _) =>
        {
            ClassName.IsEnabled = BoundClass.IsChecked == true;
            Refresh();
        };
        ok.Click += (_, _) => Submit();
        StackPanel form = new()
        {
            Spacing = Gaps.Normal,
            Children =
            {
                FormRows.Of("Form name", FormName),
                FormRows.Of("Base layout manager", Layout),
                FormRows.Of(null, BoundClass),
                FormRows.Of("Class name", ClassName),
                FormRows.Note("The form opens in Design. Its components' field names are written into the bound class."),
            },
        };
        FormRows.Scope(form);
        DialogFooter.Question(this, "New GUI Form", [form], DialogFooter.Of(ok, DialogFooter.Cancel(() => Close(null))), problem);
        Width = 520;
        Opened += (_, _) => FormName.Focus();
        Refresh();
    }

    public TextBox FormName { get; } = new() { Classes = { StyleClasses.Form } };

    public FormDropDown Layout { get; } = new() { ItemsSource = FormCatalog.LayoutManagers, SelectedItem = FormCatalog.GridLayoutManager, HorizontalAlignment = HorizontalAlignment.Stretch };

    public CheckBox BoundClass { get; } = new() { Content = "Create bound class", IsChecked = true };

    public TextBox ClassName { get; } = new() { Classes = { StyleClasses.Form } };

    /// <summary>What was asked for, as it stands.</summary>
    public NewGuiForm Asked => new(FormName.Text?.Trim() ?? string.Empty, Layout.SelectedItem as string ?? FormCatalog.GridLayoutManager,
        BoundClass.IsChecked == true, ClassName.Text?.Trim() ?? string.Empty);

    /// <summary>Why OK did not close it, or null.</summary>
    public string? Problem => string.IsNullOrEmpty(problem.Text) ? null : problem.Text;

    /// <summary>OK: closes with the form asked for where it can be made, else says why.</summary>
    public void Submit()
    {
        NewGuiForm asked = Asked;
        if (refuse(asked) is { } why)
        {
            problem.Text = why;
            return;
        }
        Close(asked);
    }

    private void Refresh()
    {
        problem.Text = null;
        ok.IsEnabled = FormName.Text is { Length: > 0 } name && name.Trim().Length > 0
            && (BoundClass.IsChecked != true || ClassName.Text?.Trim() is { Length: > 0 });
    }
}
