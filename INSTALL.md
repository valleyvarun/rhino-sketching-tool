# Install and test Crayon

## Rhino 9

Crayon for Rhino 9 has its own [build and installation instructions](rhino-9-plugin/README.md).
With Rhino 9 and the .NET 10 SDK installed, close Rhino and run
`./rhino-9-plugin/scripts/Install-Package.ps1` in PowerShell from the repository root.
Open Rhino 9 and run `Crayon`. The Windows and Mac setup downloads below target Rhino 8.

## Rhino 8 on Windows

1. Save your work and **close Rhino 8**.
2. Run **`wizard/dist/CrayonSetup.exe`** and click **Install Crayon**. It reuses or installs
   WebView2, RhinoMCP, Claude Code and Codex, then installs Crayon as a Rhino package.
   (Unsigned: Windows may ask, choose *More info* > *Run anyway*.)
   If a Crayon is already installed, of any version, setup replaces it: there is nothing to
   uninstall or fix first. Your sketches, settings and chats stay as they are.
3. Open Rhino and type **`Crayon`**. The Agent tab asks once per session: Claude Code or Codex.

## Rhino 8 on Mac

Use Rhino 8.17 or later on an Intel or Apple silicon Mac. The optional RhinoMCP
model connection needs Apple silicon and .NET 8. Use Rhino 8.20 or later for its bundled runtime.

Quit Rhino, open [CrayonSetup.pkg](mac/dist/CrayonSetup.pkg), and follow the installer.
Once it finishes, open Rhino and type **`Crayon`**.

Publisher signing, Mac verification and build instructions are in the [Mac guide](mac/README.md).

## Codex updates

Both installers check for the latest stable Codex CLI and verify the version after
updating. If the release check is unavailable, setup can reuse a compatible copy.
Run setup again to check for updates.

Crayon compares the versions it finds on your computer when it starts Codex.
A path you chose with **Locate Codex** or set in `CRAYON_CODEX_PATH` takes priority.
The model menu lists the models Codex offers to your signed-in account.

## What to try

- **Comments** lets you attach up to eight files. Use the paperclip in the text box
  (Attach on Mac), or hover over an existing comment with the Comments tool active
  and click its paperclip. On Windows you can also paste files with Ctrl+V.
- **Pen** option row: *Object | Plane | 3D cursor*. With Plane, **Pick a face** then click an
  object's face to draw on it (the violet *On a face* chip's x goes back to the construction
  plane). With 3D cursor, **Place cursor** then click where it should go.
- **Saved views** are cameras only: sketch, orbit, save a view, go back. Sketches never disappear.
- **Layers**: the checkbox sends a group to the agent; the violet live tick is the group you draw in.
  + adds a group, the pencil renames, the bin deletes (two clicks).
- **Agent**: New chat and History in the panel header; earlier chats reopen and continue.
  With Codex on "Default", if `~/.codex/config.toml` names a model the account can't use,
  Crayon uses the account's own default model and says so in the chat.
- Light / dark in the panel header changes Crayon only (panel, agent, toolbar).

## Build the Rhino 8 installers

[release.version.txt](release.version.txt) sets the only Crayon release number for the
website, both installers, their Rhino packages and the plug-ins. The website and setup
display `0.5.0` as **v0.5**. Run the following in Windows PowerShell after changing the
plug-in, even when keeping the same version.

```powershell
.\scripts\Build-Release.ps1                # build and verify both downloads
.\rhino-8-plugin\scripts\Install-Package.ps1 # optional local install with Rhino closed
```

Commit both installers and their checksums with the source changes. GitHub runs
`tests/verify-release.ps1` on pushes and pull requests. It opens each installer and
checks the package version, plug-in version, file hashes and a digest of the source
files used to build it. The download link includes a checksum so a rebuilt installer
gets a fresh URL even within a release.

The [block, group and comment attachment tests](tests/Native/README.md) can run after installation.
They check the copy Rhino loaded against the staged build. Run the other native tests
**before installing**. They load the plug-in from the build folder, which can cause Rhino
to remove an installed package or refuse to load the build. Running setup or
`Install-Package.ps1` again restores the package. Other checks include
`node rhino-8-plugin/scripts/verify-ui.mjs` and `tests/chat-protocol`.
