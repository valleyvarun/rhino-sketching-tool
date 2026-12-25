# Run only in a NEW Rhino process with /scheme=CrayonValidation /notemplate (see README.md).
#
# The grid that marks a picked drawing plane (rhino-8-plugin/Drawing/PlaneGrid.cs): that it
# is there with every tool and method while Crayon is on, a hidden object except with the
# Select tool, that with Select a click on it is left to Rhino, that the drawing plane
# follows it when it is moved the way the gumball moves things, that Undo takes such a
# move back, and that it leaves nothing behind in the document or in a saved file.
#
# The grid is only ever touched while no command is running, so the checks are made from
# a timer, after this script (which is a command to Rhino) has ended. The last step
# closes this Rhino. Results go to bin/plane-grid.log, pictures of the viewport beside it.
import os
import math
import traceback
import System
import Rhino
import Eto
from System.Reflection import Assembly, BindingFlags
from Rhino.Geometry import Box, Interval, Plane, Point3d, PolylineCurve, Transform, Vector3d

root = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
plugin_bin = os.path.join(root, "rhino-{0}-plugin".format(Rhino.RhinoApp.Version.Major), "bin")
output = os.path.join(root, "tests", "Native", "bin")
if not os.path.isdir(output):
    os.makedirs(output)
log = open(os.path.join(output, "plane-grid.log"), "w")
state = {"passed": 0, "failed": 0, "step": 0, "done": False, "saves": 0}
ctx = {}
KEY = "Crayon.DrawingPlane"
flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance


def write(message):
    log.write(str(message) + "\n")
    log.flush()


def check(passed, description):
    if passed:
        state["passed"] += 1
        write("PASS " + description)
    else:
        state["failed"] += 1
        write("FAIL " + description)
    return passed


def note(description, value):
    write("INFO " + description + ": " + str(value))


def call(name, *args):
    methods = [m for m in controller_type.GetMethods(flags) if m.Name == name and len(m.GetParameters()) == len(args)]
    if len(methods) != 1:
        raise Exception("Ambiguous or missing method " + name)
    method = methods[0]
    return method.Invoke(None if method.IsStatic else controller, System.Array[System.Object](list(args)))


def get_field(name):
    return controller_type.GetField(name, flags).GetValue(controller)


def get_property(name):
    return controller_type.GetProperty(name, flags).GetValue(controller, None)


def set_property(name, value):
    controller_type.GetProperty(name).SetValue(controller, value, None)


def enum_value(name, value):
    return System.Enum.Parse(assembly.GetType("RhinoSketchingTool." + name), value)


def tool(name):
    set_property("Tool", enum_value("SketchTool", name))


def method(name):
    set_property("Method", enum_value("DrawMethod", name))


def sync():
    # What happens whenever Rhino is idle with no command running.
    call("SyncPlaneGrids")


def grids():
    found = doc.Objects.FindByUserString(KEY, "*", False, False, True, Rhino.DocObjects.ObjectType.Curve)
    return list(found) if found is not None else []


def the_grid():
    return doc.Objects.FindId(ctx["grid"])


def grid_points(obj):
    ok, polyline = obj.Geometry.TryGetPolyline()
    if not ok:
        raise Exception("The grid is not a polyline")
    return list(polyline)


def width_of(obj):
    points = grid_points(obj)
    return points[0].DistanceTo(points[1])


def screen(point):
    p = viewport.WorldToClient(point)
    return System.Drawing.Point(int(round(p.X)), int(round(p.Y)))


def press(point, shift=False, ctrl=False):
    used = call("PointerDown", view, point, shift, ctrl, System.Double(-1))
    call("PointerUp")
    return used


def same_plane(a, b, tolerance=1e-6):
    return (a.Origin.DistanceTo(b.Origin) < tolerance and
            a.XAxis.IsParallelTo(b.XAxis, 1e-6) == 1 and
            a.YAxis.IsParallelTo(b.YAxis, 1e-6) == 1)


def lies_in(point, plane, tolerance=1e-6):
    return abs(plane.DistanceTo(point)) < tolerance


def capture(name):
    view.Redraw()
    image = view.CaptureToBitmap(viewport.Size, shaded)
    try:
        image.Save(os.path.join(output, name), System.Drawing.Imaging.ImageFormat.Png)
    finally:
        image.Dispose()


def pick(target):
    # Ctrl + Shift + click on the box. A window that is not shown may have a view volume
    # that never reached the box: then the plane is put there the way the pick would.
    used = press(screen(target), True, True)
    picked = get_property("OnPickedFace")
    if not picked:
        note("the hit test missed (window not shown?): the plane is borrowed directly", used)
        call("BorrowPlane", doc, viewport, Plane(target, Vector3d.XAxis, Vector3d.YAxis))
        call("Refresh")
    return used and picked


def hidden_from_rhino(obj):
    # As a grid is with any tool but Select: nothing can select it, and Crayon draws it.
    return obj is not None and obj.IsHidden and not obj.IsSelectable(True, False, False, False)


def ordinary(obj):
    # As a grid is with Select: Rhino draws it, and a click picks it up.
    return obj is not None and not obj.IsHidden and obj.IsSelectable(True, False, False, False)


# ----------------------------------------------------------------------- the steps

def pick_a_face():
    set_property("Active", True)
    tool("Draw")
    method("Plane")
    ctx["before"] = viewport.ConstructionPlane()
    check(len(grids()) == 0 and not get_property("OnPickedFace"), "No grid before a face is picked")
    doc.Modified = False
    target = Point3d(1, 0.5, 10)
    check(pick(target), "Ctrl + Shift + click on the box picks its face")
    plane = viewport.ConstructionPlane()
    check(get_property("OnPickedFace"), "The plane is on the picked face")
    check(plane.Origin.DistanceTo(target) < 0.2 and plane.ZAxis.IsParallelTo(Vector3d.ZAxis, 1e-6) == 1, "... at the clicked point, facing up")
    found = grids()
    check(len(found) == 1, "One grid is in the document")
    grid = found[0]
    points = grid_points(grid)
    check(len(points) == 35 and points[0].DistanceTo(points[34]) < 1e-9, "... a closed polyline of 35 points")
    centre = Point3d((points[0].X + points[17].X) / 2, (points[0].Y + points[17].Y) / 2, (points[0].Z + points[17].Z) / 2)
    check(centre.DistanceTo(plane.Origin) < 1e-9 and all(lies_in(p, plane) for p in points), "... centred on the plane's origin and lying in it")
    through = [i for i in range(34) if Rhino.Geometry.Line(points[i], points[i + 1]).DistanceTo(plane.Origin, True) < 1e-9]
    check(len(through) == 2, "... its middle row and column cross at the plane's origin, under the dot")
    a = viewport.WorldToClient(points[0])
    b = viewport.WorldToClient(points[1])
    note("grid width on screen (pixels)", round(math.hypot(a.X - b.X, a.Y - b.Y), 1))
    note("grid width (model units)", round(width_of(grid), 4))
    attributes = grid.Attributes
    check(attributes.Name == "Crayon drawing plane" and attributes.LayerIndex == doc.Layers.CurrentLayerIndex and
          attributes.GetUserString(KEY) == viewport.Id.ToString(), "... named, on the current layer, tagged with its viewport")
    check(hidden_from_rhino(grid), "With the pen it is a hidden object: nothing can select it")
    capture("plane-grid-1-pen.png")
    check(get_field("planeGridFailures") == 0, "Painting the hidden grid gives no trouble")
    note("document marked as modified by the pick", doc.Modified)
    check(doc.UndoRecordingEnabled, "Undo recording is left on")
    ctx["plane"] = plane
    ctx["grid"] = grid.Id


def pen_does_not_select():
    centre = screen(ctx["plane"].Origin)
    call("Hover", view, centre)
    check(get_field("overPlaneGrid") == System.Guid.Empty, "With the pen, pointing at the grid's middle offers nothing")
    count = len(list(call("StrokeObjects", doc)))
    check(press(centre), "A click there with the pen is the pen's")
    check(the_grid().IsSelected(False) == 0, "... and does not select the grid")
    note("strokes added by that click (a dot is too short to be one)", len(list(call("StrokeObjects", doc))) - count)
    doc.Objects.UnselectAll()


def select_tool():
    tool("Select")
    grid = the_grid()
    check(ordinary(grid), "With Select the grid is an ordinary object that Rhino can pick up")
    check(grid.Id == ctx["grid"], "... the same grid")
    radius = call("GridDot", view)
    pickbox = Rhino.ApplicationSettings.ModelAidSettings.MousePickboxRadius
    scale = assembly.GetType("RhinoSketchingTool.Toolbar").GetMethod("Scale", flags).Invoke(None, System.Array[System.Object]([view]))
    note("Rhino's pick box radius (pixels)", pickbox)
    note("display scale", scale)
    note("the dot's radius (pixels)", round(radius, 2))
    check(radius <= max(pickbox, 2 * scale) + 1e-9, "... its dot no larger than the pick box")
    centre = screen(ctx["plane"].Origin)
    call("Hover", view, centre)
    check(get_field("overPlaneGrid") == ctx["grid"], "Pointing at the middle of the grid is noticed")
    capture("plane-grid-2-select.png")
    note("dot pictures made while the viewport was drawn", get_field("gridHandles").Count)
    check(get_field("planeGridFailures") == 0, "Painting the dot gives no trouble")
    call("Hover", view, System.Drawing.Point(centre.X + 60, centre.Y))
    check(get_field("overPlaneGrid") == System.Guid.Empty, "... and so is pointing away from it")
    check(not press(centre), "With Select a click on the dot is left to Rhino, which picks the grid up itself")
    # What Rhino's own pick then does (a call cannot click for Rhino):
    check(grid.Select(True) != 0 and the_grid().IsSelected(False) != 0, "The grid can be selected")
    call("Hover", view, centre)
    check(get_field("overPlaneGrid") == System.Guid.Empty, "... and a selected grid shows no dot: the gumball is there")


def gumball_and_move():
    grid = the_grid()
    plane = ctx["plane"]
    note("Rhino's Gumball is on", Rhino.ApplicationSettings.ModelAidSettings.AutoGumballEnabled)
    shown, gumball = doc.GetGumballPlane()
    note("gumball showing on the grid selected from a script", shown)
    if shown:
        note("gumball origin to grid centre (model units)", round(gumball.Origin.DistanceTo(plane.Origin), 6))
    capture("plane-grid-3-selected.png")
    # What a gumball drag does: the object replaced by a transformed one, as one step for Undo.
    turn = Transform.Rotation(math.radians(30), plane.XAxis, plane.Origin)
    lift = Transform.Translation(Vector3d(2, -1, 3))
    xform = lift * turn
    record = doc.BeginUndoRecord("Move drawing plane")
    moved = doc.Objects.Transform(grid, xform, True)
    doc.EndUndoRecord(record)
    check(moved == ctx["grid"], "A moved grid keeps its id")
    expected = Plane(plane)
    expected.Transform(xform)
    ctx["moved"] = expected


def plane_follows():
    expected = ctx["moved"]
    note("the plane had followed the grid by itself when Rhino was next idle", same_plane(viewport.ConstructionPlane(), expected))
    sync()
    check(same_plane(viewport.ConstructionPlane(), expected), "The drawing plane follows the moved grid")
    found = grids()
    check(len(found) == 1 and found[0].Id == ctx["grid"], "... which is still the one grid")
    note("the grid is still selected after the move", the_grid().IsSelected(False) != 0)
    tool("Draw")
    grid = the_grid()
    check(hidden_from_rhino(grid) and grid.IsSelected(False) == 0, "Taking up the pen lets go of the grid and hides it")
    half = width_of(grid) / 2
    path = [expected.PointAt(half * (0.5 + 0.08 * i), half * (0.5 - 0.05 * i)) for i in range(6)]
    used = call("PointerDown", view, screen(path[0]), False, False, System.Double(-1))
    for point in path[1:]:
        call("PointerMove", view, screen(point), System.Double(-1))
    call("PointerUp")
    strokes = list(call("StrokeObjects", doc))
    check(used and len(strokes) == 1, "The pen draws")
    if len(strokes) == 1:
        ok, polyline = strokes[0].Geometry.TryGetPolyline()
        check(ok and all(lies_in(p, expected) for p in polyline), "... on the plane where the grid now is")
    capture("plane-grid-4-moved.png")


def undo_and_redo():
    check(doc.Undo(), "Undo takes the stroke back")
    check(len(list(call("StrokeObjects", doc))) == 0, "... it is gone")
    check(doc.Undo(), "Undo again takes the move of the grid back")
    note("the grid Undo put back is hidden", the_grid().IsHidden)
    sync()
    check(same_plane(viewport.ConstructionPlane(), ctx["plane"]), "... and the drawing plane goes back with it")
    found = grids()
    check(len(found) == 1 and found[0].Id == ctx["grid"], "... with the one grid back where it was")
    check(hidden_from_rhino(the_grid()), "... hidden again, as it is with the pen")
    check(doc.Redo(), "Redo moves the grid again")
    sync()
    check(same_plane(viewport.ConstructionPlane(), ctx["moved"]), "... and the plane with it")
    check(hidden_from_rhino(the_grid()), "... still hidden")


def tools_and_methods():
    moved = ctx["moved"]
    shape = grid_points(the_grid())
    doc.Modified = False
    for name, shown in (("Erase", False), ("Select", True), ("Comment", False), ("Views", False), ("Draw", False)):
        tool(name)
        found = grids()
        grid = found[0] if len(found) == 1 else None
        check(grid is not None and grid.Id == ctx["grid"] and (ordinary(grid) if shown else hidden_from_rhino(grid)),
              "With " + name + " the grid is there, " + ("an ordinary object" if shown else "hidden from Rhino"))
        check(get_property("OnPickedFace") and same_plane(viewport.ConstructionPlane(), moved), "... and the picked plane stays")
    for name in ("Surface", "Cursor", "View", "Plane"):
        method(name)
        found = grids()
        check(len(found) == 1 and found[0].Id == ctx["grid"] and same_plane(viewport.ConstructionPlane(), moved),
              "Drawing method " + name + ": the grid and the picked plane stay")
    again = grid_points(the_grid())
    check(len(again) == len(shape) and all(a.DistanceTo(b) < 1e-9 for a, b in zip(again, shape)), "... the same grid throughout")
    check(not doc.Modified, "The grid hidden and shown does not make the file ask to be saved")
    check(doc.Objects.Show(ctx["grid"], True), "Rhino's Show unhides it")
    sync()
    check(hidden_from_rhino(the_grid()), "... and with the pen it is hidden again")


def copies_scale_and_squash():
    check(pick(Point3d(-2, 1, 10)), "A face is picked again")
    found = grids()
    check(len(found) == 1, "... with its grid")
    grid = found[0]
    ctx["grid"] = grid.Id
    plane = viewport.ConstructionPlane()
    ctx["plane"] = plane
    width = width_of(grid)
    tool("Select")

    copy = doc.Objects.Duplicate(the_grid())
    check(copy != System.Guid.Empty and len(grids()) == 2, "A copy of the grid is made")
    sync()
    found = grids()
    check(len(found) == 1 and found[0].Id == ctx["grid"], "... and removed: a copy is not a plane")

    doc.Objects.Transform(the_grid(), Transform.Scale(plane.Origin, 2.0), True)
    sync()
    check(same_plane(viewport.ConstructionPlane(), plane), "Scaling the grid leaves the plane where it is")
    check(abs(width_of(the_grid()) - 2 * width) < 1e-9, "... and the grid twice the size")
    tool("Draw")
    tool("Select")
    found = grids()
    check(len(found) == 1 and abs(width_of(found[0]) - 2 * width) < 1e-9, "... which it still is after the pen is taken up and put down")
    ctx["grid"] = found[0].Id

    squashed = [p - plane.YAxis * ((p - plane.Origin) * plane.YAxis) for p in grid_points(found[0])]
    check(doc.Objects.Replace(ctx["grid"], PolylineCurve(System.Array[Point3d](squashed))), "The grid is squashed into a line")
    sync()
    found = grids()
    check(len(found) == 1, "... and replaced by one grid")
    points = grid_points(found[0])
    check(len(points) == 35 and abs(points[0].DistanceTo(points[1]) - 2 * width) < 1e-9 and
          abs(points[0].DistanceTo(points[16]) - 2 * width) < 1e-9 and same_plane(viewport.ConstructionPlane(), plane), "... a whole one, on the same plane")
    ctx["grid"] = found[0].Id


def saving():
    path = os.path.join(output, "plane-grid.3dm")
    options = Rhino.FileIO.FileWriteOptions()
    options.SuppressAllInput = True
    options.SuppressDialogBoxes = True
    the_grid().Select(True)
    sync()
    check(doc.WriteFile(path, options), "The model saves")
    note("save events Rhino raised for that", state["saves"])
    note("grids in the document right after the save", len(grids()))
    sync()
    found = grids()
    check(len(found) == 1, "After the save the grid is in the document again")
    if len(found) == 1:
        check(found[0].IsSelected(False) != 0, "... selected, as it was")
        ctx["grid"] = found[0].Id
    saved = Rhino.FileIO.File3dm.Read(path)
    try:
        tagged = [o for o in saved.Objects if o.Attributes.GetUserString(KEY) is not None]
        note("objects in the saved file", saved.Objects.Count)
        check(len(tagged) == 0, "... and it is not in the saved file")
    finally:
        saved.Dispose()
    doc.Objects.UnselectAll()
    sync()


def delete_and_undo():
    plane = ctx["plane"]
    record = doc.BeginUndoRecord("Delete drawing plane")
    deleted = doc.Objects.Delete(the_grid(), True)
    doc.EndUndoRecord(record)
    sync()
    check(deleted and not get_property("OnPickedFace") and len(grids()) == 0, "Deleting the grid (with Select) gives the plane back")
    check(same_plane(viewport.ConstructionPlane(), ctx["before"]), "... the viewport's own plane is in place again")
    check(doc.Undo(), "Undo brings the deleted grid back")
    sync()
    check(get_property("OnPickedFace") and len(grids()) == 1, "... and with it the picked plane")
    check(same_plane(viewport.ConstructionPlane(), plane), "... where it was")
    ctx["grid"] = grids()[0].Id if len(grids()) == 1 else ctx["grid"]


def own_plane():
    # The user sets the construction plane themselves (Rhino's CPlane command): theirs stands.
    own = Plane(Point3d(0, 0, 2), Vector3d.XAxis, Vector3d.YAxis)
    construction = viewport.GetConstructionPlane()
    construction.Plane = own
    viewport.SetConstructionPlane(construction)
    sync()
    check(len(grids()) == 0, "A construction plane set in Rhino takes the grid away: strokes no longer go on the picked plane")
    check(same_plane(viewport.ConstructionPlane(), own), "... and stays where the user put it")
    call("BackToGrid")
    check(not get_property("OnPickedFace") and same_plane(viewport.ConstructionPlane(), own), "... also when the picked plane is given back")


def leave():
    tool("Draw")
    check(pick(Point3d(1, 0.5, 10)) and len(grids()) == 1, "A face is picked once more")
    call("BackToSelect", False)
    check(str(get_property("Tool")) == "Select" and len(grids()) == 1 and ordinary(grids()[0]), "Esc puts the pen down: the grid stays, now selectable")
    tool("Draw")
    check(len(grids()) == 1 and hidden_from_rhino(grids()[0]), "The pen again: the grid hidden again")
    set_property("Active", False)
    check(len(grids()) == 0, "Crayon off: no grid is left in the document")
    check(same_plane(viewport.ConstructionPlane(), ctx["before"]), "... and the viewport's own plane is back")
    note("failures counted by the grid code itself", get_field("planeGridFailures"))


steps = [pick_a_face, pen_does_not_select, select_tool, gumball_and_move, plane_follows, undo_and_redo,
         tools_and_methods, copies_scale_and_squash, saving, delete_and_undo, own_plane, leave]


def finish():
    state["done"] = True
    try:
        timer.Stop()
    except:
        pass
    try:
        set_property("Active", False)
        call("Shutdown")
    except:
        write(traceback.format_exc())
    write(str(state["passed"]) + " plane grid checks passed, " + str(state["failed"]) + " failed.")
    try:
        if doc is not None:
            doc.Modified = False
    except:
        pass
    log.close()
    Rhino.RhinoApp.Exit()


def tick(sender, e):
    if state["done"] or Rhino.Commands.Command.InCommand():
        return  # the script that started this is still a running command
    index = state["step"]
    if not ready or index >= len(steps):
        finish()
        return
    state["step"] = index + 1
    write("-- " + steps[index].__name__)
    try:
        steps[index]()
    except:
        state["failed"] += 1
        write(traceback.format_exc())


def count_save(sender, e):
    state["saves"] += 1


doc = None
ready = False
try:
    write("Rhino process " + str(System.Diagnostics.Process.GetCurrentProcess().Id))
    staged = os.path.join(plugin_bin, "Validation", "RhinoSketchingTool.rhp")
    assembly = Assembly.LoadFile(staged)
    check(os.path.normcase(assembly.Location) == os.path.normcase(staged), "Testing the staged Crayon assembly")
    controller_type = assembly.GetType("RhinoSketchingTool.SketchController", True)
    controller = System.Activator.CreateInstance(controller_type)

    candidate = Rhino.RhinoDoc.ActiveDoc
    scheme = "/scheme=crayonvalidation" in System.Environment.CommandLine.lower()
    blank = candidate is not None and candidate.Objects.Count == 0
    check(scheme, "Dedicated validation process scheme")
    check(blank, "New isolated blank document")
    if scheme and blank:
        doc = candidate
        view = doc.Views.ActiveView
        viewport = view.ActiveViewport
        if not viewport.IsPerspectiveProjection:
            viewport.SetProjection(Rhino.Display.DefinedViewportProjection.Perspective, "Perspective", False)
        shaded = Rhino.Display.DisplayModeDescription.GetDisplayMode(Rhino.Display.DisplayModeDescription.ShadedId)
        viewport.DisplayMode = shaded
        viewport.Size = System.Drawing.Size(1200, 700)
        box = doc.Objects.AddBrep(Box(Plane.WorldXY, Interval(-5, 5), Interval(-5, 5), Interval(0, 10)).ToBrep())
        check(box != System.Guid.Empty, "A box to pick a face of")
        viewport.SetCameraLocations(Point3d(0, 0, 6), Point3d(26, -34, 34))
        bounds = doc.Objects.BoundingBox
        bounds.Inflate(20)
        viewport.SetClippingPlanes(bounds)
        view.Redraw()
        Rhino.RhinoDoc.BeginSaveDocument += count_save
        call("StartPainting")
        ready = True
except:
    state["failed"] += 1
    write(traceback.format_exc())

timer = Eto.Forms.UITimer()
timer.Interval = 0.6
timer.Elapsed += tick
timer.Start()
