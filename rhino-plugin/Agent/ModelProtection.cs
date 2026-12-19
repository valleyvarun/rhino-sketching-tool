using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using JsonMap = System.Collections.Generic.Dictionary<string, object>;

namespace RhinoSketchingTool
{
    /// <summary>Shared rules for new and resumed Codex and Claude sessions.</summary>
    internal static class ModelProtection
    {
        internal const string Guide =
            "Edit only the live Rhino document through crayon_rhino. Keep edits undoable and leave saving to the user in Rhino. " +
            "Never save, SaveAs, export over, open, reload, switch, close or replace the model. Never access the live .3dm on disk, " +
            "hold file handles, change permissions or read-only flags, or touch .rhl lock files. These rules also apply to shell commands, " +
            "Rhino macros, Python and C# scripts. Use the Crayon workspace for temporary files. If the document is read-only or " +
            "the connection fails, stop editing and tell the user. Never work around a lock or open another Rhino session. ";

        internal const string BlockedMessage = "Crayon blocked a document file operation. Leave edits in the open model and let the user save in Rhino.";
        internal const string ClaudePrefix = "mcp__" + McpConfiguration.ServerName + "__";
        internal static readonly string[] DocumentTools = { "save_doc", "open_doc", "close_doc", "new_doc" };

        internal static IEnumerable<string> ClaudeTools(string url)
        {
            if (!string.IsNullOrEmpty(url))
                foreach (string name in DocumentTools) yield return ClaudePrefix + name;
        }

        // Check recognizable file operations on approvals that reach the panel,
        // even after an earlier approval. Arbitrary scripts are not sandboxed by this check.
        const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        const string DocumentCommand = @"[\s!_\-]*(?:Save|SaveAs|SaveACopy|Open|New|Revert|Close|Exit)\b";
        const string FileCommands = @"(?:^|[\r\n!]|\b_?Enter\s+)" + DocumentCommand;
        const string ScriptCalls = @"\.\s*(?:SaveAs|Write3dmFile|WriteFile|OpenDocument|OpenHeadless|CreateHeadless|SaveDocument)\s*\(" +
            @"|(?:doc|__rhino_doc__|ActiveDoc|document)\s*\.\s*Save\s*\(" +
            @"|(?:Command|RunScript)\s*\(\s*[@ru]*[""']" + DocumentCommand +
            @"|\.rhl\b|\.IsReadOnly\s*=(?!=)";

        internal static bool Blocks(string name, JsonMap input)
        {
            foreach (string tool in DocumentTools)
                if (string.Equals(name, tool, StringComparison.OrdinalIgnoreCase)) return true;
            return Regex.IsMatch(Json.Text(input.At("command")), FileCommands, Options)
                || Regex.IsMatch(Json.Text(input.At("script")), ScriptCalls, Options)
                || Regex.IsMatch(Json.Text(input.At("code")), ScriptCalls, Options)
                || Regex.IsMatch(Json.Text(input.At("python_code")), ScriptCalls, Options);
        }
    }
}
