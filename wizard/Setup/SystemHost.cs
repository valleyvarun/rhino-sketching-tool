using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using RhinoSketchingTool;

namespace CrayonSetup
{
    internal sealed class SystemHost : ISetupHost, IDisposable
    {
        public readonly string Rhino;
        public readonly string Work;
        public readonly string Log;
        readonly CrayonPackage package;
        string Yak => Path.Combine(Path.GetDirectoryName(Rhino), "Yak.exe");
        internal static (string Version, string Hash) PackageInfo => ParsePackageInfo(ResourceText("package-info.txt"));
        internal static (string Version, string Hash) ParsePackageInfo(string text)
        {
            var setup = typeof(SystemHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            using (var reader = new StringReader(text))
            {
                string version = reader.ReadLine(), hash = reader.ReadLine();
                if (string.IsNullOrWhiteSpace(version) || version != setup?.InformationalVersion ||
                    !System.Text.RegularExpressions.Regex.IsMatch(hash ?? "", @"\A[0-9A-F]{64}\z"))
                    throw new InvalidOperationException("The bundled package details do not match Crayon Setup. Download the latest installer.");
                return (version, hash);
            }
        }
        public SystemHost(string rhino)
        {
            // Reject a stale payload before setup can install any dependencies.
            var info = PackageInfo;
            Rhino = rhino;
            Work = Path.Combine(Path.GetTempPath(), "CrayonSetup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Work);
            string logRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Crayon", "Setup", "Logs");
            Directory.CreateDirectory(logRoot);
            Log = Path.Combine(logRoot, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".log");
            string packageRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "McNeel", "Rhinoceros", "packages", "8.0");
            package = new CrayonPackage(packageRoot, CrayonPackage.Rhino8, info.Version, info.Hash, text => File.AppendAllText(Log, text + "\r\n"));
        }
        public static string FindRhino()
        {
            using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = baseKey.OpenSubKey(@"SOFTWARE\McNeel\Rhinoceros\8.0\Install"))
            {
                var path = key?.GetValue("ExePath") as string;
                if (ValidRhino(path)) return path;
                var folder = key?.GetValue("Path") as string;
                if (folder != null && ValidRhino(Path.Combine(folder, "Rhino.exe"))) return Path.Combine(folder, "Rhino.exe");
            }
            string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Rhino 8", "System", "Rhino.exe");
            return ValidRhino(fallback) ? fallback : null;
        }
        public static bool ValidRhino(string path)
        {
            return !string.IsNullOrEmpty(path) && File.Exists(path) && Path.GetFileName(path).Equals("Rhino.exe", StringComparison.OrdinalIgnoreCase)
                && FileVersionInfo.GetVersionInfo(path).FileMajorPart == 8 && File.Exists(Path.Combine(Path.GetDirectoryName(path), "Yak.exe"));
        }
        public bool RhinoRunning
        {
            get { var all = Process.GetProcessesByName("Rhino"); try { return all.Length > 0; } finally { foreach (var p in all) p.Dispose(); } }
        }
        // Rhino goes on running for up to a minute after its last window has closed.
        public bool RhinoClosing
        {
            get
            {
                var all = Process.GetProcessesByName("Rhino");
                try { return all.Length > 0 && all.All(p => { try { return p.MainWindowHandle == IntPtr.Zero; } catch (InvalidOperationException) { return true; } }); }
                finally { foreach (var p in all) p.Dispose(); }
            }
        }
        public static string[] AgentCommand(string provider) => provider == "claude" ? ClaudeCli.Find("") : CodexCli.FindLatest();
        public static bool HasWebView()
        {
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            using (var root = RegistryKey.OpenBaseKey(hive, view))
            using (var clients = root.OpenSubKey(@"SOFTWARE\Microsoft\EdgeUpdate\Clients"))
            {
                if (clients == null) continue;
                foreach (string name in clients.GetSubKeyNames())
                using (var key = clients.OpenSubKey(name))
                    if ((key?.GetValue("name") as string ?? "").IndexOf("WebView2", StringComparison.OrdinalIgnoreCase) >= 0
                        && Version.TryParse(key.GetValue("pv") as string, out Version v) && v.Major > 0) return true;
            }
            return false;
        }
        public async Task EnsureWebView(CancellationToken token)
        {
            if (HasWebView()) return;
            string file = Path.Combine(Work, "MicrosoftEdgeWebview2Setup.exe");
            await Download("https://go.microsoft.com/fwlink/p/?LinkId=2124703", file, token);
            // Verify the downloaded bootstrapper's Authenticode signature before execution.
            string verify = "$s=Get-AuthenticodeSignature -LiteralPath '" + file.Replace("'", "''") + "'; if($s.Status -ne 'Valid' -or $s.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation'){exit 1}";
            await Run(new[] { PowerShell, "-NoProfile", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(verify)) }, token);
            await Run(new[] { file, "/silent", "/install" }, token);
            if (!HasWebView()) throw new InvalidOperationException("WebView2 could not be verified. Restart Windows if an update is pending, then retry setup.");
        }
        public async Task EnsureMcp(CancellationToken token)
        {
            string installed = await Run(new[] { Yak, "list" }, token);
            if (!HasPackage(installed, "Rhino-MCP-Platform", new Version(0,4,0)))
                await Run(new[] { Yak, "install", "--source=https://yak.rhino3d.com", "Rhino-MCP-Platform" }, token);
            if (!HasPackage(await Run(new[] { Yak, "list" }, token), "Rhino-MCP-Platform", new Version(0,4,0)))
                throw new InvalidOperationException("RhinoMCP was not installed successfully. Check your internet connection and retry.");
        }
        internal static bool HasPackage(string list, string name, Version minimum)
        {
            var match = System.Text.RegularExpressions.Regex.Match(list, @"(?im)^" + System.Text.RegularExpressions.Regex.Escape(name) + @"\s+\((\d+\.\d+\.\d+)(?:[^)]*)\)");
            return match.Success && Version.TryParse(match.Groups[1].Value, out Version v) && v >= minimum;
        }
        static string PowerShell => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        public async Task EnsureAgent(string provider, CancellationToken token)
        {
            async Task Install()
            {
                string script = Path.Combine(Work, provider + "-install.ps1");
                await Download(provider == "claude" ? "https://claude.ai/install.ps1" : "https://chatgpt.com/codex/install.ps1", script, token);
                var args = new[] { PowerShell, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script };
                if (provider == "codex") args = args.Concat(new[] { "-Release", "latest" }).ToArray();
                await Run(args, token);
            }
            if (provider == "codex")
            {
                await EnsureCodex(() => CodexVersion(token), () => CodexRelease(token), Install,
                    message => File.AppendAllText(Log, message + "\r\n"), token);
                return;
            }
            string[] command = AgentCommand(provider);
            if (command == null)
            {
                await Install();
                command = AgentCommand(provider);
            }
            if (command == null) throw new InvalidOperationException("The " + provider + " installation could not be found. Retry setup after checking your internet connection.");
            await Run(command.Concat(new[] { "--version" }).ToArray(), token);
        }

        async Task<string> CodexVersion(CancellationToken token)
        {
            // Discovery can run several candidate executables. Keep it off the wizard's UI thread.
            string[] command = await Task.Run(() => AgentCommand("codex"), token);
            if (command == null) return null;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                try { return await Run(command.Concat(new[] { "--version" }).ToArray(), timeout.Token); }
                catch (Exception e) when (!token.IsCancellationRequested &&
                    (e is InvalidOperationException || e is System.ComponentModel.Win32Exception || e is OperationCanceledException))
                {
                    File.AppendAllText(Log, "Codex version check failed. " + e.Message + "\r\n");
                    return null;
                }
            }
        }

        static async Task<string> CodexRelease(CancellationToken token)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            using (var handler = new HttpClientHandler { AllowAutoRedirect = false, DefaultProxyCredentials = CredentialCache.DefaultCredentials })
            using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = 65536 })
            using (var response = await client.GetAsync("https://registry.npmjs.org/@openai%2fcodex/latest", token))
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync();
            }
        }

        internal static async Task EnsureCodex(Func<Task<string>> probe, Func<Task<string>> release, Func<Task> install,
            Action<string> log, CancellationToken token)
        {
            string installed = await probe();
            string required = CodexCli.MinimumVersion;
            // npm supplies a comparison only. The official installer downloads the release.
            try
            {
                var metadata = new JavaScriptSerializer().DeserializeObject(await release()) as Dictionary<string, object>;
                if (metadata == null || !metadata.TryGetValue("version", out object value) || !(value is string latest) ||
                    !System.Text.RegularExpressions.Regex.IsMatch(latest, @"\A[0-9]+\.[0-9]+\.[0-9]+\z") || !Version.TryParse(latest, out _))
                    throw new InvalidDataException("Invalid Codex release metadata.");
                if (CodexCli.IsCompatible(latest)) required = latest;
            }
            catch (Exception e) when (!token.IsCancellationRequested &&
                (e is HttpRequestException || e is IOException || e is InvalidDataException || e is OperationCanceledException ||
                 e is ArgumentException || e is InvalidOperationException))
            {
                log("Could not check the latest Codex release. Checking against the supported minimum. " + e.Message);
            }

            token.ThrowIfCancellationRequested();
            if (CodexCli.IsCompatible(installed, required)) return;
            log("Installing the latest Codex CLI. Required version " + required + " or later.");
            try { await install(); }
            catch (Exception e) when (!token.IsCancellationRequested &&
                (e is HttpRequestException || e is IOException || e is InvalidOperationException ||
                 e is System.ComponentModel.Win32Exception || e is OperationCanceledException))
            {
                string error = "Setup could not install the latest Codex CLI. Check your connection and click Retry.";
                log(error + " " + e.Message);
                throw new InvalidOperationException(error, e);
            }
            string updated = await probe();
            if (updated == null || !CodexCli.IsCompatible(updated, required))
            {
                string error = "Setup could not verify Codex CLI " + required + " or later. Update Codex CLI and click Retry.";
                log(error);
                throw new InvalidOperationException(error);
            }
        }
        // Whatever Crayon is already there is replaced; see CrayonPackage. Off the window's thread.
        public Task InstallPlugin(CancellationToken token) => Task.Run(() =>
        {
            try { package.Install(() => Resource("plugin.yak")); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.Security.SecurityException)
            {
                File.AppendAllText(Log, e + "\r\n");
                throw new InvalidOperationException("Crayon could not be put in Rhino's package folder. Close Rhino and anything else using Crayon's files, then click Retry. Details: " + Log, e);
            }
        });
        public void VerifyPlugin() => package.Verify();
        internal static string Hash(string path) => CrayonPackage.Hash(path);
        internal static Stream Resource(string name) => Assembly.GetExecutingAssembly().GetManifestResourceStream("CrayonSetup." + name) ?? throw new InvalidOperationException("Setup is missing " + name + ". Download it again.");
        internal static string ResourceText(string name) { using (var s = Resource(name)) using (var r = new StreamReader(s)) return r.ReadToEnd(); }
        async Task Download(string url, string destination, CancellationToken token)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            using (var handler = new HttpClientHandler { DefaultProxyCredentials = CredentialCache.DefaultCredentials })
            using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(8) })
            using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                if (response.RequestMessage.RequestUri.Scheme != "https") throw new InvalidOperationException("The download did not use a secure connection.");
                using (var input = await response.Content.ReadAsStreamAsync())
                using (var output = File.Create(destination)) await input.CopyToAsync(output, 81920, token);
            }
        }
        public async Task<string> Run(string[] command, CancellationToken token)
        {
            var start = new ProcessStartInfo(command[0], string.Join(" ", command.Skip(1).Select(ClaudeCli.Quote)))
            { WorkingDirectory = Work, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (var process = new Process { StartInfo = start })
            {
                timeout.CancelAfter(TimeSpan.FromMinutes(15));
                process.Start(); process.StandardInput.Close();
                using (timeout.Token.Register(() => ChildProcess.Stop(process)))
                {
                    Task<string> stdout = process.StandardOutput.ReadToEndAsync(), stderr = process.StandardError.ReadToEndAsync();
                    await Task.Run(() => process.WaitForExit());
                    string result = await stdout, error = await stderr;
                    timeout.Token.ThrowIfCancellationRequested();
                    File.AppendAllText(Log, Path.GetFileName(command[0]) + " (exit " + process.ExitCode + ")\r\n" + result + error + "\r\n");
                    if (process.ExitCode != 0) throw new InvalidOperationException(Path.GetFileName(command[0]) + " did not finish successfully. Check your connection and retry. Details: " + Log);
                    return result + error;
                }
            }
        }
        public void Dispose()
        {
            // Only this process's unique temporary directory, never the installed packages.
            try { if (Directory.Exists(Work)) Directory.Delete(Work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
