# Run only in a NEW Rhino process with /scheme=CrayonValidation /notemplate (see README.md).
#
# The files a comment carries (rhino-8-plugin/Drawing/CommentFiles.cs): how a file is made
# ready, how it is kept on the comment's object and read back, a picture from before
# comments carried files, names and ids a document cannot be trusted with, and what a
# prompt says of a comment and attaches for it (DrawingContext, Agent.CommentFiles).
#
# The paperclip in the box a comment is typed in, and clicks on chips, are not covered: a
# script cannot click for the user. Makes no model requests. A failed check does not stop
# the ones after it. Results go to bin/comment-files.log, with a picture of the viewport
# beside it.
import os
import json
import shutil
import traceback
import System
import Rhino
from System.Reflection import Assembly, BindingFlags
from Rhino.Geometry import Box, Interval, Plane, Point3d, Vector3d

root = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
plugin_bin = os.path.join(root, "rhino-{0}-plugin".format(Rhino.RhinoApp.Version.Major), "bin")
output = os.path.join(root, "tests", "Native", "bin")
if not os.path.isdir(output):
    os.makedirs(output)
log = open(os.path.join(output, "comment-files.log"), "w")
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
    # Exercise the actual installed package when Rhino already loaded Crayon. Loading
    # a second copy from bin would let this test pass even with an outdated installer.
    plugin = Rhino.PlugIns.PlugIn.Find(System.Guid("299a696b-aeb1-4c25-bd67-f6c04f5bed05"))
    assembly = plugin.GetType().Assembly if plugin is not None else Assembly.LoadFile(staged)
    note("Crayon assembly", assembly.Location)
    with open(assembly.Location, "rb") as loaded, open(staged, "rb") as built:
        if not check(loaded.read() == built.read(), "Loaded Crayon matches the staged build"):
            raise Exception("Reinstall the staged build before testing the package")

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

    def setfield(obj, name, value):
        obj.GetType().GetField(name, flags).SetValue(obj, value)

    def prop(obj, name):
        return obj.GetType().GetProperty(name, flags).GetValue(obj, None)

    def add_file(files, item):
        # IronPython hides List<T>.Add when T is internal to the plug-in.
        files.GetType().GetMethod("Add").Invoke(files, System.Array[System.Object]([item]))

    def snapshot():
        return static("DrawingContext", "Capture", doc)

    def context(shot=None):
        text = str(prop(shot or snapshot(), "Text"))
        return json.loads(text.split("<crayon_drawing_context>\n")[1].split("\n</crayon_drawing_context>")[0])

    def near(listed, point, tolerance=1e-6):
        return Point3d(listed[0], listed[1], listed[2]).DistanceTo(point) < tolerance

    def comment_objects(target=None):
        settings = Rhino.DocObjects.ObjectEnumeratorSettings()
        settings.ObjectTypeFilter = Rhino.DocObjects.ObjectType.Point
        settings.HiddenObjects = True
        settings.NormalObjects = True
        settings.LockedObjects = True
        settings.VisibleFilter = False
        return [o for o in (target or doc).Objects.GetObjectList(settings) if o.Attributes.GetUserString("SketchingTool.Comment") is not None]

    def find(number, target=None):  # the id of the comment with that number
        for o in comment_objects(target):
            if o.Attributes.GetUserString("SketchingTool.Comment") == str(number):
                return o.Id
        return None

    def attributes_of(id, target=None):
        return (target or doc).Objects.FindId(id).Attributes

    def carried(id, target=None):  # what the comment's object says it carries: a .NET list, new each time
        return call("ReadFiles", attributes_of(id, target))

    def names(id, target=None):
        return [str(field(f, "Name")) for f in carried(id, target)]

    def new_mark(number, at, files, on_object=None):
        mark = System.Activator.CreateInstance(typ("Comment"))
        setfield(mark, "Number", System.Int32(number))
        setfield(mark, "Point", at)
        setfield(mark, "Normal", Vector3d.ZAxis)
        if on_object is not None:
            setfield(mark, "Object", on_object)
        held = field(mark, "Files")
        for item in files:
            add_file(held, item)
        return mark

    def comment(number, at, text, files, on_object=None):
        mark = new_mark(number, at, files, on_object)
        controller_type.GetMethod("AddComment", flags).Invoke(controller, System.Array[System.Object]([doc, view, mark, text]))
        return find(number)

    def typed(mark, text):  # as the box a comment is typed in closes: None is Esc
        setfield(controller, "writing", mark)
        setfield(controller, "writingView", view)
        call("FinishWriting", text)

    def picture_file(name, width, height, colour):
        path = os.path.join(output, name)
        bitmap = System.Drawing.Bitmap(width, height)
        graphics = System.Drawing.Graphics.FromImage(bitmap)
        graphics.Clear(colour)
        graphics.Dispose()
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png)
        bitmap.Dispose()
        return path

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
    viewport.Size = System.Drawing.Size(1200, 700)
    box = doc.Objects.AddBrep(Box(Plane.WorldXY, Interval(-5, 5), Interval(-5, 5), Interval(0, 10)).ToBrep())
    check(box != System.Guid.Empty, "A box to comment on")
    viewport.SetCameraLocations(Point3d(0, 0, 6), Point3d(34, -30, 26))
    call("StartPainting")

    # ------------------------------------------------------------- making a file ready
    write("-- files as a comment keeps them")
    small = picture_file("comment-file-small.png", 400, 200, System.Drawing.Color.CornflowerBlue)
    large = picture_file("comment-file-large.png", 2000, 1000, System.Drawing.Color.Tomato)
    words = "The stair should land here.\r\n"
    brief = os.path.join(output, "comment-file-brief.txt")
    handle = open(brief, "wb")
    handle.write(words)
    handle.close()
    empty = os.path.join(output, "comment-file-empty.bin")
    open(empty, "wb").close()
    huge = os.path.join(output, "comment-file-huge.bin")
    handle = open(huge, "wb")
    handle.write("x" * (5 * 1024 * 1024 + 1))
    handle.close()

    made = call("FileFrom", small)
    check(made is not None and prop(made, "IsPicture") and str(field(made, "Kind")) == "png" and
          field(made, "Width") == 400 and field(made, "Height") == 200, "A picture is taken as a picture, with its size in pixels")
    check(made is not None and str(field(made, "Name")) == "comment-file-small.png" and field(made, "New") is not None and
          field(made, "Size") == len(field(made, "New")), "... under its own name, with its bytes ready to be kept")
    big = call("FileFrom", large)
    check(big is not None and field(big, "Width") == 1280 and field(big, "Height") == 640, "A larger picture is kept no larger than 1280 pixels")
    text_file = call("FileFrom", brief)
    check(text_file is not None and not prop(text_file, "IsPicture") and str(field(text_file, "Name")) == "comment-file-brief.txt" and
          field(text_file, "Size") == len(words), "A file that is not a picture is taken as it is")
    check(call("FileFrom", empty) is None, "An empty file is refused")
    check(call("FileFrom", huge) is None, "A file over 5 MB is refused")
    check(call("FileFrom", os.path.join(output, "comment-file-not-there.bin")) is None, "A file that is not there is refused")
    os.remove(huge)

    offered = call("ReadFiles", Rhino.DocObjects.ObjectAttributes())  # an empty list of the right kind
    for n in range(5):
        add_file(offered, call("FileFrom", brief))
    check(prop(call("Room", System.Int32(6), offered), "Count") == 2, "A comment that has six files takes two of five more: eight at most")

    # ------------------------------------------------------------ kept on the comment
    write("-- kept on the comment's object")
    first = comment(1, Point3d(5, -5, 10), "Look at this corner", [made], box)
    check(first is not None, "A comment with a picture is added")
    listed = json.loads(attributes_of(first).GetUserString("SketchingTool.CommentFiles"))
    check(len(listed) == 1 and listed[0]["name"] == "comment-file-small.png" and listed[0]["kind"] == "png" and
          listed[0]["width"] == 400 and listed[0]["height"] == 200, "Its object lists what it carries")
    small_id = str(listed[0]["id"])
    check(attributes_of(first).GetUserString("SketchingTool.CommentFile." + small_id) is not None and
          attributes_of(first).GetUserString("SketchingTool.CommentImage") is None, "... with the file itself under a key of its own")
    read = list(carried(first))
    check(len(read) == 1 and prop(read[0], "IsPicture") and field(read[0], "New") is None, "It is read back by name and size, without the file")
    kept = call("StoredBytes", doc, first, small_id)
    check(kept is not None and len(kept) == field(made, "Size"), "... and the file is there when it is asked for")

    # As the text box closes: a file is a comment in itself, Esc drops what was given while typing.
    typed(new_mark(2, Point3d(-5, -5, 10), [call("FileFrom", brief)]), "")
    second = find(2)
    check(second is not None and names(second) == ["comment-file-brief.txt"], "A comment with a file and no words is kept")
    typed(new_mark(3, Point3d(0, 0, 10), []), "")
    check(find(3) is None, "A comment with neither is not")
    scene = [c for c in call("ReadComments", doc) if field(c, "Number") == 1][0]
    add_file(field(scene, "Files"), call("FileFrom", large))
    typed(scene, None)
    check(len(names(first)) == 1, "Esc leaves a comment that was there with the files it had")
    scene = [c for c in call("ReadComments", doc) if field(c, "Number") == 1][0]
    add_file(field(scene, "Files"), call("FileFrom", large))
    typed(scene, "Look at this corner")
    check(names(first) == ["comment-file-small.png", "comment-file-large.png"], "Return keeps a file given while typing, though the words are the same")
    check(prop([c for c in call("ReadComments", doc) if field(c, "Number") == 1][0], "Picture") is None and
          prop([c for c in call("ReadComments", doc) if field(c, "Number") == 2][0], "Picture") is None,
          "Two files, or a file that is not a picture, show as chips, not as a thumbnail")

    more = carried(first)
    add_file(more, call("FileFrom", brief))
    call("StoreFiles", doc, first, more)
    check(names(first) == ["comment-file-small.png", "comment-file-large.png", "comment-file-brief.txt"], "Files are added to a comment that is there")
    call("RemoveFile", doc, first, small_id)
    check(names(first) == ["comment-file-large.png", "comment-file-brief.txt"] and
          attributes_of(first).GetUserString("SketchingTool.CommentFile." + small_id) is None, "One is taken off, and its bytes go with it")
    check(call("StoredBytes", doc, first, small_id) is None, "... so it is no longer there to be asked for")

    copy = doc.Objects.Duplicate(first)
    check(copy != System.Guid.Empty and names(copy) == names(first) and
          call("StoredBytes", doc, copy, str(field(list(carried(copy))[0], "Id"))) is not None, "A copy of the comment carries the files too")
    if copy != System.Guid.Empty:
        doc.Objects.Delete(doc.Objects.FindId(copy), True, True)  # a comment is a hidden object: its mode is passed over

    # ------------------------------------------------ a picture from before comments carried files
    write("-- a comment from an earlier Crayon")
    old = attributes_of(first).Duplicate()
    for key in list(old.GetUserStrings().AllKeys):
        if key.startswith("SketchingTool.CommentFile"):
            old.SetUserString(key, None)
    old.SetUserString("SketchingTool.Comment", "7")
    old.SetUserString("SketchingTool.CommentImage", "abc123def456;400;200;png")
    old.SetUserString("SketchingTool.CommentImageData", System.Convert.ToBase64String(System.IO.File.ReadAllBytes(small)))
    legacy = doc.Objects.AddPoint(Point3d(-5, 5, 10), old)
    before = list(carried(legacy))
    check(len(before) == 1 and str(field(before[0], "Id")) == "abc123def456" and str(field(before[0], "Name")) == "image.png" and
          prop(before[0], "IsPicture"), "Its one picture is still read")
    check(len(call("StoredBytes", doc, legacy, "abc123def456")) == os.path.getsize(small), "... from where it was kept")
    more = carried(legacy)
    add_file(more, call("FileFrom", brief))
    call("StoreFiles", doc, legacy, more)
    after = attributes_of(legacy)
    check(after.GetUserString("SketchingTool.CommentImage") is None and after.GetUserString("SketchingTool.CommentImageData") is None and
          after.GetUserString("SketchingTool.CommentFile.abc123def456") is not None, "A change moves it to where files are kept now")
    check(names(legacy) == ["image.png", "comment-file-brief.txt"] and
          len(call("StoredBytes", doc, legacy, "abc123def456")) == os.path.getsize(small), "... and it is still the same picture")

    # ------------------------------------------------- what a document says is not taken on trust
    write("-- names and ids from the document")
    crafted = attributes_of(second).Duplicate()
    crafted.SetUserString("SketchingTool.Comment", "8")
    data = System.Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes("abc"))
    crafted.SetUserString("SketchingTool.CommentFiles", json.dumps([
        {"id": "../../x", "name": "a.txt", "size": 3},
        {"id": "ok1", "name": "..\\..\\Windows\\evil.txt", "size": 3},
        {"id": "ok2", "name": "con:fig?.txt", "size": 3},
        {"id": "ok1", "name": "again.txt", "size": 3}]))
    crafted.SetUserString("SketchingTool.CommentFile.ok1", data)
    crafted.SetUserString("SketchingTool.CommentFile.ok2", data)
    odd = doc.Objects.AddPoint(Point3d(5, 5, 10), crafted)
    check([str(field(f, "Id")) for f in carried(odd)] == ["ok1", "ok2"], "An id that is not plain letters and digits, or is there twice, is left out")
    check(names(odd) == ["evil.txt", "con-fig-.txt"], "A name is taken as a name only: no folders, nothing a file system refuses")
    refs = list(call("FileRefsOf", doc.Objects.FindId(odd)))
    check([str(field(r, "FileName")) for r in refs] == ["comment-8-evil.txt", "comment-8-con-fig-.txt"], "... and so is the name the prompt's file gets")
    scratch = os.path.join(output, "comment-files-export")
    shutil.rmtree(scratch, True)
    setfield(refs[0], "FileName", "..\\..\\escaped.txt")
    written = call("ExportFile", doc, refs[0], scratch)
    check(written is not None and os.path.normcase(os.path.dirname(os.path.dirname(str(written)))) == os.path.normcase(scratch) and
          os.path.basename(str(written)) == "escaped.txt", "A file is only ever written inside the folder it is given")
    setfield(refs[1], "FileId", "..")
    check(call("ExportFile", doc, refs[1], scratch) is None, "... and not at all for an id that is not plain")
    shutil.rmtree(scratch, True)
    doc.Objects.Delete(doc.Objects.FindId(odd), True, True)

    # ---------------------------------------------------------------- what a prompt says
    write("-- the prompt's context")
    shot = snapshot()
    said = context(shot)
    entries = dict((entry["number"], entry) for entry in said["comments"])
    one = entries[1]
    check(one["text"] == "Look at this corner" and near(one["point"], Point3d(5, -5, 10)), "A comment is given with its words and the point it marks")
    check(one["on"]["kind"] == "object" and one["on"]["id"] == str(box) and one["on"]["type"] == "Brep" and "layer" in one["on"],
          "... with the object it was put on, by kind and layer")
    check(one["madeIn"]["view"] == viewport.Name and len(one["madeIn"]["cameraLocation"]) == 3, "... and the view it was made in")
    check([f["name"] for f in one["files"]] == ["comment-file-large.png", "comment-file-brief.txt"] and
          one["files"][0]["type"] == "image" and one["files"][0]["width"] == 1280 and one["files"][0]["height"] == 640 and
          one["files"][1]["type"] == "file" and one["files"][1]["bytes"] == len(words), "... and with what it carries, in the same entry")
    check("on" not in entries[2] and entries[2]["text"] == "" and len(entries[2]["files"]) == 1, "A comment on nothing, with a file and no words, is given too")
    check(all("attachedAs" not in f for entry in said["comments"] for f in entry.get("files", [])) and "commentNote" in said and
          "files are what the user attached" in said["commentNote"], "Nothing is said to be attached before the prompt is sent")
    check(len(list(field(shot, "Files"))) == 5, "Five files are to go along")  # 2 + 1 + 2 (the earlier comment's)

    write("-- sending")
    attached = list(static("Agent", "CommentFiles", doc, shot))
    paths = [str(prop(a, "Path")) for a in attached]
    try:
        said = context(shot)
        files = [f for entry in said["comments"] for f in entry.get("files", [])]
        if check(len(attached) == 5 and all(os.path.isfile(path) for path in paths), "Sending writes each file out, as an attachment"):
            by_name = dict((str(prop(a, "Name")), a) for a in attached)
            check(len(by_name) == 5, "Each has a file name of its own")
            check(all(f.get("attachedAs") in by_name for f in files), "Each comment's entry says what its files are attached as")
            check(all((f["type"] == "image") == bool(prop(by_name[f["attachedAs"]], "IsImage")) for f in files),
                  "A picture goes as an image, any other file as a file")
            check(all(f["type"] == "image" or os.path.normcase(f["path"]) == os.path.normcase(str(prop(by_name[f["attachedAs"]], "Path"))) for f in files),
                  "... which has its path in the entry, to be read from")
            sent = [f for f in said["comments"] if f["number"] == 1][0]["files"][1]
            check(open(sent["path"], "rb").read() == words, "The file sent is the file that was attached")
            check(all(os.path.basename(os.path.dirname(os.path.dirname(path))) == "comment-files" for path in paths), "They are kept in a folder of Crayon's own")
            note("sent", ", ".join(sorted(by_name.keys())))
    finally:
        for path in paths:
            shutil.rmtree(os.path.dirname(path), True)  # the folder of that one file

    # Six pictures and eight other files at most; the rest are named, and said not to be attached.
    comment(4, Point3d(0, -5, 10), "Many pictures", [call("FileFrom", small) for n in range(7)], box)
    said = context()
    pictures = [f for entry in said["comments"] for f in entry.get("files", []) if f["type"] == "image"]
    check(len(pictures) == 9 and len([f for f in pictures if f.get("attached") is False]) == 3, "Of nine comment pictures a prompt takes six")
    check("left out" in said["commentNote"], "... and says that the others were left out")
    check(len(set(str(field(r, "FileName")) for r in field(snapshot(), "Files"))) == len(list(field(snapshot(), "Files"))),
          "Seven pictures of one name on one comment get file names of their own")

    # ------------------------------------------------------------------- in the viewport
    view.Redraw()
    picture = view.CaptureToBitmap(System.Drawing.Size(1200, 700), False, False, False)
    if picture is not None:
        picture.Save(os.path.join(output, "comment-files-viewport.png"), System.Drawing.Imaging.ImageFormat.Png)
        picture.Dispose()
        note("a picture of the viewport, with the comments' chips", os.path.join(output, "comment-files-viewport.png"))

    # ---------------------------------------------------------------- save and reopen
    write("-- save and reopen")
    path = os.path.join(output, "comment-files.3dm")
    options = Rhino.FileIO.FileWriteOptions()
    options.SuppressDialogBoxes = True
    check(doc.WriteFile(path, options), "The model saves")
    reopened = Rhino.RhinoDoc.OpenHeadless(path)
    try:
        again = find(1, reopened) if reopened is not None else None
        check(again is not None and names(again, reopened) == names(first), "The files are in the 3dm file")
        large_id = str(field(list(carried(again, reopened))[0], "Id"))
        check(len(call("StoredBytes", reopened, again, large_id)) == len(call("StoredBytes", doc, first, large_id)), "... whole")
    finally:
        if reopened is not None:
            reopened.Dispose()
except:
    state["failed"] += 1
    write(traceback.format_exc())
finally:
    write(str(state["passed"]) + " comment file checks passed, " + str(state["failed"]) + " failed.")
    try:
        if controller is not None:
            controller_type.GetMethod("Shutdown", flags).Invoke(controller, None)
    except:
        write(traceback.format_exc())
    if doc is not None:
        doc.Modified = False
    log.close()
