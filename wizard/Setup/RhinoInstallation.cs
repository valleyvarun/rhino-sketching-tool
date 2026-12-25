using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace CrayonSetup
{
    internal sealed class RhinoInstallation
    {
        public int Major { get; }
        public string ExePath { get; }
        public string Yak => Path.Combine(Path.GetDirectoryName(ExePath), "Yak.exe");

        public RhinoInstallation(int major, string exePath)
        {
            if (major != 8 && major != 9) throw new ArgumentOutOfRangeException(nameof(major));
            Major = major;
            ExePath = exePath;
        }

        // Rhino 9 ships the MCP host as RhinoAI. Avoid installing a second copy of it.
        public bool HasBundledMcp
        {
            get
            {
                if (Major != 9) return false;
                string folder = Path.Combine(Path.GetDirectoryName(ExePath), "..", "Plug-ins", "RhinoAI");
                return new[] { "", "net10.0", "net8.0" }.Any(runtime => File.Exists(Path.Combine(folder, runtime, "RhinoAI.rhp")));
            }
        }

        public static RhinoInstallation[] Detect() =>
            new[] { Find(8), Find(9) }.Where(rhino => rhino != null).ToArray();

        public static RhinoInstallation Find(int major)
        {
            RhinoInstallation Match(string path)
            {
                var rhino = FromExecutable(path);
                return rhino?.Major == major ? rhino : null;
            }

            try
            {
                using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var key = root.OpenSubKey($@"SOFTWARE\McNeel\Rhinoceros\{major}.0\Install"))
                {
                    var rhino = Match(key?.GetValue("ExePath") as string);
                    if (rhino != null) return rhino;
                    if (key?.GetValue("Path") is string folder && !string.IsNullOrWhiteSpace(folder))
                    {
                        rhino = Match(Path.Combine(folder, "Rhino.exe"));
                        if (rhino != null) return rhino;
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is UnauthorizedAccessException || e is System.Security.SecurityException)
            {
                // A stale or inaccessible registry entry shouldn't hide another installation.
            }
            return Match(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), $"Rhino {major}", "System", "Rhino.exe"));
        }

        public static RhinoInstallation FromExecutable(string path)
        {
            if (!File.Exists(path) || !Path.GetFileName(path).Equals("Rhino.exe", StringComparison.OrdinalIgnoreCase)) return null;
            try
            {
                int major = FileVersionInfo.GetVersionInfo(path).FileMajorPart;
                return major == 8 || major == 9 ? new RhinoInstallation(major, path) : null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.ComponentModel.Win32Exception)
            {
                return null;
            }
        }
    }
}
