using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using RhinoSketchingTool;

internal static class Program
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }

    static void Until(IChatSession session, Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(8);
        do { session.Poll(); if (condition()) return; Thread.Sleep(15); } while (DateTime.UtcNow < deadline);
        throw new Exception("Timed out: " + session.Status + " / " + string.Join("; ", session.Transcript.Entries.OfType<Notice>().Select(n => n.Text)));
    }

    static void CheckInstructions(string instructions, string provider)
    {
        Check(instructions.Contains("outside your working folder") && instructions.Contains("Keep the active Rhino model writable.")
            && !instructions.Contains("Edit only the live Rhino document"), provider + " can work outside the project while protecting the active model");
    }

    static void CheckFullAccess(string folder, string method)
    {
        var thread = Json.Map(Json.Parse(File.ReadAllText(Path.Combine(folder, "thread-request.json"))));
        var turn = Json.Map(Json.Parse(File.ReadAllText(Path.Combine(folder, "codex-request.json"))));
        var policy = Json.Map(Json.Map(turn.At("params")).At("sandboxPolicy"));
        Check(Json.Text(thread.At("method")) == method && Json.Text(Json.Map(thread.At("params")).At("sandbox")) == "danger-full-access"
            && policy.Count == 1 && Json.Text(policy.At("type")) == "dangerFullAccess", "Codex full access applies to " + method + " and the turn");
    }

    static void CheckFolderAccess(CodexSession codex, string folder)
    {
        string target = Path.Combine(Path.GetDirectoryName(folder), "Game project", "gltf");
        foreach (string decision in new[] { "deny", "allow", "always" })
        {
            codex.Send("Folder access fixture" + (decision == "always" ? " legacy" : ""));
            Until(codex, () => codex.Transcript.Pending);
            var ask = codex.Transcript.Entries.OfType<Approval>().Single(a => a.Status == "pending");
            Check(ask.ForTurn && ask.Description.Contains(target), "Codex shows the requested folder and offers turn access before " + decision);
            codex.Answer(ask.RequestId, decision);
            Until(codex, () => codex.Status == "idle");
            var record = Json.Map(Json.Parse(File.ReadAllText(Path.Combine(folder, "permissions-response.json"))));
            var result = Json.Map(record.At("result"));
            Check(Json.Text(result.At("scope")) == (decision == "always" ? "session" : "turn")
                && result.At("permissions") is Dictionary<string, object> granted && (decision == "deny" ? granted.Count == 0
                    : granted.Count == 1 && Json.Write(granted.At("fileSystem")) == Json.Write(record.At("requested"))),
                "Codex returns the chosen folder permission and scope for " + decision);
        }
    }

    static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--live-mcp") return LiveMcp.Run(args[1]);
        if (args.Length != 2) { Console.Error.WriteLine("Usage: ChatProtocol.exe <node.exe> <mock-cli.js>"); return 2; }
        string folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1])), "bin", "fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string picture = Path.Combine(folder, "reference image.png"), document = Path.Combine(folder, "notes.txt");
        File.WriteAllBytes(picture, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jB1sAAAAASUVORK5CYII="));
        File.WriteAllText(document, "Reference notes");
        var files = new List<ChatAttachment> { new ChatAttachment(picture), new ChatAttachment(document) };
        const string endpoint = "http://localhost:10542/agent";
        string chosenEffort = "high", codexMode = "default";
        Func<string, Launch> launch = provider => new Launch { Command = new[] { args[0], Path.GetFullPath(args[1]), provider }, Folder = folder, McpUrl = endpoint, Effort = chosenEffort };
        var codex = new CodexSession(() => new Launch
        {
            DiscoverCommand = () => launch("codex").Command, Folder = folder, McpUrl = endpoint, Effort = chosenEffort, Mode = codexMode
        });
        var claude = new ChatSession(() => launch("claude"));
        int codexCompleted = 0, claudeCompleted = 0;
        codex.TurnCompleted += success => { if (success) codexCompleted++; };
        claude.TurnCompleted += success => { if (success) claudeCompleted++; };
        Process codexWorker = null, claudeWorker = null;
        try
        {
#if MAC
            CheckMacLaunch(folder);
#endif
            AgentProcessTests.Run(Check);
            codex.Warm();
            Until(codex, () => codex.Account.SignedIn == true && codex.Models.Count > 1);
            codexWorker = Process.GetProcessById(int.Parse(File.ReadAllText(Path.Combine(folder, "codex-child.pid"))));
            Check(codex.Models.Select(model => model.Value).SequenceEqual(new[] { "default", "fixture-first", "fixture-model" }), "Codex discovers all pages in order without duplicate or hidden models");
            Check(EffortLevels.Model(codex.Models, "", "").Efforts.Contains("ultra"), "Codex effort choices follow discovered model capabilities");
            var codexArgs = Json.List(Json.Parse(File.ReadAllText(Path.Combine(folder, "codex-arguments.json")))).Select(Json.Text).ToList();
            Check(codexArgs.Contains("-c") && codexArgs.Any(a => a.StartsWith("mcp_servers.crayon_rhino=") && a.Contains(endpoint)), "Codex receives document-specific MCP config as a single argument");
            Check(!codexArgs.Any(a => a.Contains("disabled_tools=")), "Codex keeps Rhino document tools available");
            Check(codex.Send("Review this", files, "\nACTIVE_GROUP_CONTEXT"), "Codex accepts message and attachments");
            Check(!codex.Send("Duplicate"), "Codex blocks overlapping sends");
            Until(codex, () => codex.Transcript.Pending);
            Check(codex.Transcript.Entries.OfType<AssistantText>().Single().Text == "Codex fixture reply", "Codex streaming text");
            var wire = Json.Map(Json.Parse(File.ReadAllText(Path.Combine(folder, "codex-request.json"))));
            var started = Json.Map(Json.Map(Json.Parse(File.ReadAllText(Path.Combine(folder, "thread-request.json")))).At("params"));
            CheckInstructions(Json.Text(started.At("developerInstructions")), "Codex");
            Check(Json.Text(started.At("sandbox")) == "read-only" && Json.Text(started.At("approvalPolicy")) == "on-request"
                && Json.Text(Json.Map(Json.Map(wire.At("params")).At("sandboxPolicy")).At("type")) == "readOnly", "Codex asks before edits by default");
            var input = Json.List(Json.Map(wire.At("params")).At("input"));
            Check(Json.Text(Json.Map(wire.At("params")).At("effort")) == "high", "Codex sends chosen effort on the turn");
            Check(input.Select(Json.Map).Any(item => Json.Text(item.At("type")) == "localImage" && Json.Text(item.At("path")) == picture), "Codex image attachment payload");
            Check(Json.Text(Json.Map(input[0]).At("text")).Contains(document), "Codex document path reaches model");
            Check(Json.Text(Json.Map(input[0]).At("text")).Contains("ACTIVE_GROUP_CONTEXT") && !codex.Transcript.Entries.OfType<UserMessage>().Last().Text.Contains("ACTIVE_GROUP_CONTEXT"), "Codex receives scoped context without expanding user chat bubble");
            Approval approval = codex.Transcript.Entries.OfType<Approval>().Single();
            codex.Answer(approval.RequestId, "deny");
            Until(codex, () => codex.Status == "idle");
            var response = Json.Map(Json.Parse(File.ReadAllText(Path.Combine(folder, "approval-response.json"))));
            Check(Json.Text(Json.Map(response.At("result")).At("decision")) == "decline", "Codex denial round trip");
            Check(codex.Transcript.Entries.OfType<AssistantText>().Count() == 1, "Codex final message replaces stream without duplicates");
            Check(codexCompleted == 1, "Codex emits one completed-turn signal");
            Until(codex, () => codex.Models.Any(model => model.Value == "fixture-updated"));
            Check(codex.Models.Select(model => model.Value).SequenceEqual(new[] { "default", "fixture-updated", "fixture-model" }), "Codex refreshes models on account change and ignores superseded replies");
            chosenEffort = "";
            codex.SetEffort("default");
            codex.Close();
            Check(codex.Models.Count == 0 && codex.Account.SignedIn == null && codex.Model.Length == 0, "Closing Codex clears the previous CLI's model and account data");
            Check(codexWorker.WaitForExit(2000), "Codex closes its wrapper child process");
            codexMode = "acceptEdits";
            Check(codex.Send("Continue"), "Codex accepts a resumed turn");
            Until(codex, () => codex.Transcript.Pending);
            var resumed = Json.Map(Json.Parse(File.ReadAllText(Path.Combine(folder, "thread-request.json"))));
            Check(Json.Text(resumed.At("method")) == "thread/resume", "Codex resumes its own conversation after closing");
            var defaultWire = Json.Map(Json.Parse(File.ReadAllText(Path.Combine(folder, "codex-request.json"))));
            Check(Json.Text(Json.Map(resumed.At("params")).At("sandbox")) == "workspace-write"
                && Json.Text(Json.Map(resumed.At("params")).At("cwd")) == folder, "Codex resumes in the project folder with project edits enabled");
            Check(!Json.Map(defaultWire.At("params")).ContainsKey("model") && codex.Model == "fixture-model", "A configured model on a later page avoids fallback when resuming");
            Check(Json.Text(Json.Map(defaultWire.At("params")).At("effort")) == "medium", "Codex Default explicitly resets prior effort to model default");
            codex.Interrupt(); Until(codex, () => codex.Status == "idle");
            Until(codex, () => codex.Transcript.Entries.OfType<Notice>().Any(n => n.Text.Contains("incomplete model list")));
            Check(codex.Models.Count == 0, "A repeated cursor cannot publish a partial model list");
            Check(codex.Transcript.Entries.OfType<Approval>().All(a => a.Status != "pending"), "Codex stop clears pending approvals");
            chosenEffort = "high";
            claude.Warm(); Until(claude, () => claude.Account.SignedIn == true);
            var claudeArgs = Json.List(Json.Parse(File.ReadAllText(Path.Combine(folder, "claude-arguments.json")))).Select(Json.Text).ToList();
            int configAt = claudeArgs.IndexOf("--mcp-config");
            Check(!claudeArgs.Any(a => a.Contains("mcp__crayon_rhino__")), "Claude keeps Rhino document tools available");
            CheckInstructions(claudeArgs[claudeArgs.IndexOf("--append-system-prompt") + 1], "Claude");
            Check(claudeArgs.IndexOf("--effort") >= 0 && claudeArgs[claudeArgs.IndexOf("--effort") + 1] == "high", "Claude launches with chosen effort");
            Check(EffortLevels.Model(claude.Models, "", "").Efforts.SequenceEqual(new[] { "low", "medium", "high", "max" }) && EffortLevels.Model(claude.Models, "legacy", "").Efforts.Count == 0, "Claude effort choices respect model support");
            var mcpServers = Json.Map(Json.Map(Json.Parse(claudeArgs[configAt + 1])).At("mcpServers"));
            var server = Json.Map(mcpServers.At("crayon_rhino"));
            Check(configAt >= 0 && Json.Text(server.At("url")) == endpoint && Json.Text(server.At("type")) == "http", "Claude receives valid HTTP MCP config without shell quoting corruption");
            Check(!McpConfiguration.ClaudeArguments("").Any() && !McpConfiguration.CodexArguments("").Any(), "Missing dependency launches neither agent with a broken MCP entry");
            claudeWorker = Process.GetProcessById(int.Parse(File.ReadAllText(Path.Combine(folder, "claude-child.pid"))));
            Check(claude.Send("Review this", files, "\nACTIVE_GROUP_CONTEXT"), "Claude accepts attachments");
            Until(claude, () => claude.Status == "idle");
            var claudeWire = Json.Map(Json.Parse(File.ReadAllText(Path.Combine(folder, "claude-request.json"))));
            var content = Json.List(Json.Map(claudeWire.At("message")).At("content"));
            Check(content.Select(Json.Map).Any(item => Json.Text(item.At("type")) == "image" && Json.Text(Json.Map(item.At("source")).At("data")) == Convert.ToBase64String(File.ReadAllBytes(picture))), "Claude sends actual image bytes");
            Check(content.Select(Json.Map).Any(item => Json.Text(item.At("text")).Contains(document)), "Claude document path reaches model");
            Check(content.Select(Json.Map).Any(item => Json.Text(item.At("text")).Contains("ACTIVE_GROUP_CONTEXT")) && !claude.Transcript.Entries.OfType<UserMessage>().Last().Text.Contains("ACTIVE_GROUP_CONTEXT"), "Claude receives scoped context without expanding user chat bubble");
            Check(claudeCompleted == 1 && codexCompleted == 1, "Completed-turn signals exclude interruptions");
            Check(claude.Transcript.Entries.OfType<AssistantText>().Single().Text == "Claude fixture reply", "Claude streaming protocol preserved");
            chosenEffort = "low";
            claude.SetEffort("low");
            Check(claudeWorker.WaitForExit(2000), "Claude closes its wrapper child process");
            Check(claude.Send("Continue with less effort"), "Claude accepts turn after effort change");
            Until(claude, () => claude.Status == "idle");
            var resumedArgs = Json.List(Json.Parse(File.ReadAllText(Path.Combine(folder, "claude-arguments.json")))).Select(Json.Text).ToList();
            Check(resumedArgs[resumedArgs.IndexOf("--effort") + 1] == "low" && resumedArgs[resumedArgs.IndexOf("--resume") + 1] == "claude-session" && claude.Transcript.Entries.OfType<UserMessage>().Count() == 2, "Claude changes effort while preserving and resuming conversation");
            chosenEffort = "";
            claude.SetEffort("default");
            claude.Warm(); Until(claude, () => File.ReadAllText(Path.Combine(folder, "claude-arguments.json")).IndexOf("--effort") < 0);
            Check(!File.ReadAllText(Path.Combine(folder, "claude-arguments.json")).Contains("--effort"), "Claude Default removes explicit effort override");

            // History: a kept conversation is listed by its first message and continues through the provider's own id.
            ChatHistory.Folder = Path.Combine(folder, "history");
            var firstMessage = new Dictionary<string, object> { ["kind"] = "user", ["text"] = "Make the roof steeper\n\nAttached: notes.txt", ["time"] = 1.0 };
            var kept = new SavedChat
            {
                Id = ChatHistory.NewId(), Provider = "claude", SessionId = "claude-from-history",
                Title = ChatHistory.Title(new[] { firstMessage }), Updated = ChatHistory.Now,
                Entries = new List<Dictionary<string, object>> { firstMessage, new Dictionary<string, object> { ["kind"] = "text", ["text"] = "Done", ["streaming"] = false } },
            };
            ChatHistory.Save(kept);
            var listed = ChatHistory.List();
            Check(listed.Count == 1 && Json.Text(Json.Map(listed[0]).At("title")) == "Make the roof steeper" && Json.Text(Json.Map(listed[0]).At("id")) == kept.Id, "History lists a kept conversation by its first message");
            var reopened = ChatHistory.Load(kept.Id);
            Check(reopened != null && reopened.Provider == "claude" && reopened.SessionId == "claude-from-history" && reopened.Entries.Count == 2 && Json.Text(reopened.Entries[1].At("text")) == "Done", "History keeps the shown entries and the provider's own id");
            Check(ChatHistory.Load("..\\escape") == null, "History ids cannot name files outside its folder");
            claude.Resume(reopened.SessionId);
            Check(claude.Transcript.Entries.Count == 0 && claude.ConversationId == "claude-from-history" && claude.Status == "idle", "Resume opens an empty transcript on the saved conversation");
            Check(claude.Send("Continue from history"), "Claude accepts a message in a conversation reopened from History");
            Until(claude, () => claude.Status == "idle" && claude.Transcript.Entries.OfType<AssistantText>().Any());
            var historyArgs = Json.List(Json.Parse(File.ReadAllText(Path.Combine(folder, "claude-arguments.json")))).Select(Json.Text).ToList();
            Check(historyArgs.IndexOf("--resume") >= 0 && historyArgs[historyArgs.IndexOf("--resume") + 1] == "claude-from-history", "Claude continues a History conversation with --resume and its session id");
            Check(claude.Send("Save approval fixture"), "Claude receives a save request in a resumed chat");
            Until(claude, () => claude.Transcript.Pending);
            var python = claude.Transcript.Entries.OfType<Approval>().Single();
            Check(Json.Text(python.Input.At("script")) == "sc.doc.Save()", "Claude presents the requested Python save for approval");
            claude.Answer(python.RequestId, "allow");
            Until(claude, () => claude.Status == "idle");
            var claudeSave = Json.Map(Json.Parse(File.ReadAllText(Path.Combine(folder, "claude-save.json"))));
            Check(Json.Text(claudeSave.At("behavior")) == "allow" && !claude.Transcript.Pending, "Claude honors the user's save approval");
            claude.Close();
            File.Delete(picture);
            Check(!codex.Send("Missing image", files), "Deleted attachment is rejected before send");
            Check(codex.Transcript.Entries.OfType<UserMessage>().Count() == 2, "Rejected attachments do not create phantom user messages");
            codex.Reset();
            Check(codex.Transcript.Entries.Count == 0 && claude.Transcript.Entries.Count > 0, "Provider transcripts remain isolated");
            codexMode = "fullAccess";
            Check(codex.Send("MCP approval fixture"), "MCP fixture starts");
            Until(codex, () => codex.Transcript.Pending);
            CheckFullAccess(folder, "thread/start");
            var mcpApproval = codex.Transcript.Entries.OfType<Approval>().Single();
            Check(mcpApproval.ToolName == "Run Rhino Command" && mcpApproval.Description.Contains("_Box") && Json.Text(mcpApproval.Input.At("command")).StartsWith("_Box"), "MCP approval shows requested Rhino command using actual installed CLI metadata");
            codex.Answer(mcpApproval.RequestId, "deny");
            Until(codex, () => codex.Status == "idle");
            var denied = Json.Map(Json.Map(Json.Parse(File.ReadAllText(Path.Combine(folder,"mcp-approval-response.json")))).At("result"));
            Check(Json.Text(denied.At("action")) == "decline" && codex.Transcript.Entries.OfType<ToolCall>().Last().Result.Contains("rejected"), "MCP denial preserves actual error details");
            Check(!codex.Transcript.McpConnectionFailed, "User denial is not mistaken for a broken connection");
            codex.Send("MCP approval fixture"); Until(codex, () => codex.Transcript.Pending);
            codex.Answer(codex.Transcript.Entries.OfType<Approval>().Last().RequestId, "always");
            Until(codex, () => codex.Status == "idle");
            var accepted = Json.Map(Json.Map(Json.Parse(File.ReadAllText(Path.Combine(folder,"mcp-approval-response.json")))).At("result"));
            Check(Json.Text(accepted.At("action")) == "accept" && Json.Text(Json.Map(accepted.At("_meta")).At("persist")) == "session", "MCP allow-for-chat uses elicitation response and session-only persistence");
            Check(codex.Transcript.Entries.OfType<ToolCall>().Last().Result == "Box created", "Successful MCP results remain visible");
            codex.SetMode("acceptEdits");
            CheckFolderAccess(codex, folder);
            var project = Json.Map(Json.Parse(File.ReadAllText(Path.Combine(folder, "codex-request.json"))));
            var policy = Json.Map(Json.Map(project.At("params")).At("sandboxPolicy"));
            Check(Json.Text(policy.At("type")) == "workspaceWrite" && Json.List(policy.At("writableRoots")).Select(Json.Text).SequenceEqual(new[] { folder }),
                "Switching back to project edits restores the project folder in the same conversation");
            codex.SetMode("fullAccess");
            codex.Send("Save approval fixture");
            Until(codex, () => codex.Transcript.Pending);
            var saveAsk = codex.Transcript.Entries.OfType<Approval>().Last();
            Check(saveAsk.Description.Contains("_-SaveAs"), "Codex presents SaveAs for normal approval");
            codex.Answer(saveAsk.RequestId, "allow");
            Until(codex, () => codex.Status == "idle");
            CheckFullAccess(folder, "thread/start");
            var save = Json.Map(Json.Map(Json.Parse(File.ReadAllText(Path.Combine(folder, "mcp-approval-response.json")))).At("result"));
            Check(Json.Text(save.At("action")) == "accept" && !codex.Transcript.Pending, "Codex honors the user's SaveAs approval");
            codex.Send("MCP transport failure"); Until(codex, () => codex.Status == "idle");
            Check(codex.Transcript.McpConnectionFailed, "MCP transport failure triggers reconnect on next send");
            codex.Resume("codex-from-history");
            Check(codex.Transcript.Entries.Count == 0 && codex.ConversationId == "codex-from-history", "Codex Resume opens an empty transcript on the saved thread");
            Check(codex.Send("Continue Codex from history"), "Codex accepts a message in a conversation reopened from History");
            Until(codex, () => codex.Status == "waiting" || (codex.Status == "idle" && codex.Transcript.Entries.OfType<AssistantText>().Any()));
            foreach (Approval asked in codex.Transcript.Entries.OfType<Approval>().Where(a => a.Status == "pending").ToList()) codex.Answer(asked.RequestId, "deny");
            Until(codex, () => codex.Status == "idle");
            var historyThread = Json.Map(Json.Parse(File.ReadAllText(Path.Combine(folder, "thread-request.json"))));
            CheckInstructions(Json.Text(Json.Map(historyThread.At("params")).At("developerInstructions")), "Resumed Codex");
            CheckFullAccess(folder, "thread/resume");
            Check(Json.Text(historyThread.At("method")) == "thread/resume" && Json.Text(Json.Map(historyThread.At("params")).At("threadId")) == "codex-from-history", "Codex continues a History conversation with thread/resume and its thread id");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { codex.Close(); claude.Close(); codexWorker?.Dispose(); claudeWorker?.Dispose(); }
    }

#if MAC
    // Run the generated sign-in script with /bin/sh. Launch Services and Terminal itself
    // still need a Rhino for Mac smoke test.
    static void CheckMacLaunch(string folder)
    {
        if (OperatingSystem.IsWindows()) return;
        string bin = Path.Combine(folder, "tools for O'Brien");
        Directory.CreateDirectory(bin);
        string claude = Path.Combine(bin, "claude"), codex = Path.Combine(bin, "codex");
        File.WriteAllText(claude, "#!/bin/sh\n[ -z \"$CLAUDECODE\" ] || exit 3\ncodex \"$@\"\n");
        File.WriteAllText(codex, "#!/bin/sh\nif [ \"$1\" = --version ]; then echo 'codex-cli 999.0.0'; exit 0; fi\nprintf '%s\\n' \"$@\" > received-arguments\nexit 17\n");
        var runnable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        File.SetUnixFileMode(claude, runnable);
        File.SetUnixFileMode(codex, runnable);
        string search = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", bin + ":" + search);
            string missing = Path.Combine(bin, "missing");
            Check(ClaudeCli.Find(missing).Single() == claude && CodexCli.Find(missing).Single() == codex,
                "Both Mac providers discover an executable on PATH after a saved choice disappears");
        }
        finally { Environment.SetEnvironmentVariable("PATH", search); }

        string done = Path.Combine(folder, "login's result");
        string script = Path.Combine(folder, "mock login.command");
        string[] args = { "two words", "O'Brien", "\"quoted\" $literal", "", "trailing\\" };
        File.WriteAllText(script, MacProcess.TerminalScript(new[] { claude }.Concat(args).ToArray(), folder, "Crayon sign-in", done));
        var info = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        info.ArgumentList.Add(script);
        info.Environment["CLAUDECODE"] = "1";
        using (var process = Process.Start(info))
            Check(process.WaitForExit(5000) && File.ReadAllText(done) == "17", "Terminal sign-in reports the provider's exit code");
        Check(File.ReadAllLines(Path.Combine(folder, "received-arguments")).SequenceEqual(args),
            "Terminal sign-in preserves the working folder, companion PATH and literal arguments");
    }
#endif
}
