using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
#if !MAC
using Microsoft.Win32;
#endif

namespace RhinoSketchingTool
{
    internal static class CodexCli
    {
        public const string InstallHint = "Crayon couldn't find a working Codex CLI. Run Crayon Setup to install the latest version or use Locate Codex in chat settings.";
        // Offline fallback for setup. Online installers also check the current stable release.
        public const string MinimumVersion = "0.177.1";

        public static string[] Find(string chosen)
        {
            if (string.IsNullOrWhiteSpace(chosen)) chosen = Environment.GetEnvironmentVariable("CRAYON_CODEX_PATH");
            // Locate Codex is an explicit override. Resume automatic selection if that file disappears.
            string[] manual = string.IsNullOrWhiteSpace(chosen) ? null : ClaudeCli.Command(chosen);
            return manual ?? FindLatest();
        }

        public static string[] FindLatest()
        {
#if MAC
            var comparer = StringComparer.Ordinal;
#else
            var comparer = StringComparer.OrdinalIgnoreCase;
#endif
            var commands = Candidates().Distinct(comparer).Select(ClaudeCli.Command).Where(c => c != null);
            string[] best = Newest(commands, Probe);
#if MAC
            // A shell profile can add custom paths. Only start a login shell as a last resort.
            if (best == null)
            {
                string found = MacProcess.OnPath("codex", MacProcess.ShellPath);
                if (found != null) best = Newest(new[] { new[] { found } }, Probe);
            }
#endif
            return best;
        }

        static readonly Regex VersionLine = new Regex(
            @"(?im)^[ \t]*(?:codex(?:-cli)?[ \t]+)?v?([0-9]+\.[0-9]+\.[0-9]+)(?:-([a-z0-9.-]+))?(?:\+[a-z0-9.-]+)?[ \t]*\r?$");

        static Version Parse(string output, out string preview)
        {
            Match match = VersionLine.Match(output ?? "");
            preview = match.Groups[2].Value;
            return Version.TryParse(match.Groups[1].Value, out Version version) ? version : null;
        }

        public static bool IsCompatible(string output, string minimum = MinimumVersion)
        {
            Version version = Parse(output, out string preview);
            return version != null && Version.TryParse(minimum, out Version floor) &&
                (version > floor || (version == floor && preview.Length == 0));
        }

        // Compare numerically, then prefer a stable release over a preview of that release.
        // Preserve search order for ties. Folder names and the editor version aren't CLI versions.
        internal static string[] Newest(IEnumerable<string[]> candidates, Func<string[], string> probe)
        {
            string[][] commands = candidates.ToArray();
            var versions = new Version[commands.Length];
            var previews = new string[commands.Length];
            Parallel.For(0, commands.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 },
                i => versions[i] = Parse(probe(commands[i]), out previews[i]));
            int best = -1;
            for (int i = 0; i < commands.Length; i++)
            {
                if (versions[i] == null) continue;
                if (best < 0 || versions[i] > versions[best] ||
                    (versions[i] == versions[best] && ComparePreview(previews[i], previews[best]) > 0)) best = i;
            }
            return best < 0 ? null : commands[best];
        }

        static int ComparePreview(string a, string b)
        {
            if (a == b) return 0;
            if (a.Length == 0) return 1;
            if (b.Length == 0) return -1;
            string[] left = a.Split('.'), right = b.Split('.');
            for (int i = 0; i < Math.Min(left.Length, right.Length); i++)
            {
                int order = int.TryParse(left[i], out int x) && int.TryParse(right[i], out int y)
                    ? x.CompareTo(y) : string.CompareOrdinal(left[i], right[i]);
                if (order != 0) return order;
            }
            return left.Length.CompareTo(right.Length);
        }

        static string Probe(string[] command)
        {
            try
            {
                var info = new ProcessStartInfo(command[0])
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                };
                var args = command.Skip(1).Concat(new[] { "--version" });
#if MAC
                MacProcess.Configure(info, args);
#else
                info.Arguments = string.Join(" ", args.Select(ClaudeCli.Quote));
#endif
                using (Process process = Process.Start(info))
                {
                    process.StandardInput.Close();
                    var output = process.StandardOutput.ReadToEndAsync();
                    var errors = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(5000))
                    {
                        ChildProcess.Stop(process);
                        return null;
                    }
                    return process.ExitCode == 0 && Task.WaitAll(new Task[] { output, errors }, 1000)
                        ? output.Result : null;
                }
            }
            catch (Exception) { return null; } // Broken shim, wrong architecture or no execute permission.
        }

        static List<string> Candidates()
        {
            var paths = new List<string>();
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
#if MAC
            const string file = "codex";
            foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':'))
                if (folder.StartsWith("/", StringComparison.Ordinal)) paths.Add(Path.Combine(folder, file));
            foreach (string folder in MacProcess.ProgramFolders()) paths.Add(Path.Combine(folder, file));
            paths.Add("/Applications/Codex.app/Contents/Resources/codex");
            paths.Add(Path.Combine(home, "Applications/Codex.app/Contents/Resources/codex"));
            bool silicon = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64;
            string[] builds = silicon ? new[] { "macos-aarch64", "darwin-arm64", "macos-x86_64", "darwin-x64" } : new[] { "macos-x86_64", "darwin-x64" };
#else
            const string file = "codex.exe";
            var searches = new List<string> { Environment.GetEnvironmentVariable("PATH") ?? "" };
            try
            {
                using (var user = Registry.CurrentUser.OpenSubKey("Environment")) searches.Add(user?.GetValue("Path") as string ?? "");
                using (var machine = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment")) searches.Add(machine?.GetValue("Path") as string ?? "");
            }
            catch (Exception) { }
            foreach (string search in searches)
                foreach (string part in search.Split(Path.PathSeparator))
                {
                    string folder = Environment.ExpandEnvironmentVariables(part.Trim().Trim('"'));
                    if (!Regex.IsMatch(folder, @"^[A-Za-z]:[\\/]")) continue;
                    try
                    {
                        paths.Add(Path.Combine(folder, file));
                        paths.Add(Path.Combine(folder, "codex.cmd"));
                    }
                    catch (ArgumentException) { }
                }
            paths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "codex.cmd"));
            paths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "OpenAI", "Codex", "bin", file));
            paths.Add(Path.Combine(home, ".local", "bin", file));
            string[] builds = { "windows-x86_64", "windows-aarch64" };
#endif
            foreach (string root in new[] { Path.Combine(home, ".codex"), Environment.GetEnvironmentVariable("CODEX_HOME") })
            {
                if (string.IsNullOrWhiteSpace(root) || !Path.IsPathRooted(root)) continue;
                paths.Add(Path.Combine(root, "bin", file));
                paths.Add(Path.Combine(root, "packages", "standalone", "current", "bin", file));
            }
            string install = Environment.GetEnvironmentVariable("CODEX_INSTALL_DIR");
            if (!string.IsNullOrWhiteSpace(install) && Path.IsPathRooted(install))
                paths.Add(Path.Combine(install, file));
            foreach (string editor in new[] { ".vscode", ".vscode-insiders", ".cursor", ".windsurf" })
            {
                try
                {
                    string extensions = Path.Combine(home, editor, "extensions");
                    if (!Directory.Exists(extensions)) continue;
                    foreach (string extension in Directory.GetDirectories(extensions, "openai.chatgpt-*").OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase))
                        foreach (string build in builds) paths.Add(Path.Combine(extension, "bin", build, file));
                }
                catch (Exception) { }
            }
            return paths;
        }
    }
}
