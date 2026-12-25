using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("SetupTests")]

namespace CrayonSetup
{
    internal static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            bool pluginOnly = args.Length == 1 && args[0] == "--install-plugin";
            using (var mutex = new Mutex(true, @"Local\CrayonSetup", out bool first))
            {
                if (!first)
                {
                    if (!pluginOnly) MessageBox.Show("Crayon Setup is already open.", "Crayon");
                    return 1;
                }
                try
                {
                    // rhino-8-plugin/scripts/Install-Package.ps1 requests only the Rhino 8 package.
                    if (pluginOnly)
                    {
                        var rhino = RhinoInstallation.Find(8);
                        using (var host = new SystemHost())
                        {
                            if (rhino == null || host.RhinoRunning) return 1;
                            host.InstallPlugin(rhino, CancellationToken.None).GetAwaiter().GetResult();
                            host.VerifyPlugin(rhino);
                        }
                        return 0;
                    }
                    var app = new Application();
                    var ui = new Wizard(RhinoInstallation.Detect());
                    if (args.Length == 2 && args[0] == "--preview")
                    {
                        // Render the real WPF window without installing or opening another app.
                        ui.Window.Show(); ui.Window.UpdateLayout();
                        var bitmap = new RenderTargetBitmap((int)ui.Window.ActualWidth, (int)ui.Window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(ui.Window);
                        using (var output = File.Create(args[1])) { var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap)); png.Save(output); }
                        ui.Window.Close(); return 0;
                    }
                    app.Run(ui.Window); return 0;
                }
                catch (Exception ex)
                {
                    if (!pluginOnly) MessageBox.Show(ex.Message, "Crayon Setup", MessageBoxButton.OK, MessageBoxImage.Error);
                    return 1;
                }
            }
        }
    }
    internal sealed class Wizard
    {
        public Window Window { get; }
        readonly SortedDictionary<int, RhinoInstallation> installations = new SortedDictionary<int, RhinoInstallation>();
        SystemHost host;
        RhinoInstallation launch;
        bool busy, done;
        T Find<T>(string name) where T : class => Window.FindName(name) as T;
        CheckBox Option(int major) => Find<CheckBox>("InstallRhino" + major);
        internal RhinoInstallation[] SelectedTargets => installations.Values.Where(r => Option(r.Major).IsChecked == true).ToArray();
        public Wizard(IEnumerable<RhinoInstallation> detected)
        {
            using (var stream = SystemHost.Resource("Window.xaml")) Window = (Window)XamlReader.Load(stream);
            string release = SystemHost.PackageInfo.Version;
            string versionLabel = "v" + (release.EndsWith(".0", StringComparison.Ordinal) && !release.Contains("-")
                ? release.Substring(0, release.Length - 2) : release);
            Window.Title = "Crayon Setup " + versionLabel;
            Find<TextBlock>("SetupVersion").Text = "SETUP  " + versionLabel;
            using (var stream = SystemHost.Resource("logo.png"))
            {
                var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream; image.EndInit(); image.Freeze();
                Find<Image>("Logo").Source = image; Window.Icon = image;
            }
            using (var theme = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                if (theme?.GetValue("AppsUseLightTheme") is int light && light == 0)
                {
                    SetBrush("Canvas", "#1F2228"); SetBrush("Card", "#292D35"); SetBrush("Ink", "#F3F4F6"); SetBrush("Muted", "#ADB2BD"); SetBrush("Line", "#3D424D");
                }
            Find<Button>("Primary").Click += (s,e) => InstallOrFinish();
            Find<Button>("Secondary").Click += (s,e) => Window.Close();
            Find<Button>("Locate").Click += (s,e) =>
            {
                var dialog = new OpenFileDialog { Title = "Select Rhino 8 or Rhino 9", Filter = "Rhino|Rhino.exe" };
                if (dialog.ShowDialog(Window) == true)
                {
                    var rhino = RhinoInstallation.FromExecutable(dialog.FileName);
                    if (rhino != null) AddInstallation(rhino);
                    else ShowError("Choose Rhino.exe from a Rhino 8 or Rhino 9 installation.");
                }
            };
            Window.Closing += (s,e) => { if (busy) { e.Cancel = true; return; } host?.Dispose(); };
            foreach (int major in new[] { 8, 9 })
            {
                Option(major).Checked += (s,e) => UpdatePrimary();
                Option(major).Unchecked += (s,e) => UpdatePrimary();
            }
            foreach (var rhino in detected) AddInstallation(rhino);
            if (installations.Count == 0)
                ShowError("Install and activate Rhino 8 or 9 first. If Rhino is already installed, use Find Rhino to select Rhino.exe.");
            UpdatePrimary();
        }
        void SetBrush(string name, string color) => Window.Resources[name] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        void AddInstallation(RhinoInstallation rhino)
        {
            installations[rhino.Major] = rhino;
            var option = Option(rhino.Major);
            option.ToolTip = rhino.ExePath;
            option.Visibility = Visibility.Visible;
            option.IsChecked = true;
            Find<TextBlock>("RhinoStatus").Visibility = Visibility.Collapsed;
            Find<Button>("Locate").Visibility = installations.Count == 2 ? Visibility.Collapsed : Visibility.Visible;
            Find<TextBlock>("Error").Visibility = Visibility.Collapsed;
        }
        void UpdatePrimary() => Find<Button>("Primary").IsEnabled = !busy && (done || SelectedTargets.Length > 0);
        void ShowError(string text) { Find<TextBlock>("Error").Text = text; Find<TextBlock>("Error").Visibility = Visibility.Visible; }
        async void InstallOrFinish()
        {
            if (busy) return;
            if (done)
            {
                if (Find<CheckBox>("LaunchRhino").IsChecked == true)
                {
                    try { Process.Start(new ProcessStartInfo(launch.ExePath) { UseShellExecute = true }); }
                    catch (Exception ex) { ShowError("Crayon is installed. Open Rhino from your Start menu. " + ex.Message); return; }
                }
                Window.Close(); return;
            }
            var targets = SelectedTargets;
            if (targets.Length == 0) return;
            busy = true;
            Find<Button>("Primary").IsEnabled = Find<Button>("Secondary").IsEnabled = false;
            Find<TextBlock>("Error").Visibility = Visibility.Collapsed;
            Find<TextBlock>("Heading").Text = "Making room for ideas.";
            Find<TextBlock>("Description").Text = "We're setting up Crayon for you.";
            Find<Border>("Summary").Visibility = Visibility.Collapsed;
            Find<TextBlock>("Note").Visibility = Visibility.Collapsed;
            Find<StackPanel>("ProgressArea").Visibility = Visibility.Visible;
            try
            {
                if (host == null) host = new SystemHost();
                await new Installer(host).Install(new SetupOptions(targets), (value, text) =>
                {
                    Find<ProgressBar>("Progress").Value = value;
                    Find<TextBlock>("ProgressText").Text = text;
                }, CancellationToken.None);
                done = true;
                Find<TextBlock>("Heading").Text = "You're ready to create.";
                Find<TextBlock>("Description").Text = "Use command \"Crayon\" in Rhino to activate the tool!";
                Find<StackPanel>("ProgressArea").Visibility = Visibility.Collapsed;
                launch = targets.Last();
                Find<CheckBox>("LaunchRhino").Content = "Open Rhino " + launch.Major;
                Find<CheckBox>("LaunchRhino").Visibility = Visibility.Visible;
                Find<Button>("Primary").Content = "Finish";
                Find<Button>("Secondary").Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                Find<TextBlock>("Heading").Text = "Let's finish setting up.";
                Find<TextBlock>("Description").Text = "Completed components are kept. Retry will pick up from here.";
                Find<StackPanel>("ProgressArea").Visibility = Visibility.Collapsed;
                Find<Border>("Summary").Visibility = Visibility.Visible;
                Find<Button>("Primary").Content = "Retry";
                ShowError(ex is OperationCanceledException ? "The download or installer took too long. Check your connection and retry." : ex.Message);
            }
            finally { busy = false; UpdatePrimary(); Find<Button>("Secondary").IsEnabled = true; }
        }
    }
}
