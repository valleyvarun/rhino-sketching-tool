using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CrayonSetup;
using RhinoSketchingTool;

// Exercise the real update decision without running processes or contacting the registry.
static class CodexInstallTests
{
    const string Minimum = "codex-cli " + CodexCli.MinimumVersion;
    const string Newer = "codex-cli 99.0.0";
    const string Metadata = "{\"version\":\"99.0.0\"}";

    sealed class Scenario
    {
        public string Installed, AfterInstall = Newer, Registry = Metadata;
        public int Probes, Queries, Installs;
        public bool FailInstall;
        public readonly List<string> Log = new List<string>();

        public Task Run() => SystemHost.EnsureCodex(
            () => { Probes++; return Task.FromResult(Installs == 0 ? Installed : AfterInstall); },
            () => { Queries++; return Task.FromResult(Registry ?? throw new IOException("offline")); },
            () => { Installs++; if (FailInstall) throw new IOException("download failed"); return Task.CompletedTask; },
            Log.Add, CancellationToken.None);
    }

    public static async Task Run(Action<bool, string> check)
    {
        var current = new Scenario { Installed = Newer };
        await current.Run();
        check(current.Probes == 1 && current.Queries == 1 && current.Installs == 0, "An up-to-date Codex CLI is reused");

        foreach (string existing in new[] { null, "codex-cli 0.157.0", "unknown version" })
        {
            var missing = new Scenario { Installed = existing };
            await missing.Run();
            check(missing.Probes == 2 && missing.Queries == 1 && missing.Installs == 1,
                "Setup installs and verifies Codex CLI when it finds " + (existing ?? "no executable"));
        }

        foreach (string metadata in new[] { null, "{}", "{\"version\":\"99.0.0-alpha.1\"}" })
        {
            var offline = new Scenario { Installed = Minimum, Registry = metadata };
            await offline.Run();
            check(offline.Installs == 0 && offline.Log.Count > 0, "Compatible Codex works without stable metadata (" + (metadata ?? "offline") + ")");
        }

        var update = new Scenario { Installed = Minimum };
        await update.Run();
        check(update.Queries == 1 && update.Installs == 1 && update.Probes == 2, "A newer stable Codex triggers an update and fresh discovery");

        var failed = new Scenario { Installed = Minimum, FailInstall = true };
        bool stopped = false;
        try { await failed.Run(); } catch (InvalidOperationException) { stopped = true; }
        check(stopped && failed.Log.Exists(line => line.Contains("download failed")), "A failed Codex update stops setup and records the cause");

        foreach (var stale in new[] { new Scenario { Installed = Minimum, AfterInstall = Minimum },
                                      new Scenario { Installed = "codex-cli 0.157.0", AfterInstall = Minimum },
                                      new Scenario { Installed = null, AfterInstall = "codex-cli 0.157.0" } })
        {
            bool refused = false;
            try { await stale.Run(); } catch (InvalidOperationException) { refused = true; }
            check(refused && stale.Installs == 1 && stale.Probes == 2, "Setup rejects an installer that leaves Codex at " + stale.AfterInstall);
        }
    }
}
