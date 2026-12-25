# Crayon for Rhino 8

Crayon combines pressure-sensitive sketching, pinned comments, saved-view annotations,
and an assistant in Rhino's dockable sidebar. Run the `Crayon` Rhino command to open it.

The [Rhino 9 project](../rhino-9-plugin/README.md) compiles the same source files
against RhinoCommon 9. [Windows setup](../wizard/README.md) supports both versions.

## Build and load

Requires Rhino 8 for Windows, a .NET SDK, and .NET Framework 4.8 reference assemblies.
(Crayon for Rhino 8 for Mac is built from these same sources by `../mac`: what is
Windows-only here has a Mac counterpart under `#if MAC`. See
[`../mac/README.md`](../mac/README.md).)

```powershell
# Build and automatically update the installed plugin.
.\scripts\Build.ps1

# Build only, without installing.
.\scripts\Build.ps1 -Stage
```

The normal build is `bin/Release/RhinoSketchingTool.rhp`. The staged build is
`bin/Validation/RhinoSketchingTool.rhp`. Install by loading the `.rhp` in Rhino.
Rhino keeps loaded plugin assemblies locked until it exits; a running session cannot
hot-reload a rebuilt plugin. The build script installs immediately when possible;
otherwise a hidden updater waits for Rhino to close and then installs automatically.
The previous build is backed up alongside the installed file. Update status is written
to `bin/update-status.txt`. If Crayon was installed with the setup wizard, Rhino loads the
package in `%APPDATA%\McNeel\Rhinoceros\packages\8.0\crayon-rhino` instead: close Rhino and run
`.\scripts\Install-Package.ps1` to build Windows setup with the .NET 10 SDK and install
only its Rhino 8 package without changing dependencies. Setup activates the release from `release.version.txt`
even if an earlier build used that number. `scripts/Update-Plugin.ps1` updates only the
developer copy in `bin/Release`.
You can also run `dotnet build RhinoSketchingTool.csproj -c Release` directly from
this folder when local PowerShell scripts are disabled.

## Drawing and views

The toolbar holds Select, Pen, Eraser, Comments and Saved views, sized and styled as the
prototype's dock bar (`design-ui-ux/.../design/prototype/index.html`), light or dark with
Crayon's own switch. Every control has a tooltip. Drag the grip to float the toolbar anywhere
in the viewport. Release near the middle of an edge to dock there, or double-click the grip
to return to the top. The option row changes with the tool:

- **Pen**: Object | Plane | 3D cursor | Over view, colour, Snap shapes (the hand-drawn tick). With
  Plane, **Pick a face** then a click puts the drawing plane on an object's face (the *On a face*
  chip's x goes back); with 3D cursor, **Place cursor** then a click moves the cursor; with Over
  view, **Pick a view** opens the list of saved views (see below). **Ctrl + Shift + click**
  with the pen picks a face as well, as it selects one in Rhino (on empty space: back to the
  viewport's own plane). Other modifier keys are left to Rhino. A picked plane is marked by a
  little grid, which can be moved like any object with Select (see *The drawing plane's grid*
  below). It stays picked with the other methods and tools until the chip's x is clicked or
  Crayon is turned off.
- **Eraser**: Whole sketch | Part.
- **Comments**: one line of help. A comment's words can run to several lines: **Return**
  keeps the comment, **Shift + Return** starts a new line, and long lines wrap. The box they
  are typed in grows with them up to four lines, then scrolls, with a thin bar at its right
  (on a Mac the words are typed in a dialog). A label shows up to four lines of its words,
  ending in an ellipsis when there are more, and all of them while the pointer is on it. A
  comment can carry **files**, of any kind and up to eight: the paperclip at the head of the
  box a comment is typed in opens a file picker (on a Mac, the dialog's *Attach…* button),
  Ctrl + V while typing takes a picture or files copied in Explorer from the clipboard
  (Windows), and pointing at a comment that is already there shows the same paperclip at the
  end of its label. A single picture shows as a small thumbnail above the label; the button
  in its corner (two diagonal arrows) makes it larger and smaller again, with any tool, and
  made larger it has an x that takes it off (Comments tool). Anything more, or a file that is
  not a picture, shows as attachment chips inside the label, above its words (an icon, the
  name, a picture's size in pixels or a file's in bytes), each with an x while the Comments
  tool is on; clicked while the comment is being typed, the x takes the file off and the
  typing carries on. The files are kept in the 3dm file on the comment itself: a picture no
  larger than 1280 pixels, any other file as it is, up to 5 MB (`Drawing/CommentFiles.cs`).
- **Saved views**: Save view, then a button that says which saved view the viewport is in
  (*Saved views* when it is in none) and opens the list of them all: click one to go there,
  x (twice) to delete it. *Save this view* is at the top of the list too.

**Drawing on groups and blocks.** Use **Object**, **Pick a face**, **Place cursor**
or **Comments** directly on a visible surface, solid, extrusion, mesh or SubD.
Crayon looks inside grouped objects and nested blocks, including linked blocks.
You can leave the groups and block definitions intact. A comment records the
particular instance you clicked. A stroke that crosses between separate members
splits at the boundary so it won't draw a line through the space between them.

**Saved views are cameras.** They are Rhino Named Views, in sync with Rhino's Named Views
panel both ways. Going to one from the Saved views row restores its camera.

**Over view** places sketches on a plane in front of a saved view's camera. Choose
**Over view** under the pen, then pick a saved view or choose *Save this view* to use
the current camera. In that saved view, the sketch appears over model objects. As you
orbit or switch to another camera, the sketch stays fixed in 3D and objects can occlude it.
You can select or erase it from another angle. Deleting the saved view keeps the sketch
in the model. The camera icon beside the sketch in Layers identifies its drawing method.

Crayon is turned off only with the switch in the panel header; Esc never turns it off.

**Rhino's Auto CPlane is off while Crayon is on.** Both move the viewport's construction
plane (Auto CPlane onto what is selected, Crayon onto a picked face) and each would take
the other's plane for the one to go back to. So while Crayon is on, the drawing plane only
changes when it is picked in Crayon. If Auto CPlane was on, Crayon turns it off the way the
status bar does (Rhino says so in the command history) and turns it on again as soon as
Crayon is off; if it was off, it is left alone. See `Drawing/AutoCPlaneLock.cs`.

**The drawing plane's grid.** A picked plane shows as a small blue grid centred on the
picked point. It is there with every tool and drawing method, and goes only when the plane
is given back or Crayon is turned off. The grid is a real curve in the document ("Crayon
drawing plane", on the current layer), kept the way strokes are:

- With **Select** it is an ordinary object, with a small dot in its middle. Click the dot
  (or any of the grid's lines) and Rhino selects it as it would anything else, with the
  gumball if Gumball is on in the status bar. Moving, turning or scaling the grid moves the
  drawing plane with it; so do dragging it, Move, Rotate and the nudge keys. Undo takes such
  a move back. Click elsewhere or press Esc to let go of it.
- With any other tool it is a hidden object that Crayon draws, so nothing can select it or
  snap to it, and the pen draws straight over it. Taking up another tool lets go of it.
- Deleting it gives the plane back, like the *On a face* chip.

The dot is never larger than Rhino's pick box and sits where two of the grid's lines cross,
so a click anywhere on it reaches the grid. The grid is added, removed, hidden and shown
without an Undo step and without marking the file as changed, it is taken out for the
length of a save so that it is never in a `.3dm`, and it does not print.
A copy of it is removed: only the grid itself is a plane. If the construction plane is set
in Rhino while a face is picked, Rhino's plane stands (as before) and the grid goes. See
`Drawing/PlaneGrid.cs` and `Drawing/PlaneGridShape.cs`.

The colour picker offers presets, saturation/value, hue and hex entry. Colours belong
to individual sketches. Snap shapes conservatively recognizes lines, rectangles and
ellipses for Plane, Cursor and View. Object drawing stays on its surface, so it remains
freehand. Brush pressure, opacity, hardness and presets are available in Sketch.

## Assistants and attachments

The Agent composer includes an **Effort** selector for both Claude Code and Codex.
Its choices follow the selected model's supported levels. Each agent remembers its
own choice; changes apply to the next prompt and preserve the conversation. Choose
**Default** to remove the override (Codex uses the model's advertised default).
Models that do not advertise effort support show only Default.

### Editing files and saving the model

Tell the agent which files or folders to work on. Both providers start in the
saved model's folder. Crayon uses its own `agent` folder when the model is
unsaved or its folder is unavailable. You can still work in other folders,
even if RhinoMCP is disconnected or the model is already read-only.

Use the permission menu beside the model name to choose how Codex works.
In a narrow panel, open the model menu and look under **Permissions**.
Crayon remembers your choice.

- **Ask before edits** asks for permission to write files.
- **Edit project files** allows edits in the working folder and asks for
  additional access elsewhere. Review the paths in chat and allow access for
  the turn or the chat, or decline it.
- **Full access** lets Codex edit files and run commands with network access
  wherever your account has permission. Choose it only for work you trust.

Claude Code keeps its own permission modes and sends tool requests to the chat.
Both providers can use Rhino's document tools. Crayon asks them to edit and save
the active model through Rhino and leave its file lock and write access intact.

On Windows, Crayon passes only the required communication pipes to its agent
processes. Rhino can also start its own script helpers. For the connected model,
Crayon clears the Windows handle inheritance flag so those helpers cannot keep
the model open across a save. Rhino keeps its own write lock. Crayon warns you
if Rhino reports that a writable document became read-only during a turn.

### Annotation groups

Layers lists sketches and comments in groups. **A group is a Rhino layer**: a sublayer of
the `Sketch` layer (or of `Comments`), and a sketch is in the group whose layer it is on.
So the groups are saved in the 3dm file, show in Rhino's own Layers panel, and are there
again when the file is opened. What is done in either place is done in both: rename a group
or its layer, turn it off with the group's eye or the layer's light bulb, add a sublayer
in Rhino to get a new group, delete the layer to delete the group.

- The **+** beside Sketches or Comments adds a group, and new sketches go into it. Each
  list has one group being drawn in: the row with the violet outline (click a group's row
  to draw in it). There are no groups until something
  is drawn or + is pressed; the layers are made then, not in every document Rhino opens.
- The **trash** deletes a group with one click: its sketches (or comments) and its layer.
  Rhino's Undo brings all of it back. A sketch's own trash works the same way.
- Each item has its own eye too; showing a group again keeps individually hidden items hidden.
- A group that is turned off is not drawn into (the ink would not show): the next sketch
  starts a new group.
- Each group's **paper plane** decides whether it goes to the agent with the next message:
  violet, it is sent; grey, it stays. Click it to change that. The eye only shows or hides.

A file from before groups were layers has its sketches on the `Sketch` layer itself. When
it is opened, each of its groups is given its sublayer and its sketches are moved there
(without an Undo step, and without the file asking to be saved). Group numbers, the paper
planes, the group being drawn in and the two options below are kept as document text.

**Views in Layers.** Under Sketches and Comments, Views lists the document's saved views
(Rhino's Named Views, the same ones as in the toolbar and in Rhino's own panel). The **+**
saves the view you are looking through. Click a view, or its camera, to look through it;
the one the viewport is in has the violet outline. The pencil (or a double-click) renames
it, the trash deletes it, and Rhino's Undo brings it back.

Each view has the paper plane the groups have, grey to begin with. A view whose paper plane
is violet goes with the next message as its camera (location, target, direction, up, projection and lens,
in world coordinates) and as a picture of the model seen from it. The picture is made as
the message is sent, in the active viewport's display mode, with the sketches and comments
that are showing and without the grid, the axes or Crayon's own tools; the viewport on
screen does not move (`Drawing/ViewPictures.cs`). It is 1280 pixels along its longer side,
in the saved view's own proportions, and is kept in `%APPDATA%\Crayon\view-pictures` for
two weeks. Up to six views go with a picture; any further ones go as their cameras only.
Which views are sent is kept as document text, by the view's id, so a renamed view is
still sent.

Under Agent in Layers, both options default on:

- **New group after each prompt**: as a prompt is sent, a new group is started in each list
  whose current group has something in it (an empty group is the new group already). What
  is drawn from then on, also while the agent is still working, belongs to the next
  prompt. It does not wait for the turn to end, so it does not depend on the turn going
  well. Turning it off keeps collecting in the same groups.
- **Hide groups once sent**: when the turn has gone through, the groups the prompt took
  along are turned off and their paper planes go grey, as do those of the saved views it
  took along (a view has nothing to hide). Failed, stopped or denied turns, and turns in
  which a tool went wrong, leave them as they were, to be sent again. It also works with
  the first option off. The eyes show used groups again.

The snapshot sent with a prompt stays fixed while the assistant works.

On first opening Agent, choose **Claude Code** or **Codex**. Each uses its
installed CLI and existing account; sign-in and Locate actions are available in the
account menu. Crayon does not store API keys. Provider choices, conversations, models,
pending attachments and drafts are kept separate while switching assistants.

The composer's **+** opens a file picker. Attached files appear above the input and can
be removed before sending. Images are sent as image input; other files are supplied as
explicit local file references for the assistant's file-reading tools. Images are limited
to 5 MB. New chat and account settings have separate controls in the chat header.

**Ctrl + V** in the message box pastes text, attaches a picture that is on the clipboard (a
screenshot, a copied image), and attaches files copied in Explorer. Attached images show as
small thumbnails, above the box and in the message once it is sent. Pasted pictures are
kept in `%APPDATA%\Crayon\pasted` for two weeks. (Rhino's panel does not let Ctrl + V reach
the page, so `AgentView` takes the key and hands the page the clipboard.)

What a comment carries goes to the assistant too, when that comment's group is sent to the
agent (its paper plane is violet). The prompt's context gives each comment as one remark
about one place: its number and text, the point it marks in world coordinates, what it was
put on (`on`: a sketch by name, or a model object with its type, name and layer), the
viewport and camera it was made in (`madeIn`), and its `files`. Each file is written out
from what the document holds of it into `%APPDATA%\Crayon\comment-files` (cleared after
two weeks) and attached to the prompt: a picture as an image, any other file as a path for the assistant's
file-reading tools. Its entry then says what it is attached as (`attachedAs`, and `path`
for a file that is not an image). Up to six comment pictures and eight other comment files
go with one prompt; any beyond that are named in the context with `attached: false`. Only
content the document itself holds is ever sent: a document cannot name a file on the
computer to be attached.

Crayon compares local Codex CLI versions in the background and prefers the stable
release when a preview has the same version number. **Locate Codex** and
`CRAYON_CODEX_PATH` override automatic selection. Crayon reads every page of the
account's visible models when Codex starts and refreshes the list on account changes.

Codex uses its local `app-server` protocol, including ChatGPT sign-in, model discovery,
streaming and approval requests. Claude uses its streaming CLI protocol. Installing a
CLI and signing in is required for that provider; neither is bundled in this plugin.

### Automatic RhinoMCP connection

Crayon checks for McNeel's **Rhino-MCP-Platform** on startup. If it is missing, the
Agent tab explains how to install it and provides **Open Package Manager**. Install
the package and restart Rhino; no MCP configuration files or terminal commands are
needed. Sketching remains available without the package.

When an assistant starts, Crayon loads the installed package, starts its local server
if needed, and supplies its document-specific HTTP `/agent` endpoint to Claude Code
or Codex. Configuration applies only to that assistant process; existing user CLI
settings are not rewritten. Chats reset when their document is closed or replaced so
they cannot continue using the previous document's connection. Disabled, outdated or
failed dependencies produce an actionable message with **Retry**.
Codex MCP tool approvals appear in chat with **Allow once**, **Allow for chat**, and
**Deny**; they are not silently declined. Crayon checks the local server before each
message and reconnects the assistant after a reported transport failure. Failed tool
rows expose the actual error in their tooltip. A failed modeling operation is never
automatically replayed, avoiding duplicate geometry.

Selecting either assistant, returning to the Agent tab, or reopening its panel checks
the server immediately. This uses the same RhinoMCP host API as `MCPStart`, without
its interactive port prompt. A healthy server is reused; a stopped server starts
automatically and idle assistant transports reconnect even if the port is reused.
Opening the panel during a running turn does not interrupt it.

This integration targets McNeel's package (plug-in ID
`2668d7ed-f507-4a68-8295-8172147a0e39`), including its RhinoAI naming in version 0.4.
Other unrelated projects named RhinoMCP are not interchangeable with it. The public
host API is accessed without an assembly dependency so a missing package cannot
prevent Crayon from loading. See [McNeel's platform documentation](https://mcneel.github.io/RhinoAI/docs/).

## Source layout

| Folder | Responsibility |
| --- | --- |
| `Plugin/` | Rhino plugin registration, lifecycle and command |
| `Drawing/` | Sketch state, pointer input, conduits, brush rendering, comments, saved views and shape recognition |
| `UI/` | Docked sidebar hosts, viewport bars, popups and shared painting |
| `UI/Web/` | Embedded sidebar and assistant pages |
| `Agent/` | Conversations, attachments, RhinoMCP discovery and session configuration |
| `Agent/Providers/` | Claude and Codex CLI transport adapters |
| `Infrastructure/` | Shared JSON serialization |
| `Mac/` | What Rhino for Mac needs in place of WPF and Win32: drawing, display scale and pen, programs and paths. Compiled into the Mac build only (`#if MAC`) |
| `Assets/Brand/` | Official Crayon logo files copied from `design-ui-ux` |
| `scripts/` | Build and headless UI validation |

Logical embedded-resource names stay stable when files move. The plugin GUID and panel
GUID also remain unchanged. The design reference is
`../design-ui-ux/rhino-sketching-tool-crayon-design-ui-ux/design/`.

## Validation

```powershell
.\scripts\Build.ps1 -Stage
node .\scripts\verify-ui.mjs
..\tests\Geometry\run.ps1
dotnet build ..\tests\chat-protocol\ChatProtocol.csproj -c Release
& ..\tests\chat-protocol\bin\Release\net48\ChatProtocol.exe (Get-Command node).Source ..\tests\chat-protocol\mock-cli.js
```

The UI smoke test uses installed Chrome (or `CHROME_PATH`), an isolated temporary profile,
and the actual embedded HTML. It checks provider selection, attachment actions, composer
height, named-view selection and responsive sidebar widths. Screenshots go to
`bin/UiValidation`. It does not send assistant prompts or modify accounts.

[`../tests/Native/README.md`](../tests/Native/README.md) describes the isolated Rhino
integration test for capture/restore, sketch isolation, erasing, save/reopen and viewport
bar bounds. It uses a new blank Rhino session and exits that session after testing.
