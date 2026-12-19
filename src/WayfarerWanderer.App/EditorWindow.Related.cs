using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Forms;
using WayfarerWanderer.App.Fxml;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Navigation;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

/// <summary>Go to Related (<see cref="A.GoToRelated"/>): an .fxml view and its controller and back, a .form and its
/// bound class and back, and a test and its subject - reusing the lookups those jumps already have
/// (<see cref="FxmlControllerOf"/>, the views naming a controller, <see cref="FormBoundClassOf"/>, the forms binding
/// a class, and Go to Test's places), never a second copy of them. One partner is gone to at once, several are
/// listed in a small popup as other multi-target navigation here lists them, and none says why in the status bar.
/// WhyNot reads only what the file shown says of itself (its kind and the class its text names), never the disk,
/// so no partner search runs on the UI thread to grey the action; the search runs when it is asked for.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The Go to Related popup while it is open, for tests.</summary>
    public RelatedPopup? RelatedShown => SearchShown as RelatedPopup;

    private void AddRelated()
    {
        Actions.Registry.Add(new IdeAction(A.GoToRelated, "Go to Related", NavigateGroup, _ => IdeErrors.Observe(GoToRelatedAsync()))
        {
            WhyNot = _ => WhyNotRelated(),
            Words = ["Related Symbol", "Controller", "Bound Class", "View"],
        });
    }

    /// <summary>Why Go to Related cannot run on the file shown, from its kind and its own text alone, or null where
    /// a partner may stand: no file open, a kind with no related file, a view naming no controller, or a form
    /// naming no bound class. A controller, bound class, test or subject whose partner stands nowhere is not
    /// known without searching, so it is not greyed here; the action says so when it finds none.</summary>
    private string? WhyNotRelated()
    {
        if (ShownFile is not { } shown)
        {
            return "No file is open";
        }
        string path = shown.Path;
        string text = shown.Text.Snapshot.ToString();
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".fxml" => FxmlElements.Scan(text).FirstOrDefault(e => e.Depth == 0)?.Attribute("fx:controller")?.Trim() is { Length: > 0 }
                ? null : "This view names no fx:controller",
            ".form" => FormDocumentModel.Parse(text).BindToClass?.Trim() is { Length: > 0 }
                ? null : "This form names no bound class",
            ".java" or ".kt" or ".kts" => null,
            _ => "Go to Related works on an .fxml view, its controller, a .form, its bound class, or a test and its subject",
        };
    }

    /// <summary>Go to Related on the file shown: its partners found, gone to straight away where one stands,
    /// listed where several do, and why not in the status bar where none does.</summary>
    private async Task GoToRelatedAsync()
    {
        if (ShownFile is not { } shown)
        {
            StatusText = "No file is open";
            return;
        }
        var editor = Editor;
        var document = editor.Document;
        string path = shown.Path;
        string text = shown.Text.Snapshot.ToString();
        (IReadOnlyList<string> partners, string? none) = await RelatedPartnersAsync(path, text);
        if (SourcePath != path || !Shows(editor, document))
        {
            // Another file is shown now: the partners were for the one it was asked on.
            return;
        }
        if (partners.Count == 0)
        {
            StatusText = none ?? $"No file related to {Path.GetFileName(path)} was found";
            return;
        }
        if (partners.Count == 1)
        {
            NavigateTo(partners[0], new TextPosition(0, 0));
            return;
        }
        RelatedPopup popup = new(partners, Session?.Root);
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is not null && Shows(editor, document))
            {
                NavigateTo(chosen, new TextPosition(0, 0));
            }
        });
    }

    /// <summary>The files related to <paramref name="path"/> whose text is <paramref name="text"/>, each its own
    /// kind's lookup, and why none stands where that is known without the search: a view's controller, a form's
    /// bound class, the views naming a controller (searched off the window's thread, as FXML ↗ searches), the
    /// forms binding a class, and a test's subject or a subject's tests at Go to Test's places.</summary>
    private async Task<(IReadOnlyList<string> Partners, string? None)> RelatedPartnersAsync(string path, string text)
    {
        List<string> partners = [];
        void Add(string? partner)
        {
            if (partner is not null && !PathNames.Same(partner, path) && !partners.Contains(partner, PathNames.Comparer))
            {
                partners.Add(partner);
            }
        }
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".fxml":
            {
                FxmlControllerState? controller = FxmlControllerOf(path, text);
                Add(controller?.Path);
                return (partners, partners.Count > 0 ? null : controller?.Why ?? "This view names no fx:controller");
            }
            case ".form":
            {
                FxmlControllerState? bound = FormBoundClassOf(path, FormDocumentModel.Parse(text).BindToClass);
                Add(bound?.Path);
                return (partners, partners.Count > 0 ? null : bound?.Why ?? "This form names no bound class");
            }
            case ".java" or ".kt":
            {
                FxmlJavaController read = FxmlJavaController.Parse(text, Path.GetFileNameWithoutExtension(path));
                if (Session?.Root is { } root && read.QualifiedName is { } qualified)
                {
                    foreach (string view in await BackgroundWork.Run(() => ViewNamings(root, qualified)))
                    {
                        Add(view);
                    }
                }
                if (Path.GetExtension(path).Equals(".java", StringComparison.OrdinalIgnoreCase))
                {
                    foreach ((string form, _) in FormsBinding(path, text, cached: false))
                    {
                        Add(form);
                    }
                }
                // The by-name scan is decided on test partners alone: a view or form partner standing does not
                // excuse a test that only the scan over the folder would find, as it used to.
                IReadOnlyList<string> existingTests = ExistingTestPartners(path);
                foreach (string test in existingTests)
                {
                    Add(test);
                }
                if (existingTests.Count == 0)
                {
                    if (TestPartnerScanGate is { } gate)
                    {
                        await gate();
                    }
                    foreach (string test in await BackgroundWork.Run(() => TestPartnersByName(path)))
                    {
                        Add(test);
                    }
                }
                string none = CodeStructure.IsTestPath(path)
                    ? $"No main file, .fxml view or GUI form found for {Path.GetFileName(path)}"
                    : $"No test file, .fxml view or GUI form found for {Path.GetFileName(path)}";
                return (partners, partners.Count > 0 ? null : none);
            }
            case ".kts":
            {
                IReadOnlyList<string> existingTests = ExistingTestPartners(path);
                foreach (string test in existingTests)
                {
                    Add(test);
                }
                if (existingTests.Count == 0)
                {
                    if (TestPartnerScanGate is { } gate)
                    {
                        await gate();
                    }
                    foreach (string test in await BackgroundWork.Run(() => TestPartnersByName(path)))
                    {
                        Add(test);
                    }
                }
                return (partners, partners.Count > 0 ? null : $"No test file found for {Path.GetFileName(path)}");
            }
            default:
                return ([], "Go to Related works on an .fxml view, its controller, a .form, its bound class, or a test and its subject");
        }
    }
}
