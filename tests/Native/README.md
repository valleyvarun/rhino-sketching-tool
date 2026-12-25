The native tests select `rhino-8-plugin` or `rhino-9-plugin` from the running Rhino version. Stage the matching `bin/Validation/RhinoSketchingTool.rhp` before testing. The examples use Rhino 8. For Rhino 9, run `.\rhino-9-plugin\scripts\Build.ps1 -Stage` and use `C:\Program Files\Rhino 9\System\Rhino.exe` in the launch commands. Both versions write logs to the same folder, so run them separately.

Run `run_in_rhino.py` only in a new Rhino process using the `CrayonValidation` settings scheme and an empty document.

Launch the installed Rhino executable with these arguments in a hidden window:

```powershell
Start-Process 'C:\Program Files\Rhino 8\System\Rhino.exe' -WindowStyle Hidden -ArgumentList '/scheme=CrayonValidation /nosplash /notemplate /runscript="_-RunPythonScript C:\rhino-sketching-tool\tests\Native\run_in_rhino.py _Enter _-Exit _Enter"'
```

Adjust the repository path if needed. The final `Exit` closes only this newly launched process. The script writes its assertions and any exception to `tests/Native/bin/rhino-script.log`; its scratch 3dm stays in that same ignored output folder. Create `tests/Native/bin` before the first run.

Checks cover native view capture/restore, duplicate names and identical-camera views, rename/deletion, and pointer-driven sketches on a camera plane. Shaded viewport captures check that Over view sketches appear over a solid in their source view and follow ordinary depth in another view. The tests also verify fixed world coordinates after a camera move and 3dm reopen, erasing from the moved camera, and brush metadata after a partial erase. The toolbar's actual WPF renderers also export QA images into the selected plug-in's `bin/UiValidation` folder.

The integration test covers actual drawing/erasing, save/reopen, exact toolbar/picker rendering, and dock/popup bounds for Top, Left and Right at 1200x700, 280x180 and 200x140 viewport sizes. Inspect the exported toolbar and picker images after changing their renderers.

## Visible brush strokes on Rhino 9 for Windows

With Rhino 9 and the .NET 10 SDK installed, run these commands from the repository root.

```powershell
.\rhino-9-plugin\scripts\Build.ps1 -Stage
dotnet run --project tests/Native/StrokeDisplay -c Release
```

The test uses a hidden, empty Rhino 9 viewport with its own settings scheme. It loads
the staged drawing controller directly. To check another build, append `--` and the
full path to its `.rhp`. The test draws with Plane, Surface, Cursor and Over View,
then keeps one stroke in progress. It checks the saved curve count and scans the
rendered pixels of all five lines. Inspect the result in
`tests/Native/StrokeDisplay/bin/Release/net10.0-windows/ink.png`.

## Comment placement on Rhino 9 for Windows

After staging the Rhino 9 build, run the following from the repository root.

```powershell
dotnet run --project tests/Native/StrokeDisplay -c Release -- --comments
```

Append a path to a `.rhp` to test that copy. The test moves its own hidden Rhino 9
window to each monitor. The editor briefly appears on each screen. For the original
regression, use two monitors at 150% scaling with their top edges at different heights
in Windows display settings. The test compares the physical editor bounds against
the label in the viewport, allowing two pixels for rounding. It checks multiline
editing, clicking to reopen a label, cancelling changes, retaining an attachment
through an edit and rendering both numbered markers in a blank model.

## Blocks and Rhino groups

`blocks_in_rhino.py` checks the plug-in loaded by Rhino against the staged build and
refuses to modify a nonempty document. With Rhino closed, run
`scripts\Install-Package.ps1` from the matching plug-in folder to sync the local package.

```powershell
Start-Process 'C:\Program Files\Rhino 8\System\Rhino.exe' -WindowStyle Hidden -ArgumentList '/scheme=CrayonValidation /nosplash /notemplate /runscript="_-RunPythonScript C:\rhino-sketching-tool\tests\Native\blocks_in_rhino.py _Enter _-Exit _Enter"'
```

Check the final line of `tests/Native/bin/blocks.log` for failures. The test sends
pointer input to the drawing controller, checks the comment target and saved pin,
and measures the picked plane and stroke points against the expected surfaces.
It covers overlapping groups, a group inside a 24-level assembly, repeated and
mirrored instances, mixed scales, shear, mesh and SubD members, curved Breps,
capped extrusions, hidden layers, locks, a shaded perspective view, moved instances,
definition edits and reloads from a temporary linked or linked-and-embedded 3dm.
The script exercises the comment placement and storage code without opening the editor.

## Saving while the agent is running

Use the same dedicated Windows validation launch as above with
`agent_saving_in_rhino.py`. It requires McNeel's Rhino MCP Platform
and Node.js. It creates one disposable model under `tests/Native/bin` and
uses local stand-ins for the two CLI services. No account or AI request is needed.
The test checks that an unsaved document uses Crayon's scratch folder and a
saved document uses its model folder. Both Node.js stand-ins update the same
`game/gltf/scene.gltf` file alongside the model folder in the disposable test
directory. This exercises child process file access. The separate
[`chat-protocol` tests](../chat-protocol/README.md) check provider permissions.
The test runs a real RhinoMCP Python edit after two saves, then saves again
with the process still running. It checks the path, read-only state and Rhino
lock through additional edits, agent switches and shutdown.

Check `tests/Native/bin/agent-saving.log` for `PASS all same-path saves`.
To exercise the installed plug-in, verify that the assembly path is the package
location and that `PASS Agent.Prepare` appears. When the staged plug-in differs,
the test loads that assembly instead and records the skipped setup step.

## Other native checks

`groups_in_rhino.py` uses the same isolated launch pattern. Groups are sublayers of
Rhino's `Sketch` and `Comments` layers; it verifies where new strokes and comments go,
independent groups being drawn in, item and group eyes (a group's eye is its layer's
light bulb, both ways), what the agent gets, a new group as a prompt is sent, hiding
groups once a prompt has gone through (and not after a failed one), the two option
toggles, and `.3dm` save/reopen, including that the layers alone give the groups back.
It makes no model requests and writes results to `bin/groups-rhino.log`.

`groups_delete_in_rhino.py`, launched the same way, covers adding, renaming and deleting
groups together with their layers, a deleted group returning with its layer, sublayers
made, renamed or deleted in Rhino, and a file from before groups were layers being given
its sublayers. Results go to `bin/groups-delete.log`.

Both were rewritten on 2026-11-18 for groups as layers and have not been run since.

`plane_grid_in_rhino.py` covers the grid that marks a picked drawing plane
(`rhino-8-plugin/Drawing/PlaneGrid.cs`). It loads the staged build. Launch it in the same isolated scheme, but
without the `_Enter _-Exit _Enter` at the end of the line: the grid is only touched while
no command is running, so the script starts a timer, ends, and the timer makes the checks
and then closes that Rhino itself.

```powershell
Start-Process 'C:\Program Files\Rhino 8\System\Rhino.exe' -WindowStyle Hidden -ArgumentList '/scheme=CrayonValidation /nosplash /notemplate /runscript="_-RunPythonScript C:\rhino-sketching-tool\tests\Native\plane_grid_in_rhino.py"'
```

It picks a face of a box and checks that the grid stays with every tool and drawing method
until Crayon is turned off, a hidden object that nothing can select except with Select
(also after Undo or Rhino's Show), that the pen does not pick it up and that with Select a
click on its dot is left to Rhino, that the dot is no larger than Rhino's pick box, that
the drawing plane follows the grid when it is moved the way a gumball drag moves it, that
Undo and Redo take the plane with them, that copies and squashed grids are dealt with,
that the grid is not in a saved `.3dm`, that deleting it gives the plane back (and Undo
brings both back), and that nothing is left when Crayon is turned off. A call cannot click
for Rhino, so Rhino's own pick (and the gumball it brings) is only reported, on `INFO`
lines, as is whether a hidden window's hit test reached the box. Results go to
`bin/plane-grid.log`, with four pictures of the viewport beside it. Written on 2026-12-04
and not yet run.

`saved_views_in_rhino.py` covers the saved views of the Layers tab's Views section and
what a ticked one sends to the agent. It loads the staged build too, and is launched like
`run_in_rhino.py`, with the `_Enter _-Exit _Enter` at the end:

```powershell
Start-Process 'C:\Program Files\Rhino 8\System\Rhino.exe' -WindowStyle Hidden -ArgumentList '/scheme=CrayonValidation /nosplash /notemplate /runscript="_-RunPythonScript C:\rhino-sketching-tool\tests\Native\saved_views_in_rhino.py _Enter _-Exit _Enter"'
```

It checks the ticks (off to begin with, kept by the view's id through a rename, dropped
with a deleted view, in the saved `.3dm`), the camera a prompt's context gives, and the
picture made by `rhino-8-plugin/Drawing/ViewPictures.cs`: that it shows the model as the
saved view sees it (compared with a capture taken with the viewport really in that view)
and not as the viewport's own camera does, that the viewport's camera, projection and
construction plane are exactly where they were afterwards, that a viewport in a saved view
is still taken to be in it, that a parallel view is pictured from a perspective viewport,
and that six views go with a picture and further ones without. It also runs the step a
prompt takes (`Agent.ViewPictures`), which writes one picture under
`%APPDATA%\Crayon\view-pictures` and removes it again. It makes no model requests. A
failed check does not stop the ones after it. Results go to `bin/saved-views.log`, with
the pictures beside it. Written on 2026-12-04 and not yet run.

`comment_files_in_rhino.py` covers the files a comment carries
(`rhino-8-plugin/Drawing/CommentFiles.cs`). If Rhino has loaded Crayon, the test checks
that the loaded plug-in matches the staged build byte for byte and exercises that
copy. Otherwise it loads the staged build. The log records the path tested.

```powershell
Start-Process 'C:\Program Files\Rhino 8\System\Rhino.exe' -WindowStyle Hidden -ArgumentList '/scheme=CrayonValidation /nosplash /notemplate /runscript="_-RunPythonScript C:\rhino-sketching-tool\tests\Native\comment_files_in_rhino.py _Enter _-Exit _Enter"'
```

It checks how a file is made ready (a picture no larger than 1280 pixels, any other file as
it is, empty and over-5 MB files refused, eight to a comment), how files are kept on the
comment's object and read back, that a comment with a file and no words is kept and that
Esc drops files given while typing, adding and taking off, a copy of the comment, a
picture from before comments carried files (still read, and moved to the new keys on a
change), and that names and ids read from a document cannot put a file outside the folder
it is written to. For the agent it checks that a comment's entry in the prompt's context
has its number, words, point, what it is on, the view it was made in and its files
together, that sending (`Agent.CommentFiles`) writes each file under
`%APPDATA%\Crayon\comment-files` (removed again) and says in the entry what it is attached
as, and that six pictures go with a prompt and the rest are said to be left out. The
box a comment is typed in (its paperclip, its growing to four lines and scrolling), and
clicks on the chips, are not covered: a script cannot type or click for the user. How the
labels and that box look is drawn outside Rhino by `mac/tests/Drawing` (`comment-labels`).
It makes no model requests. Results go to
`bin/comment-files.log`, with a picture of the viewport (`comment-files-viewport.png`)
beside it. All 55 checks passed with the installed Windows 0.4.0 package on 2026-12-18.
# RhinoMCP integration

Run `mcp_in_rhino.py` in a **new, blank** Rhino process with `/scheme=CrayonValidation
/notemplate`, using the same `_-RunPythonScript` launch pattern as the drawing tests.
It requires McNeel's Rhino-MCP-Platform and both assistant CLIs installed. It loads the
staged plugin, verifies dependency detection and automatic server startup/reuse,
then launches `verify-mcp.mjs` while pumping Rhino's UI thread.

The client probe checks MCP initialization, tool discovery, a read-only `get_context`
call, real Codex `mcpServerStatus/list`, and real Claude Code `mcp_status`. It sends
**no model prompts** and does not edit assistant configuration. Results are written to
`bin/mcp-rhino.log` and `bin/mcp-clients.log`. The fixture contains local executable
paths and a loopback URL, never credentials. Close only this dedicated test process
after completion.

The same native script then stops/restarts RhinoMCP and runs `ChatProtocol.exe
--live-mcp` with the fixture. **This stage sends one real Codex model prompt** and
tests the production `CodexSession` approval path. The harness allows only the exact
ten-box test macro, denies any other approval, and checks that ten real Rhino objects
exist in its originally blank document. No user document is touched. Build the
[chat protocol test project](../chat-protocol/README.md) first, adding
`-p:RhinoMajor=9` for Rhino 9. Detailed results go to `bin/mcp-model.log`.
