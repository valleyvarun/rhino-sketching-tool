# Run in a NEW Rhino process with /scheme=CrayonValidation /notemplate.
# Use the command for comment_files_in_rhino.py in README.md with this filename.
# Exercises Crayon against real document objects, instances and viewport rays.
import os
import traceback
import Rhino
import System
from System.Reflection import Assembly, BindingFlags
from Rhino.DocObjects import ObjectAttributes
from Rhino.Geometry import (BoundingBox, Box, Extrusion, GeometryBase, InstanceReferenceGeometry,
                            Interval, Mesh, Plane, Point3d, Rectangle3d, Sphere, SubD, Transform, Vector3d)

root = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
plugin_bin = os.path.join(root, "rhino-{0}-plugin".format(Rhino.RhinoApp.Version.Major), "bin")
output = os.path.join(root, "tests", "Native", "bin")
if not os.path.isdir(output):
    os.makedirs(output)
log = open(os.path.join(output, "blocks.log"), "w")
state = {"passed": 0, "failed": 0}
flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance
controller = doc = None
empty = System.Guid.Empty
move = Transform.Translation
origin = Point3d.Origin
top = Vector3d.ZAxis


def write(message):
    log.write(str(message) + "\n")
    log.flush()


def check(ok, description):
    state["passed" if ok else "failed"] += 1
    write(("PASS " if ok else "FAIL ") + description)
    return ok


def require(ok, description):
    if not check(ok, description):
        raise Exception(description)


def call(name, *args):
    methods = [m for m in kind.GetMethods(flags) if m.Name == name and len(m.GetParameters()) == len(args)]
    if len(methods) != 1:
        raise Exception("Ambiguous or missing controller method " + name)
    m = methods[0]
    return m.Invoke(None if m.IsStatic else controller, System.Array[System.Object](list(args)))


def field(obj, name):
    return obj.GetType().GetField(name, flags).GetValue(obj)


def choose(name, value):
    prop = kind.GetProperty(name)
    prop.SetValue(controller, System.Enum.Parse(prop.PropertyType, value), None)


def attrs(layer):
    a = ObjectAttributes()
    a.LayerIndex = layer
    return a


def block(name, geometry, layer):
    index = doc.InstanceDefinitions.Add(name, "", origin, System.Array[GeometryBase](geometry),
                                        System.Array[ObjectAttributes]([attrs(layer) for g in geometry]))
    if index < 0:
        raise Exception("Couldn't create definition " + name)
    return index


def ref(index, xform):
    return InstanceReferenceGeometry(doc.InstanceDefinitions[index].Id, xform)


def group(name, objects):
    require(doc.Groups.Add(name, System.Array[System.Guid](objects)) >= 0, "Created " + name)


def box(x, y, height):
    return Box(Plane.WorldXY, Interval(x - 4, x + 4), Interval(y - 3, y + 3), Interval(0, height)).ToBrep()


def screen(point):
    p = viewport.WorldToClient(point)
    return System.Drawing.Point(int(round(p.X)), int(round(p.Y)))


def face(xform, height):
    # A transformed face's normal is perpendicular to both transformed tangents,
    # including when the nested transforms produce shear or reverse handedness.
    n = Vector3d.CrossProduct(xform * Vector3d.XAxis, xform * Vector3d.YAxis)
    n.Unitize()
    return Plane(xform * Point3d(0, 0, height), -n if n.Z < 0 else n)


def expected(plane):
    # The actual ray is through the nearest whole pixel to the target.
    ray = viewport.ClientToWorld(screen(plane.Origin))
    return ray.PointAt(-plane.DistanceTo(ray.From) / (ray.Direction * plane.ZAxis))


def aim(label, plane, owner):
    result = call("AimAt", view, screen(plane.Origin))
    if not check(result is not None and field(result, "Object") == owner, label + " identifies the placed object"):
        if result is not None:
            write("INFO expected %s, got %s at %s" % (owner, field(result, "Object"), field(result, "Point")))
        return None
    check(field(result, "Point").DistanceTo(expected(plane)) < 0.001, label + " hits the visible face in world coordinates")
    check(field(result, "Normal") * plane.ZAxis > 0.99999, label + " has the correct world normal")
    return result


def pin(result):
    mark = System.Activator.CreateInstance(assembly.GetType("RhinoSketchingTool.Comment", True))
    for name in ("Point", "Normal", "Object"):
        mark.GetType().GetField(name, flags).SetValue(mark, field(result, name))
    mark.GetType().GetField("Number", flags).SetValue(mark, System.Int32(1))
    key = call("AddComment", doc, view, mark, "Check this face")
    stored = [item for item in call("ReadComments", doc) if field(item, "Id") == key]
    check(len(stored) == 1 and field(stored[0], "Object") == field(result, "Object") and
          field(stored[0], "Point").DistanceTo(field(result, "Point")) < 1e-7 and
          field(stored[0], "Normal") * field(result, "Normal") > 0.99999,
          "A saved comment retains the specific outer instance, world point and normal")


def pick(label, plane, shortcut=False):
    choose("Tool", "Draw")
    choose("Method", "Plane")
    if not shortcut:
        choose("Picking", "Face")
    used = call("PointerDown", view, screen(plane.Origin), shortcut, shortcut, System.Double(-1))
    call("PointerUp")
    actual = viewport.ConstructionPlane()
    check(used and kind.GetProperty("OnPickedFace").GetValue(controller, None) and
          actual.Origin.DistanceTo(expected(plane)) < 0.001 and actual.ZAxis * plane.ZAxis > 0.99999,
          label + " sets the drawing plane at the picked point with the correct normal")
    call("BackToGrid")


def drag(centre, half_width):
    choose("Tool", "Draw")
    choose("Method", "Surface")
    before = set(o.Id for o in call("StrokeObjects", doc))
    left = screen(centre - Vector3d(half_width, 0, 0))
    right = screen(centre + Vector3d(half_width, 0, 0))
    call("PointerDown", view, left, False, False, System.Double(-1))
    for x in range(left.X + 4, right.X + 1, 4):
        call("PointerMove", view, System.Drawing.Point(x, left.Y), System.Double(-1))
    call("PointerUp")
    strokes = []
    for obj in call("StrokeObjects", doc):
        if obj.Id not in before:
            ok, polyline = obj.Geometry.TryGetPolyline()
            if ok:
                strokes.append(list(polyline))
    return strokes


def draw(label, plane):
    strokes = drag(plane.Origin, 1.5)
    check(len(strokes) == 1 and len(strokes[0]) >= 3 and
          all(abs(plane.DistanceTo(p)) < 0.001 for p in strokes[0]),
          "Draw on Object follows " + label + " for the entire stroke")


def deep_assembly():
    # A group inside a definition, several enclosing blocks, then a group in
    # the document. Switching off the top member should reveal its sibling.
    cover_layer = doc.Layers.AddPath("Covers::Sheet")
    internal_group = doc.Groups.Add("Inside the definition")
    objects = System.Array[GeometryBase]([box(0, 0, 1), box(0, 0, 4)])
    attributes = [attrs(leaves), attrs(cover_layer)]
    for item in attributes:
        item.AddToGroup(internal_group)
    index = doc.InstanceDefinitions.Add("Grouped parts", "", origin, objects, System.Array[ObjectAttributes](attributes))
    require(index >= 0, "Created the grouped definition")
    transform = Transform.Identity
    for i in range(24):
        step = move(0.1, -0.04, 0.1) * Transform.Rotation(0.05, top, origin)
        index = block("Housing " + str(i), [ref(index, step)], middle)
        transform = step * transform
    shear = Transform.Identity
    shear.M20 = 0.27
    placement = move(-50, 0, 5) * shear
    placed = doc.Objects.AddInstanceObject(index, placement)
    group("Grouped assembly", [placed, plain])
    viewport.ZoomBoundingBox(BoundingBox(Point3d(-61, -10, 0), Point3d(-39, 10, 18)))
    view.Redraw()
    choose("Tool", "Comment")
    cover = face(placement * transform, 4)
    inside = face(placement * transform, 1)
    aim("Deeply nested cover", cover, placed)
    parent = doc.Layers[doc.Layers.FindByFullPath("Covers", -1)]
    parent.IsVisible = False
    parent.CommitChanges()
    aim("Underlying group member with the cover's parent layer off", inside, placed)
    parent.IsVisible = True
    parent.CommitChanges()
    aim("Restored cover", cover, placed)
    pick("Pick a face inside the deep assembly", cover)
    draw("a sheared assembly with 24 nested blocks", cover)


def linked_checks():
    # Load an actual external .3dm. A short placeholder makes it possible to
    # detect a stale target cache even when the instance id stays the same.
    path = os.path.join(output, "linked-" + System.Guid.NewGuid().ToString("N") + ".3dm")
    source = Rhino.FileIO.File3dm()
    try:
        source.Settings.ModelUnitSystem = doc.ModelUnitSystem
        source.Objects.AddBrep(box(0, 0, 4))
        require(source.Write(path, 8), "Wrote the external block model")
        reference = Rhino.FileIO.FileReference.CreateFromFullPath(path)
        table = doc.InstanceDefinitions
        for i, mode in enumerate([Rhino.DocObjects.InstanceDefinitionUpdateType.Linked,
                                  Rhino.DocObjects.InstanceDefinitionUpdateType.LinkedAndEmbedded]):
            name = "External " + str(mode)
            index = block(name, [box(0, 0, 1)], leaves)
            placement = move(50 + i * 15, 0, 5) * Transform.Rotation(0.25, Vector3d.YAxis, origin)
            instance = doc.Objects.AddInstanceObject(index, placement)
            group(name + " group", [instance, plain])
            viewport.ZoomBoundingBox(BoundingBox(Point3d(40, -8, 0), Point3d(75, 8, 15)))
            view.Redraw()
            choose("Tool", "Comment")
            aim(name + " before reload", face(placement, 1), instance)
            require(table.ModifySourceArchive(index, reference, mode, True), "Set block source for " + name)
            require(table.UpdateLinkedInstanceDefinition(index, path, True, True), "Loaded " + name)
            check(table[index].UpdateType == mode, "Kept the requested link type for " + name)
            visible = face(placement, 4)
            aim(name + " after reload", visible, instance)
            pick("Pick a face on " + name, visible)
            draw(name, visible)
    finally:
        source.Dispose()
        if os.path.isfile(path):
            os.remove(path)


def check_other_members(layer):
    sheet = Mesh.CreateFromPlane(Plane.WorldXY, Interval(-3, 3), Interval(-2, 2), 4, 4)
    surface = SubD.CreateFromMesh(sheet)
    require(surface is not None and surface.IsValid, "Created a planar SubD")
    sheet_index = block("SubD panel", [surface], layer)
    tilt = move(-8, 0, 9) * Transform.Rotation(0.25, Vector3d.YAxis, origin)
    part = doc.Objects.AddInstanceObject(sheet_index, tilt)

    # Two different members share a placement. A test of only the placement
    # matrix would join the upper mesh to the lower solid across the step.
    upper = Plane(Point3d(0, 0, 6), Vector3d.XAxis, Vector3d.YAxis)
    ledge = Mesh.CreateFromPlane(upper, Interval(0, 8), Interval(-3, 3), 2, 2)
    mixed = block("Mixed members", [box(-4, 0, 2), ledge], layer)
    pair = doc.Objects.AddInstanceObject(mixed, move(17, 0, 7) * Transform.Scale(Plane.WorldXY, 0.5, 0.5, 1))
    require(empty not in (part, pair), "Placed SubD and mixed blocks")
    group("Mixed geometry group", [part, pair])
    choose("Tool", "Comment")
    sheet_face = face(tilt, 0)
    aim("Grouped planar SubD block", sheet_face, part)
    aim("Solid in a mixed block", Plane(Point3d(15, 0, 9), top), pair)
    aim("Mesh in the same block", Plane(Point3d(19, 0, 13), top), pair)
    pick("Pick a face on a grouped SubD", sheet_face)
    draw("a grouped SubD", sheet_face)
    runs = drag(Point3d(17, 0, 9), 3.5)
    check(len(runs) == 2 and all(any(all(abs(p.Z - z) < 0.001 for p in run) for run in runs) for z in (9, 13)),
          "The same placement splits strokes between different solid and mesh members")


def check_perspective(plane, owner):
    original_mode = viewport.DisplayMode
    original_name = viewport.Name
    viewport.PushViewProjection()
    try:
        viewport.SetProjection(Rhino.Display.DefinedViewportProjection.Perspective, "Perspective", False)
        viewport.SetCameraLocations(plane.Origin, plane.Origin + Vector3d(11, -14, 26))
        modes = Rhino.Display.DisplayModeDescription
        viewport.DisplayMode = modes.GetDisplayMode(modes.ShadedId)
        view.Redraw()
        check(viewport.IsPerspectiveProjection and viewport.DisplayMode.Id == modes.ShadedId,
              "Shaded perspective viewport is active")
        choose("Tool", "Comment")
        aim("Oblique perspective of a nested block", plane, owner)
        pick("Oblique perspective face pick", plane)
        draw("a nested block in shaded perspective", plane)
    finally:
        viewport.PopViewProjection()
        viewport.DisplayMode = original_mode
        viewport.Name = original_name
        view.Redraw()


try:
    write("Rhino process " + str(System.Diagnostics.Process.GetCurrentProcess().Id))
    require("/scheme=crayonvalidation" in System.Environment.CommandLine.lower(), "Dedicated validation process")
    candidate = Rhino.RhinoDoc.ActiveDoc
    require(candidate is not None and candidate.Objects.Count == 0 and candidate.NamedViews.Count == 0,
            "New isolated blank document")
    doc = candidate
    staged = os.path.join(plugin_bin, "Validation", "RhinoSketchingTool.rhp")
    plugin = Rhino.PlugIns.PlugIn.Find(System.Guid("299a696b-aeb1-4c25-bd67-f6c04f5bed05"))
    assembly = plugin.GetType().Assembly if plugin is not None else Assembly.LoadFile(staged)
    write("Crayon assembly " + assembly.Location)
    with open(assembly.Location, "rb") as loaded, open(staged, "rb") as built:
        require(loaded.read() == built.read(), "Loaded Crayon matches the staged build")
    kind = assembly.GetType("RhinoSketchingTool.SketchController", True)
    controller = System.Activator.CreateInstance(kind)
    call("StartPainting")
    kind.GetProperty("Active").SetValue(controller, True, None)
    view = doc.Views.ActiveView
    viewport = view.ActiveViewport

    # One tilted solid nested three levels deep. The same definition occurs under
    # different outer placements, one mirrored, with ordinary geometry behind it.
    leaves = doc.Layers.AddPath("Assembly::Parts")
    middle = doc.Layers.AddPath("Assembly::Carriers")
    placements = doc.Layers.AddPath("Placements")
    leaf = block("Panel", [box(0, 0, 2)], leaves)
    tilt = move(1, -1, 0.75) * Transform.Rotation(0.43, Vector3d.YAxis, origin) * move(0, 0, -2)
    turn = move(-2, 0, 0.25) * Transform.Rotation(0.37, top, origin)
    carrier = block("Carrier", [ref(leaf, tilt)], middle)
    assembly_index = block("Assembly", [ref(carrier, turn)], middle)
    # Compression in Z makes the *local* ray to the front panel longer than
    # the world ray to the box behind it, reversing naive depth comparisons.
    mirror = move(-15, 8, 14) * Transform.Scale(Plane.WorldXY, -1.6, 0.85, 0.54)
    other = move(15, 8, 18) * Transform.Scale(Plane.WorldXY, 0.9, 1.3, 0.8)
    first = doc.Objects.AddInstanceObject(assembly_index, mirror, attrs(placements))
    second = doc.Objects.AddInstanceObject(assembly_index, other, attrs(placements))
    a, b = face(mirror * turn * tilt, 2), face(other * turn * tilt, 2)
    back = doc.Objects.AddBrep(box(a.Origin.X, a.Origin.Y, 12))
    behind = Plane(Point3d(a.Origin.X, a.Origin.Y, 12), top)

    # Two side-by-side copies of the same leaf under one instance. A single
    # stroke crossing the step should behave like drawing on separate objects.
    half = Transform.Scale(Plane.WorldXY, 0.5, 1.0, 1.0)
    steps = block("Steps", [ref(leaf, move(-2, 0, 4) * half), ref(leaf, move(2, 0, 0) * half)], middle)
    stairs = doc.Objects.AddInstanceObject(steps, move(0, 8, 8))
    mesh = Mesh.CreateFromPlane(Plane.WorldXY, Interval(-4, 4), Interval(-3, 3), 2, 2)
    mesh.Normals.ComputeNormals()
    mesh_block = block("Mesh", [mesh], leaves)
    mesh_xform = move(0, -9, 10) * Transform.Rotation(-0.31, Vector3d.XAxis, origin)
    panel = doc.Objects.AddInstanceObject(mesh_block, mesh_xform)
    mesh_face = face(mesh_xform, 0)
    plain = doc.Objects.AddBrep(box(-15, -9, 6))
    profile = Rectangle3d(Plane.WorldXY, Interval(11, 19), Interval(-12, -6)).ToNurbsCurve()
    sibling = doc.Objects.AddExtrusion(Extrusion.Create(profile, Plane.WorldXY, 5.0, True))
    ordinary = Plane(Point3d(-15, -9, 6), top)
    cap = Plane(Point3d(15, -9, 5), top)
    ball = block("Curved", [Sphere(origin, 3).ToBrep()], leaves)
    curved = doc.Objects.AddInstanceObject(ball, move(8, 0, 6))
    centre = Point3d(8, 0, 6)
    require(empty not in (first, second, back, stairs, panel, plain, sibling, curved), "All placements and loose solids added")
    group("Inner group", [plain, sibling])
    group("Outer group", [plain, sibling, first, panel])
    group("Overlapping group", [sibling, first, second, stairs, curved])
    require(doc.Objects.FindId(sibling).Attributes.GroupCount == 3, "An ordinary object belongs to all three groups")

    viewport.Size = System.Drawing.Size(1200, 760)
    viewport.SetProjection(Rhino.Display.DefinedViewportProjection.Top, "Top", True)
    viewport.SetCameraLocations(Point3d(0, 0, 10), Point3d(0, 0, 100))
    viewport.ZoomBoundingBox(BoundingBox(Point3d(-25, -15, -3), Point3d(25, 15, 25)))
    view.Redraw()
    choose("Tool", "Comment")
    aim("Grouped solid", ordinary, plain)
    aim("Capped extrusion in overlapping groups", cap, sibling)
    on_ball = call("AimAt", view, screen(centre + Vector3d(1.2, 0.8, 2.6)))
    if check(on_ball is not None and field(on_ball, "Object") == curved, "A grouped block containing a curved Brep"):
        radius = field(on_ball, "Point") - centre
        check(abs(radius.Length - 3) < 0.001 and radius * field(on_ball, "Normal") > 2.999,
              "The pin and normal are on the true curved surface")
    result = aim("Mirrored nested solid in front of a separate object", a, first)
    if result is not None:
        pin(result)
    aim("Other placement of the same definition", b, second)
    aim("Grouped mesh block", mesh_face, panel)
    aim("First repeated child", Plane(Point3d(-2, 8, 14), top), stairs)
    aim("Second repeated child", Plane(Point3d(2, 8, 10), top), stairs)
    aim("No leaked definition geometry at its local origin", Plane.WorldXY, empty)

    # Use the comment tool's existing cache throughout these edits.
    require(doc.Objects.Lock(first, True), "Locked the visible outer instance")
    aim("Locked block", a, first)
    doc.Objects.Unlock(first, True)
    require(doc.Objects.Hide(first, True), "Hid the outer instance")
    aim("Hidden instance reveals geometry behind it", behind, back)
    doc.Objects.Show(first, True)
    aim("Shown instance", a, first)
    for index, name in [(leaves, "Leaf layer"), (middle, "Nested placement layer"), (placements, "Outer layer")]:
        layer = doc.Layers[index]
        layer.IsVisible = False
        layer.CommitChanges()
        aim(name + " off", behind, back)
        layer.IsVisible = True
        layer.CommitChanges()
        aim(name + " on", a, first)

    shift = move(0, 0, 4)
    second = doc.Objects.Transform(second, shift, True)
    require(second != empty, "Moved the second placement")
    b = face(shift * other * turn * tilt, 2)
    aim("Moved instance", b, second)
    aim("Untouched sibling instance", a, first)
    pick("Pick a face on a grouped object", ordinary)
    pick("Pick a cap on a grouped extrusion", cap)
    pick("Pick a face on a mirrored nested block", a)
    pick("Ctrl+Shift pick on the second placement", b, True)
    pick("Pick a mesh block", mesh_face)
    choose("Picking", "Cursor")
    call("PointerDown", view, screen(a.Origin), False, False, System.Double(-1))
    call("PointerUp")
    check(kind.GetProperty("Cursor").GetValue(controller, None).DistanceTo(expected(a)) < 0.001,
          "Place cursor finds the transformed nested face")
    draw("a grouped object", ordinary)
    draw("a grouped extrusion cap", cap)
    draw("a mirrored nested solid", a)
    draw("a mesh block", mesh_face)
    curved_runs = drag(centre + Vector3d(0, 0.8, 2.6), 1.5)
    check(len(curved_runs) == 1 and len(curved_runs[0]) >= 3 and
          all(abs(p.DistanceTo(centre) - 3) < 0.001 and p.Z > centre.Z for p in curved_runs[0]),
          "Draw on Object tracks a curved block's true surface")
    runs = drag(Point3d(0, 8, 10), 3.5)
    check(len(runs) == 2 and all(any(all(abs(p.Z - z) < 0.001 for p in run) for run in runs) for z in (10, 14)),
          "A stroke splits between repeated children without drawing a diagonal across the step")

    # No strokes near this placement, so the comment tool still aims at geometry.
    choose("Tool", "Comment")
    aim("Before editing the nested definition", b, second)
    require(doc.InstanceDefinitions.ModifyGeometry(leaf, box(0, 0, 3), attrs(leaves)), "Edited the nested definition")
    edited = face(shift * other * turn * tilt, 3)
    aim("After editing the nested definition", edited, second)
    check(doc.Objects.FindId(first) is not None and doc.Objects.FindId(sibling).Attributes.GroupCount == 3 and
          doc.InstanceDefinitions[steps].ObjectCount == 2, "Instances, definition members and groups remain intact")
    check_other_members(leaves)
    check_perspective(edited, second)
    deep_assembly()
    linked_checks()
except:
    state["failed"] += 1
    write(traceback.format_exc())
finally:
    if controller is not None:
        try:
            call("Shutdown")
        except:
            state["failed"] += 1
            write(traceback.format_exc())
    if doc is not None:
        doc.Modified = False
    write("%d block and group checks passed, %d failed." % (state["passed"], state["failed"]))
    log.close()
