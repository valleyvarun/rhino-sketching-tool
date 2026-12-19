using System;
using System.Linq;
using RhinoSketchingTool;

static class CodexCliTests
{
    public static void Run(Action<bool, string> check)
    {
        string[] Select(params string[] versions) => CodexCli.Newest(
            versions.Select((v, i) => new[] { i.ToString() }), cmd => versions[int.Parse(cmd[0])]);

        check(Select("codex-cli 0.157.0", "codex-cli 0.179.0")[0] == "1",
            "An older Codex on PATH cannot shadow a current standalone install");
        check(Select("codex-cli 0.179.0-alpha.5.1", "codex-cli 0.179.0")[0] == "1",
            "Stable Codex wins over an editor preview with the same version");
        check(Select("codex-cli 0.179.0-alpha.9", "codex-cli 0.179.0-alpha.10")[0] == "1",
            "Preview numbers are compared numerically");
        check(Select("codex-cli 0.99.0", "codex-cli 0.100.0", "codex-cli 0.100.0")[0] == "1",
            "Numeric CLI versions keep search order for ties");
        check(Select(null, "2.4.0 (Claude Code)", "warning\ncodex-cli 0.179.0\r\n")[0] == "2",
            "A broken or unrelated CLI cannot win version detection");
        check(Select(null, "command failed", "codex-cli unknown") == null,
            "No working CLI triggers setup");
        check(CodexCli.IsCompatible("codex-cli " + CodexCli.MinimumVersion) &&
              !CodexCli.IsCompatible("codex-cli " + CodexCli.MinimumVersion + "-alpha.1") &&
              CodexCli.IsCompatible("codex-cli 0.179.0-alpha.1") &&
              !CodexCli.IsCompatible("codex-cli 0.179.0-alpha.1", "0.179.0") &&
              !CodexCli.IsCompatible("codex-cli 0.157.0") && !CodexCli.IsCompatible("node 99.0.0"),
            "The offline minimum and current stable floors reject earlier versions and previews of the floor");
    }
}
