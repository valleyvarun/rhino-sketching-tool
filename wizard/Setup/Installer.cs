using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CrayonSetup
{
    internal sealed class SetupOptions
    {
        public RhinoInstallation[] Targets { get; }
        public bool Claude = true, Codex = true;
        public SetupOptions(params RhinoInstallation[] targets) { Targets = targets.ToArray(); }
    }
    internal interface ISetupHost
    {
        bool RhinoRunning { get; }
        /// <summary>Rhino's windows are gone but its process has not ended yet.</summary>
        bool RhinoClosing { get; }
        Task EnsureWebView(CancellationToken token);
        Task EnsureMcp(RhinoInstallation rhino, CancellationToken token);
        Task EnsureAgent(string provider, CancellationToken token);
        Task InstallPlugin(RhinoInstallation rhino, CancellationToken token);
        void VerifyPlugin(RhinoInstallation rhino);
    }
    internal sealed class Installer
    {
        readonly ISetupHost host;
        /// <summary>How long to wait for a Rhino that is already closing, and how often to look.</summary>
        internal TimeSpan ClosingWait = TimeSpan.FromMinutes(2), ClosingPoll = TimeSpan.FromMilliseconds(500);
        public Installer(ISetupHost host) { this.host = host; }
        public async Task Install(SetupOptions options, Action<int, string> progress, CancellationToken token)
        {
            if (options.Targets.Length == 0) throw new InvalidOperationException("Select at least one Rhino version to install Crayon.");
            await RequireRhinoClosed(2, progress, token);
            progress(8, "Preparing the Crayon interface");
            await host.EnsureWebView(token);
            int percent = 25;
            foreach (var rhino in options.Targets)
            {
                progress(percent, $"Connecting Rhino {rhino.Major} to your agents");
                await host.EnsureMcp(rhino, token);
                percent += 10;
            }
            if (options.Claude) { progress(45, "Setting up Claude Code"); await host.EnsureAgent("claude", token); }
            if (options.Codex) { progress(65, "Setting up Codex"); await host.EnsureAgent("codex", token); }
            percent = 85;
            foreach (var rhino in options.Targets)
            {
                token.ThrowIfCancellationRequested();
                await RequireRhinoClosed(percent, progress, token); // It may have been opened during a download.
                progress(percent, $"Installing Crayon in Rhino {rhino.Major}");
                // Finish replacing and verifying each package before moving on.
                await host.InstallPlugin(rhino, CancellationToken.None);
                host.VerifyPlugin(rhino);
                percent += 7;
            }
            progress(100, "Crayon is installed");
        }
        async Task RequireRhinoClosed(int percent, Action<int, string> progress, CancellationToken token)
        {
            // Someone who closes Rhino and starts setup straight away should not be told to close Rhino.
            if (host.RhinoRunning && host.RhinoClosing)
            {
                progress(percent, "Waiting for Rhino to finish closing");
                var until = DateTime.UtcNow + ClosingWait;
                while (host.RhinoRunning && host.RhinoClosing && DateTime.UtcNow < until) await Task.Delay(ClosingPoll, token);
            }
            if (host.RhinoRunning) throw new InvalidOperationException("Save your work and close Rhino, then click Retry. Setup will never close your models for you.");
        }
    }
}
