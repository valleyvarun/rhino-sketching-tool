# Crayon for Rhino 9

The Rhino 9 project builds the [same drawing tools, comments, saved views and agent panel](../rhino-8-plugin/README.md#drawing-and-views)
as Crayon for Rhino 8. It links the C# files, HTML and logo from `../rhino-8-plugin`
and compiles against RhinoCommon 9.0 on [.NET 10](https://developer.rhino3d.com/en/guides/rhinocommon/moving-to-dotnet-core/).
The finished plug-in runs independently of the Rhino 8 folder and installation.

## Install

On Windows, close Rhino and open [CrayonSetup.exe](../wizard/dist/CrayonSetup.exe).
Select **Install for Rhino 9**. If setup also detects Rhino 8, clear its checkbox
to leave that installation unchanged.

To build and install from source, install Rhino 9 and the .NET 10 SDK, close Rhino
and run this command in PowerShell from the repository root. On macOS use PowerShell 7.

```powershell
./rhino-9-plugin/scripts/Install-Package.ps1
```

This builds Crayon and installs its local package using Rhino 9's
[Yak tool](https://developer.rhino3d.com/en/guides/yak/yak-cli-reference/#install).
Start Rhino 9 and run `Crayon`. The command, plug-in ID and saved sketch data are
shared with Rhino 8. Choose one installation method per Rhino version.

Sketching works without an assistant. For chat, install Claude Code or Codex
and sign in. The plug-in connects to McNeel's Rhino AI host when available.
The separate Mac installer targets Rhino 8.

## Drawing

Rhino 9 uses round points to paint the brush on Windows and Mac. This keeps strokes
visible on Direct3D and Metal. Stroke geometry and brush settings use the same file
format as Rhino 8, so reopening a model also redraws previously saved sketches.
The [viewport test](../tests/Native/README.md#visible-brush-strokes-on-rhino-9-for-windows)
checks the ink on screen for all four drawing methods.

On Windows, the comment editor follows the numbered label across monitors.
Rhino 9 converts the viewport's screen coordinates to the editor's logical
coordinates using the monitor that contains the label. The
[comment placement test](../tests/Native/README.md#comment-placement-on-rhino-9-for-windows)
checks alignment and editing on every connected screen.

## Build without installing

Run these commands from the repository root. The first builds a standalone
`.rhp` for the current platform. The second stages a build for the
[native tests](../tests/Native/README.md). The last also creates a `.yak`
package using Rhino 9's Yak executable.

```powershell
dotnet build rhino-9-plugin/RhinoSketchingTool.csproj -c Release
./rhino-9-plugin/scripts/Build.ps1 -Stage
./rhino-9-plugin/scripts/Build.ps1 -Package
```

| Build | Windows | Mac |
| --- | --- | --- |
| Release | `bin/Release/RhinoSketchingTool.rhp` | `bin/Release/mac/RhinoSketchingTool.rhp` |
| Staged | `bin/Validation/RhinoSketchingTool.rhp` | `bin/Validation/mac/RhinoSketchingTool.rhp` |

Paths are relative to this folder. Packages appear alongside their plug-in.
On Windows, add `-Platform mac` to `Build.ps1` to compile the Mac variant using
Eto. The Windows variant uses WPF. The version comes from
[`release.version.txt`](../release.version.txt).
