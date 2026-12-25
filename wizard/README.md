# Crayon Setup

`dist/CrayonSetup.exe` is the single Windows download linked from the website.
Choose the Rhino versions to update, then click **Install Crayon** and **Finish**.
Setup has no account, registration, or sign-in screens. The PNG and Windows icon
are rendered from the original Crayon SVGs in `Assets`.

The separate [CrayonSetup.pkg](../mac/dist/CrayonSetup.pkg) opens in Apple's Installer
and targets Rhino 8 on Mac.

## What setup does

- Checks the registry and standard folders for Rhino 8 and Rhino 9 and verifies the
  executable version. Setup shows a checked **Install for Rhino 8** or **Install for Rhino 9**
  box for each version found. **Find Rhino…** lets you add a missing version from a custom
  location. Install stays disabled until at least one version is selected.
- Requires Rhino to be closed, without terminating it or touching open models. A Rhino whose
  windows are already gone is given up to two minutes to finish closing.
- Installs WebView2 if missing, using Microsoft's signed Evergreen bootstrapper.
- Reuses Rhino 9's bundled RhinoAI when present. Otherwise, setup uses each selected
  version's Yak tool to install or upgrade Rhino-MCP-Platform to at least 0.4.0.
- Installs Claude Code if missing. For Codex, setup compares installed versions with the
  latest stable release reported by npm, runs OpenAI's installer when needed and checks
  the result. If npm is unreachable, setup uses the minimum version in `CodexCli.cs`.
- Installs and verifies the corresponding Crayon package for each selected version.
  Unchecked versions keep their packages and plug-in registrations.
- Offers **Open Rhino 8** and **Open Rhino 9** for the versions that just received Crayon.
  Only the newest is checked by default. Select either, both or neither before clicking **Finish**.

Rhino 8 or 9 must already be installed and licensed. Internet access is needed for missing
dependencies. Agent authentication stays in Crayon, outside the setup wizard. No keys,
credentials, global MCP configuration, or accounts are created or changed by setup.

Retries reuse completed components. A dependency or verification failure never shows
the success page. Logs live under `%LOCALAPPDATA%\Crayon\Setup\Logs`. Remove Crayon
through Rhino's Package Manager; shared runtimes and agents are left intact.

## Installing over an existing Crayon

Setup replaces Crayon in each selected Rhino version. There is nothing to uninstall
or repair first, and the version numbers do not matter: an older download installed over
a newer Crayon wins too. `Setup/Package.cs` does this, and covers:

- an older or a newer package version, or the same version number with other contents;
- stale version folders and the remains of an interrupted install;
- a Crayon that Rhino has registered from another folder (a developer build loaded from
  `rhino-8-plugin/bin`, a hand-installed `.rhp`): setup points that registration at the
  package instead of leaving it to Rhino;
- a Crayon that Rhino was told never to load, or that an early build registered as
  load-on-demand. Rhino keeps both on record apart from the package and would go on
  skipping Crayon at start-up however often it is reinstalled; setup clears them.

The new version is unpacked beside the installed one and only then made active, so a
failure part-way leaves the previous Crayon working. Sketches, settings, chats and the
sidebar layout are not touched. Setup writes each package directly in Yak's layout
under `packages\8.0` or `packages\9.0`. Each has its own `crayon-rhino\<version>`
folder and `crayon-rhino\manifest.txt`.

## Build

Requires Windows, Rhino 8 or 9 with Yak, the .NET 10 SDK and the .NET Framework 4.8 targeting pack.

```powershell
.\wizard\scripts\Build.ps1
```

The build stages both plug-ins, builds two local Yak packages, embeds them in the
installer, and writes `dist/CrayonSetup.exe` plus `dist/CrayonSetup.sha256`.
Publish the executable at `wizard/dist/CrayonSetup.exe` with the website. Nothing
is published to Yak or a website by the build. The Windows installer, its
embedded Yak packages and the Rhino plug-ins use the version in [release.version.txt](../release.version.txt).
Setup checks the package metadata and the unpacked plug-in before replacing an installation.
For a shared plug-in change, run `scripts/Build-Release.ps1` from the repository root
to build and verify both downloads.

The generated executable is **unsigned**. Before public distribution, sign it using
your publisher certificate and timestamp service, then regenerate the SHA-256 file.
Signing credentials are not included. Without signing, Windows can show an unknown
publisher/SmartScreen warning. Test the signed release on clean Windows machines
with Rhino 8, Rhino 9 and both versions before distributing it.

`scripts/Render-Logo.mjs` regenerates the PNG/ICO from the copied original SVG (Node + Chrome).

## Validation

```powershell
dotnet build wizard/tests/SetupTests.csproj -c Release
.\wizard\tests\bin\Release\net48\SetupTests.exe
# Additional read-only checks against installed Rhino, MCP, agents and payload:
.\wizard\tests\bin\Release\net48\SetupTests.exe --local-check
# Render the actual wizard without running the installation:
.\wizard\dist\CrayonSetup.exe --preview C:\absolute\preview.png
.\wizard\dist\CrayonSetup.exe --preview-finish C:\absolute\finish.png
```

Tests cover the real wizard controls with neither, either or both versions detected,
launch choices and launch retries using a simulated opener, dependency ordering,
repeated installs, retries, Rhino-open guards, verification
failures, exact package recognition and embedded payload integrity.
`tests/PackageTests.cs` installs over every kind of existing Crayon listed above, in a
scratch package folder and a scratch registry key, never Rhino's real ones.
The local check runs existing tools with `--version`; it does not install anything.

## Official dependency sources

- Rhino packaging: https://developer.rhino3d.com/en/guides/yak/installing-and-managing-packages/
- Claude Code: https://code.claude.com/docs/en/setup (`https://claude.ai/install.ps1`)
- Codex: https://github.com/openai/codex (`https://chatgpt.com/codex/install.ps1`)
- WebView2: https://learn.microsoft.com/microsoft-edge/webview2/concepts/distribution

Third-party packages are downloaded from their publishers during setup, not redistributed
in this repository. `Setup/Installer.cs` owns the workflow, `RhinoInstallation.cs`
detects Rhino, `SystemHost.cs` handles installation and `Window.xaml`/`Program.cs`
own the native wizard.
