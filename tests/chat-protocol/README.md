# Chat transport checks

These tests run both provider adapters against a deterministic local fixture. They do not sign in, access an account, or call a model. They cover discovery, image and file attachment payloads, streaming, approvals, interruption, resumed conversations, rejected files, transcript isolation, and termination of wrapper child processes.

The fixture checks that both providers pass Rhino save requests through for approval. It verifies Codex permission modes on new and resumed threads, switches modes within a chat, and checks allow, allow for chat and deny responses for a folder outside the project. These checks inspect protocol messages without granting the fixture any extra system permissions.

With the .NET Framework 4.8 developer pack, a .NET SDK, and Node.js installed:

```powershell
dotnet build tests/chat-protocol/ChatProtocol.csproj -c Release
& ./tests/chat-protocol/bin/Release/net48/ChatProtocol.exe (Get-Command node).Source tests/chat-protocol/mock-cli.js
```

For the Rhino 9 Windows runtime, use the .NET 10 SDK to run the same fixture against the shared adapters.

```powershell
dotnet build tests/chat-protocol/ChatProtocol.csproj -c Release -p:RhinoMajor=9
& ./tests/chat-protocol/bin/Release/net10.0-windows/ChatProtocol.exe (Get-Command node).Source tests/chat-protocol/mock-cli.js
```

On machines where SDK discovery is restricted, pass `-p:TargetPlatformSdkPath='C:/Program Files (x86)/Windows Kits/10/' -p:TargetPlatformDisplayName=Windows` to the build command. All fixture outputs stay under this test's ignored `bin` directory.

Run the process-tree checks in a Windows session that permits `taskkill` to terminate the test's own child processes. A sandbox that prohibits process-tree traversal will intentionally fail these checks.

On macOS or Linux with the .NET 8 SDK and Node.js, the fixture compiles the Mac provider adapters and exercises Unix executable discovery, the Claude sign-in script and child-process shutdown along with the protocol checks.

```sh
dotnet run --project tests/chat-protocol/ChatProtocol.csproj -c Release -- "$(command -v node)" tests/chat-protocol/mock-cli.js
```

For Rhino 9, install the .NET 10 SDK and add `-p:RhinoMajor=9` before `--`. Opening Terminal from Rhino and signing in to a real account require a separate check on macOS.
