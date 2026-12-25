using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CrayonSetup;

// Exercise the actual XAML and checkbox event handlers without showing or starting setup.
static class WizardTests
{
    static void CheckDetection(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "CrayonDetectionTests-" + Guid.NewGuid().ToString("N"));
        string exe = Path.Combine(root, "System", "Rhino.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe));
        try
        {
            check(RhinoInstallation.FromExecutable(exe) == null, "Missing Rhino executables are ignored");
            check(RhinoInstallation.FromExecutable(typeof(WizardTests).Assembly.Location) == null,
                  "Other executables cannot be selected as Rhino");
            File.WriteAllText(exe, "");
            check(RhinoInstallation.FromExecutable(exe) == null, "An unversioned Rhino.exe is ignored");

            var nine = new RhinoInstallation(9, exe);
            check(!nine.HasBundledMcp, "A Rhino 9 installation without RhinoAI needs external MCP");
            string plugin = Path.Combine(root, "Plug-ins", "RhinoAI", "net10.0", "RhinoAI.rhp");
            Directory.CreateDirectory(Path.GetDirectoryName(plugin));
            File.WriteAllText(plugin, "");
            check(nine.HasBundledMcp && !new RhinoInstallation(8, exe).HasBundledMcp,
                  "Bundled RhinoAI supplies MCP only for Rhino 9");
        }
        finally { Directory.Delete(root, true); }
    }

    public static void Run(Action<bool, string> check, RhinoInstallation eight, RhinoInstallation nine)
    {
        CheckDetection(check);
        foreach (var detected in new[] { Array.Empty<RhinoInstallation>(), new[] { eight }, new[] { nine }, new[] { eight, nine } })
        {
            var wizard = new Wizard(detected);
            try
            {
                var primary = (Button)wizard.Window.FindName("Primary");
                CheckBox Option(RhinoInstallation rhino) => (CheckBox)wizard.Window.FindName("InstallRhino" + rhino.Major);
                bool Matches(params RhinoInstallation[] selection) =>
                    wizard.SelectedTargets.SequenceEqual(selection) && primary.IsEnabled == selection.Any();
                string scenario = detected.Any() ? "Detected Rhino " + string.Join(" and ", detected.Select(r => r.Major)) : "No Rhino detected";
                foreach (var rhino in new[] { eight, nine })
                {
                    var option = Option(rhino);
                    string label = "Install for Rhino " + rhino.Major;
                    bool found = detected.Contains(rhino);
                    check(found ? option.Visibility == Visibility.Visible && label.Equals(option.Content) && option.IsChecked == true
                                : option.Visibility == Visibility.Collapsed,
                          scenario + (found ? " shows and selects " : " hides ") + label);
                }
                check(Matches(detected), scenario + " defaults to all detected versions and requires a selection");
                foreach (var rhino in detected)
                {
                    Option(rhino).IsChecked = false;
                    check(Matches(detected.Where(r => r != rhino).ToArray()), scenario + " allows deselecting Rhino " + rhino.Major);
                    Option(rhino).IsChecked = true;
                    check(Matches(detected), scenario + " restores the selection when Rhino " + rhino.Major + " is rechecked");
                }
                if (detected.Length == 2)
                {
                    Option(eight).IsChecked = Option(nine).IsChecked = false;
                    check(Matches(), "Clearing both versions disables installation");
                    Option(nine).IsChecked = true;
                    check(Matches(nine), "Choosing only Rhino 9 enables installation again");
                }
            }
            finally { wizard.Window.Close(); }
        }
    }
}
