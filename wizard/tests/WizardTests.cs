using System;
using System.Collections.Generic;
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

    static void CheckFinish(Action<bool, string> check, RhinoInstallation eight, RhinoInstallation nine)
    {
        var both = new[] { eight, nine };
        void Exercise(RhinoInstallation[] installed, RhinoInstallation[] selected = null, bool retry = false)
        {
            var attempts = new List<RhinoInstallation>();
            var wizard = new Wizard(both, rhino =>
            {
                attempts.Add(rhino);
                if (retry && attempts.Count == 1) throw new InvalidOperationException("Launch failed");
            });
            bool closed = false;
            wizard.Window.Closed += (s,e) => closed = true;
            try
            {
                wizard.ShowFinish(installed);
                var finish = (Button)wizard.Window.FindName("Primary");
                void Click() => finish.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                foreach (var rhino in both)
                {
                    var option = (CheckBox)wizard.Window.FindName("LaunchRhino" + rhino.Major);
                    if (selected == null)
                        check(installed.Contains(rhino)
                            ? option.Visibility == Visibility.Visible && ("Open Rhino " + rhino.Major).Equals(option.Content)
                              && option.IsChecked == (rhino == installed.Last())
                            : option.Visibility == Visibility.Collapsed,
                            "Finish offers only installed versions and defaults to the newest, checking Rhino " + rhino.Major);
                    else option.IsChecked = selected.Contains(rhino);
                }
                check(finish.IsEnabled && "Finish".Equals(finish.Content), "Finish is available regardless of launch selection");
                Click();
                if (retry)
                {
                    check(!closed && attempts.Count == 2 && both.All(attempts.Contains), "A failed launch still allows the other version to open");
                    Click();
                    check(closed && attempts.Count == 3 && attempts[2] == attempts[0], "Retry opens only the version that failed");
                    return;
                }
                var expected = selected ?? new[] { installed.Last() };
                check(closed && attempts.OrderBy(r => r.Major).SequenceEqual(expected),
                    expected.Any() ? "Finish opens only Rhino " + string.Join(" and ", expected.Select(r => r.Major))
                                   : "Finish closes without launching Rhino when both boxes are clear");
            }
            finally { if (!closed) wizard.Window.Close(); }
        }
        Exercise(new[] { eight });
        Exercise(new[] { nine });
        Exercise(both);
        Exercise(both, new[] { eight });
        Exercise(both, both);
        Exercise(both, Array.Empty<RhinoInstallation>());
        Exercise(both, both, retry: true);
    }

    public static void Run(Action<bool, string> check, RhinoInstallation eight, RhinoInstallation nine)
    {
        CheckDetection(check);
        CheckFinish(check, eight, nine);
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
