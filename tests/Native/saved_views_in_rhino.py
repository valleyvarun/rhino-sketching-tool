# Run only in a NEW Rhino process with /scheme=CrayonValidation /notemplate (see README.md).
#
# The saved views of the Layers tab's Views section, and what a ticked one sends to the
# agent: its tick (AnnotationGroups), its camera in the prompt's context (DrawingContext)
# and the picture of the model seen from it (rhino-8-plugin/Drawing/ViewPictures.cs), which
# must show the saved view and leave the viewport exactly where the user had it.
#
# Makes no model requests. A failed check does not stop the ones after it. Results go to
# bin/saved-views.log, the pictures beside it.
import os
import json
import shutil
import traceback
import System
import Rhino
from System.Reflection import Assembly, BindingFlags
from Rhino.Geometry import Box, Interval, Plane, Point3d

root = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
plugin_bin = os.path.join(root, "rhino-{0}-plugin".format(Rhino.RhinoApp.Version.Major), "bin")
output = os.path.join(root, "tests", "Native", "bin")
if not os.path.isdir(output):
    os.makedirs(output)
log = open(os.path.join(output, "saved-views.log"), "w")
state = {"passed": 0, "failed": 0}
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


controller = None
controller_type = None
doc = None
try:
    write("Rhino process " + str(System.Diagnostics.Process.GetCurrentProcess().Id))
    staged = os.path.join(plugin_bin, "Validation", "RhinoSketchingTool.rhp")
    assembly = Assembly.LoadFile(staged)
    check(os.path.normcase(assembly.Location) == os.path.normcase(staged), "Testing the staged Crayon assembly")

    def typ(name):
        return assembly.GetType("RhinoSketchingTool." + name, True)

    controller_type = typ("SketchController")

    def static(type_name, method, *args):
        methods = [m for m in typ(type_name).GetMethods(flags) if m.Name == method and len(m.GetParameters()) == len(args)]
        if len(methods) != 1:
            raise Exception("Ambiguous or missing method " + type_name + "." + method)
        found = methods[0]
        return found.Invoke(None if found.IsStatic else controller, System.Array[System.Object](list(args)))

    def call(method, *args):  # on the controller, or one of its static methods
        return static("SketchController", method, *args)

    def field(obj, name):
        return obj.GetType().GetField(name, flags).GetValue(obj)

    def prop(obj, name):
        return obj.GetType().GetProperty(name, flags).GetValue(obj, None)

    def ticked(target=None):
        return sorted(str(key) for key in field(static("AnnotationGroups", "Read", target or doc), "Views"))

    def tick(key):
        static("AnnotationGroups", "ToggleView", doc, key)

    def counts(target=None):
        return list(static("DrawingContext", "GroupCounts", target or doc))

    def snapshot():
        return static("DrawingContext", "Capture", doc)

    def context(shot=None):
        text = str(prop(shot or snapshot(), "Text"))
        return json.loads(text.split("<crayon_drawing_context>\n")[1].split("\n</crayon_drawing_context>")[0])

    def refs(shot=None):
        return list(field(shot or snapshot(), "Views"))

    def info(name):
        return doc.NamedViews[doc.NamedViews.FindByName(name)]

    def key_of(name):
        return str(call("NamedViewKey", info(name)))

    def name_of(key):
        return call("NamedViewName", doc, key)

    def near(listed, point, tolerance=1e-6):
        return Point3d(listed[0], listed[1], listed[2]).DistanceTo(point) < tolerance

    def camera_now():
        return (viewport.CameraLocation, viewport.CameraDirection, viewport.CameraUp, viewport.CameraTarget,
                viewport.IsParallelProjection, viewport.Camera35mmLensLength)

    def same_camera(a, b):
        span = max(1.0, a[0].DistanceTo(a[3]))
        return (a[0].DistanceTo(b[0]) < span * 1e-9 and (a[1] - b[1]).Length < max(1e-12, a[1].Length * 1e-9) and
                (a[2] - b[2]).Length < 1e-9 and a[3].DistanceTo(b[3]) < span * 1e-9 and
                a[4] == b[4] and (a[4] or abs(a[5] - b[5]) < 1e-6))

    def same_plane(a, b, tolerance=1e-9):
        return (a.Origin.DistanceTo(b.Origin) < tolerance and (a.XAxis - b.XAxis).Length < tolerance and
                (a.YAxis - b.YAxis).Length < tolerance)

    def look(target, camera):
        viewport.SetCameraLocations(target, camera)
        view.Redraw()

    def picturing():
        return controller_type.GetProperty("PicturingView", flags).GetValue(None, None)

    def difference(a, b):
        # How unlike two pictures of one size are: the mean difference of a channel, over a grid of samples.
        total = 0
        count = 0
        for i in range(48):
            for j in range(28):
                x = int((i + 0.5) * a.Width / 48)
                y = int((j + 0.5) * a.Height / 28)
                p = a.GetPixel(x, y)
                q = b.GetPixel(x, y)
                total += abs(int(p.R) - int(q.R)) + abs(int(p.G) - int(q.G)) + abs(int(p.B) - int(q.B))
                count += 3
        return float(total) / count

    candidate = Rhino.RhinoDoc.ActiveDoc
    scheme = "/scheme=crayonvalidation" in System.Environment.CommandLine.lower()
    blank = candidate is not None and candidate.Objects.Count == 0 and candidate.NamedViews.Count == 0
    check(scheme, "Dedicated validation process scheme")
    check(blank, "New isolated blank document")
    if not (scheme and blank):
        raise Exception("Not the dedicated test process: nothing was touched")
    doc = candidate
    controller = System.Activator.CreateInstance(controller_type)
    view = doc.Views.ActiveView
    viewport = view.ActiveViewport
    if not viewport.IsPerspectiveProjection:
        viewport.SetProjection(Rhino.Display.DefinedViewportProjection.Perspective, "Perspective", False)
    shaded = Rhino.Display.DisplayModeDescription.GetDisplayMode(Rhino.Display.DisplayModeDescription.ShadedId)
    viewport.DisplayMode = shaded
    viewport.Size = System.Drawing.Size(1200, 700)
    box = doc.Objects.AddBrep(Box(Plane.WorldXY, Interval(-5, 5), Interval(-5, 5), Interval(0, 10)).ToBrep())
    check(box != System.Guid.Empty, "A box to look at")
    bounds = doc.Objects.BoundingBox
    bounds.Inflate(60)
    viewport.SetClippingPlanes(bounds)
    call("StartPainting")

    # ---------------------------------------------------------------- two saved views
    write("-- saved views and their ticks")
    look(Point3d(0, 0, 5), Point3d(30, -30, 22))
    front = call("CaptureView", "Front door")
    look(Point3d(0, 0, 5), Point3d(-8, 36, 30))
    roof = call("CaptureView", "Roof")
    check(front == "Front door" and roof == "Roof" and doc.NamedViews.Count == 2, "Two views are saved as Rhino Named Views")
    front_key = key_of(front)
    roof_key = key_of(roof)
    check(front_key != roof_key and call("NamedViewIndex", doc, front_key) >= 0, "Each has a key of its own")

    check(ticked() == [] and counts()[2] == 0, "No saved view is ticked for the agent to begin with")
    check("views" not in context(), "... and a prompt then says nothing of views")
    tick(front_key)
    check(ticked() == [front_key] and counts()[2] == 1, "A tick is kept, and counted for the Agent tab")
    check(len(counts()) == 3, "The counter gives sketch groups, comment groups and saved views")

    shot = snapshot()
    taken = refs(shot)
    said = context(shot)
    check(len(taken) == 1 and str(field(taken[0], "Key")) == front_key and str(field(taken[0], "Name")) == "Front door",
          "A prompt takes the ticked view along")
    check(str(field(taken[0], "PictureName")) == "view-1-Front-door", "... with a name for its picture's file")
    entry = said["views"][0]
    saved = info(front).Viewport
    check(entry["name"] == "Front door" and entry["projection"] == "perspective", "The context names the view and its projection")
    check(near(entry["cameraLocation"], saved.CameraLocation) and near(entry["cameraTarget"], saved.TargetPoint),
          "... and gives its camera in world coordinates")
    check("cameraDirection" in entry and "cameraUp" in entry and entry.get("lensLength", 0) > 0, "... with direction, up and lens")
    check("picture" not in entry and "viewNote" in said, "No picture is named before one has been made")

    # --------------------------------------------------------------------- the picture
    write("-- the picture of a saved view")
    look(Point3d(2, 1, 3), Point3d(40, 12, 9))  # where the user is: in neither saved view
    check(call("ViewKeyFor", doc, viewport) is None, "The viewport is in no saved view")
    before = camera_now()
    cplane = viewport.ConstructionPlane()
    doc.Modified = False
    path = call("PictureView", doc, front_key, output, "saved-view-front")
    check(path is not None and os.path.isfile(str(path)), "A picture of the saved view is made")
    check(same_camera(before, camera_now()), "The viewport's camera is where the user had it")
    check(same_plane(cplane, viewport.ConstructionPlane()), "... and so is its construction plane")
    check(doc.NamedViews.Count == 2, "... and no view is added to Named Views")
    check(not picturing(), "Crayon's tools are drawn again afterwards")
    check(call("ViewKeyFor", doc, viewport) is None, "The viewport is not taken to be in the pictured view")
    note("the document asks to be saved after a picture", doc.Modified)
    back = viewport.PopViewProjection()
    note("an earlier view was left on the viewport's list (Undo View Change)", back)
    if back:
        note("... and going back to it moved the camera", not same_camera(before, camera_now()))
        look(Point3d(2, 1, 3), Point3d(40, 12, 9))
        before = camera_now()

    if path is not None and os.path.isfile(str(path)):
        picture = System.Drawing.Bitmap(str(path))
        try:
            aspect = saved.FrustumAspect
            note("the picture's size", str(picture.Width) + " x " + str(picture.Height) + ", the saved view's aspect " + str(aspect))
            check(max(picture.Width, picture.Height) == 1280 and abs(picture.Height - picture.Width / aspect) <= 1.5,
                  "It is 1280 pixels along its longer side, in the saved view's proportions")
            size = System.Drawing.Size(picture.Width, picture.Height)
            here = view.CaptureToBitmap(size, False, False, False)  # from where the user is
            call("RestoreView", front)
            view.Redraw()
            there = view.CaptureToBitmap(size, False, False, False)  # with the viewport really in the saved view
            try:
                here.Save(os.path.join(output, "saved-view-user-camera.png"), System.Drawing.Imaging.ImageFormat.Png)
                there.Save(os.path.join(output, "saved-view-front-restored.png"), System.Drawing.Imaging.ImageFormat.Png)
                unlike_there = difference(picture, there)
                unlike_here = difference(picture, here)
                note("unlike the restored view (0 = the same picture)", unlike_there)
                note("unlike the user's own camera", unlike_here)
                check(unlike_there < 3, "The picture shows the model as the saved view sees it")
                check(unlike_here > unlike_there + 3, "... and not as the viewport's own camera saw it")
            finally:
                here.Dispose()
                there.Dispose()
        finally:
            picture.Dispose()

    # A viewport that is in a saved view is still in it after a picture of another.
    call("RestoreView", roof)
    view.Redraw()
    check(str(call("ViewKeyFor", doc, viewport)) == roof_key, "The viewport is in Roof")
    before = camera_now()
    again = call("PictureView", doc, front_key, output, "saved-view-front-from-roof")
    check(again is not None and same_camera(before, camera_now()), "A picture of another view leaves it there")
    check(str(call("ViewKeyFor", doc, viewport)) == roof_key and prop(controller, "CurrentViewName") == "Roof",
          "... and it is still taken to be in Roof")

    # A parallel saved view, pictured from a perspective viewport.
    viewport.SetProjection(Rhino.Display.DefinedViewportProjection.Top, "Top", False)
    view.Redraw()
    plan = call("CaptureView", "Plan")
    plan_key = key_of(plan)
    check(info(plan).Viewport.IsParallelProjection, "A parallel view is saved")
    viewport.SetProjection(Rhino.Display.DefinedViewportProjection.Perspective, "Perspective", False)
    look(Point3d(2, 1, 3), Point3d(40, 12, 9))
    before = camera_now()
    flat = call("PictureView", doc, plan_key, output, "saved-view-plan")
    check(flat is not None and os.path.isfile(str(flat)), "A parallel saved view is pictured from a perspective viewport")
    check(viewport.IsPerspectiveProjection and same_camera(before, camera_now()), "... which is in perspective, and in its place, afterwards")
    tick(plan_key)
    check(context()["views"][1]["projection"] == "parallel" and "lensLength" not in context()["views"][1],
          "The context says a parallel view is parallel, without a lens")
    tick(plan_key)

    # ------------------------------------------------------------ what a prompt does
    write("-- sending")
    shot = snapshot()
    made = list(static("Agent", "ViewPictures", doc, shot))
    files = [str(prop(attachment, "Path")) for attachment in made]
    try:
        if check(len(made) == 1 and os.path.isfile(files[0]) and prop(made[0], "IsImage"), "Sending makes the picture, as an image attachment"):
            named = context(shot)["views"][0].get("picture")
            check(named == str(prop(made[0], "Name")) and str(named).startswith("view-1-Front-door."), "... and the prompt names that file")
            check(os.path.basename(os.path.dirname(os.path.dirname(files[0]))) == "view-pictures", "... kept in a folder of Crayon's own")
            note("the picture sent", files[0] + ", " + str(os.path.getsize(files[0])) + " bytes")
    finally:
        for made_file in files:
            shutil.rmtree(os.path.dirname(made_file), True)  # the folder made for this one prompt

    static("AnnotationGroups", "HideUsedGroups", doc, System.Array[System.Int32]([]), System.Array[System.Int32]([]),
           System.Array[System.String]([front_key]))
    check(ticked() == [], "A view a prompt took along is unticked once the prompt has gone through")

    # ------------------------------------------------------------------ rename, delete
    write("-- rename and delete")
    tick(front_key)
    check(call("RenameView", front_key, "Entrance") and name_of(front_key) == "Entrance", "A saved view is renamed")
    check(ticked() == [front_key] and key_of("Entrance") == front_key, "... and keeps its key and its tick")
    check(call("RenameView", roof_key, "Entrance") and name_of(roof_key) == "Entrance (2)", "A name another view has is given a number")
    check(not call("RenameView", front_key, "   ") and name_of(front_key) == "Entrance", "An empty name is refused")

    tick(roof_key)
    tick(plan_key)
    look(Point3d(0, 0, 5), Point3d(20, 20, 20))
    extra = []
    for n in range(4):
        extra.append(key_of(call("CaptureView", "Extra " + str(n + 1))))
        tick(extra[-1])
    taken = refs()
    names = [field(view_ref, "PictureName") for view_ref in taken]
    check(len(taken) == 7 and counts()[2] == 7, "Seven ticked views all go to the agent")
    check([name is not None for name in names] == [True] * 6 + [False], "Six go with a picture, any further ones as their cameras only")
    check(len(set(str(name) for name in names[:6])) == 6, "The pictures' files have names of their own")
    check([view["name"] for view in context()["views"]] == [doc.NamedViews[i].Name for i in range(doc.NamedViews.Count)],
          "They are listed in the order of Rhino's Named Views")

    check(call("DeleteView", "Plan"), "A saved view is deleted")
    check(len(refs()) == 6 and counts()[2] == 6, "It is no longer sent")
    check(call("PictureView", doc, plan_key, output, "saved-view-gone") is None, "There is no picture of a view that is gone")
    tick(extra[3])  # any tick or untick clears away the ticks of views that are gone
    check(plan_key not in ticked() and len(ticked()) == 5, "Its tick goes when the ticks are next changed")

    # ---------------------------------------------------------------- save and reopen
    write("-- save and reopen")
    kept = ticked()
    path = os.path.join(output, "saved-views.3dm")
    options = Rhino.FileIO.FileWriteOptions()
    options.SuppressDialogBoxes = True
    check(doc.WriteFile(path, options), "The model saves")
    reopened = Rhino.RhinoDoc.OpenHeadless(path)
    try:
        check(reopened is not None and ticked(reopened) == kept, "The ticks are in the 3dm file")
        check(all(call("NamedViewIndex", reopened, key) >= 0 for key in kept), "... and still name their views when it is opened")
        check(counts(reopened)[2] == len(kept), "... so the same views go to the agent")
    finally:
        if reopened is not None:
            reopened.Dispose()
except:
    state["failed"] += 1
    write(traceback.format_exc())
finally:
    write(str(state["passed"]) + " saved view checks passed, " + str(state["failed"]) + " failed.")
    try:
        if controller is not None:
            controller_type.GetMethod("Shutdown", flags).Invoke(controller, None)
    except:
        write(traceback.format_exc())
    if doc is not None:
        doc.Modified = False
    log.close()
