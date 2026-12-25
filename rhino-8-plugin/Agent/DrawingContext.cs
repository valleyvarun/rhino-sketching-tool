using System.Collections.Generic;
using System.Linq;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using JsonMap = System.Collections.Generic.Dictionary<string, object>;

namespace RhinoSketchingTool
{
    internal sealed class DrawingContextSnapshot
    {
        internal JsonMap Data; // what the prompt says of the drawing: null when there is no document
        internal int[] SketchGroups = new int[0], CommentGroups = new int[0];
        internal List<SketchController.CommentFileRef> Files = new List<SketchController.CommentFileRef>(); // what those comments carry, to go along as files
        internal List<ViewRef> Views = new List<ViewRef>(); // the saved views ticked for the agent

        // Written out when it is asked for: what is said of a view's picture is filled in once the picture is made.
        internal string Text => Data == null ? "" : "\n\n<crayon_drawing_context>\n" + Json.Write(Data) + "\n</crayon_drawing_context>";
    }

    /// <summary>A saved view a prompt takes along.</summary>
    internal sealed class ViewRef
    {
        internal string Key, Name;
        internal string PictureName; // what its picture's file is called, without the extension: null for a view that goes without one
        internal JsonMap Entry;      // what the prompt says of it; "picture" is added when the picture has been made
    }

    internal static class DrawingContext
    {
        const int MaxImages = 6;       // comment pictures one prompt takes along
        const int MaxFiles = 8;        // and files of any other kind on those comments
        const int MaxViewPictures = 6; // pictures of saved views one prompt takes along: further views go as their cameras only

        internal static string Build(RhinoDoc doc) => Capture(doc).Text;

        /// <summary>
        /// What Capture would send, without building the sketches' point lists: the number of
        /// sketch groups, of comment groups and of saved views. For the Agent tab's counter,
        /// which asks about once a second.
        /// </summary>
        internal static int[] GroupCounts(RhinoDoc doc)
        {
            if (doc == null) return new[] { 0, 0, 0 };
            var state = AnnotationGroups.Read(doc);
            var sketchGroups = new HashSet<int>();
            var commentGroups = new HashSet<int>();
            foreach (RhinoObject obj in SketchController.StrokeObjects(doc))
                if (AnnotationGroups.InContext(state, obj.Attributes)) sketchGroups.Add(AnnotationGroups.GroupOf(state, obj.Attributes));
            var settings = new ObjectEnumeratorSettings { ObjectTypeFilter = ObjectType.Point, HiddenObjects = true, NormalObjects = true, LockedObjects = true, VisibleFilter = false };
            foreach (var obj in doc.Objects.GetObjectList(settings))
                if (obj.Attributes.GetUserString(SketchController.CommentKey) != null && AnnotationGroups.InContext(state, obj.Attributes))
                    commentGroups.Add(AnnotationGroups.GroupOf(state, obj.Attributes));
            return new[] { sketchGroups.Count, commentGroups.Count, TickedViews(doc, state).Count };
        }

        // The saved views ticked in Layers, in the order of Rhino's Named Views.
        static List<ViewInfo> TickedViews(RhinoDoc doc, AnnotationGroupState state)
        {
            var ticked = new List<ViewInfo>();
            if (state.Views.Count == 0) return ticked;
            for (int i = 0; i < doc.NamedViews.Count; i++)
            {
                ViewInfo view = doc.NamedViews[i];
                if (state.Views.Contains(SketchController.NamedViewKey(view))) ticked.Add(view);
            }
            return ticked;
        }

        internal static DrawingContextSnapshot Capture(RhinoDoc doc)
        {
            if (doc == null) return new DrawingContextSnapshot();
            var state = AnnotationGroups.Read(doc);
            var sketchGroups = new HashSet<int>();
            var commentGroups = new HashSet<int>();
            var sketches = new List<object>();
            var comments = new List<object>();
            var files = new List<SketchController.CommentFileRef>();
            var fileNames = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            var sketchNames = new Dictionary<System.Guid, string>(); // every sketch, to say what a comment is on
            var sentSketches = new HashSet<System.Guid>();
            int pictures = 0, others = 0;
            bool leftOut = false;
            int number = 0;
            bool overViews = false;
            // The agent gets every sketch and comment group ticked in Layers, without the
            // items whose own eye is off.
            foreach (RhinoObject obj in SketchController.StrokeObjects(doc))
            {
                number++;
                sketchNames[obj.Id] = AnnotationGroups.SketchName(obj, number);
                int group = AnnotationGroups.GroupOf(state, obj.Attributes);
                if (!AnnotationGroups.InContext(state, obj.Attributes)) continue;
                sketchGroups.Add(group);
                sentSketches.Add(obj.Id);
                var points = obj.Geometry is Curve curve ? SketchController.StrokePoints(curve, doc.ModelAbsoluteTolerance) : null;
                var sampled = new List<object>();
                if (points != null)
                    for (int i = 0, count = System.Math.Min(points.Length, 128); i < count; i++)
                        sampled.Add(Point(points[(int)((long)i * (points.Length - 1) / System.Math.Max(1, count - 1))]));
                var sketch = new JsonMap { ["id"] = obj.Id.ToString(), ["name"] = AnnotationGroups.SketchName(obj, number), ["group"] = group,
                    ["points"] = sampled, ["sampled"] = points != null && points.Length > 128,
                    ["color"] = "#" + (obj.Attributes.ObjectColor.ToArgb() & 0xffffff).ToString("X6") };
                string overView = SketchController.ViewNameOf(doc, obj.Attributes);
                if (overView != null) { sketch["overView"] = overView; overViews = true; }
                sketches.Add(sketch);
            }
            var settings = new ObjectEnumeratorSettings { ObjectTypeFilter = ObjectType.Point, HiddenObjects = true, NormalObjects = true, LockedObjects = true, VisibleFilter = false };
            foreach (var obj in doc.Objects.GetObjectList(settings))
            {
                if (obj.Attributes.GetUserString(SketchController.CommentKey) == null) continue;
                int group = AnnotationGroups.GroupOf(state, obj.Attributes);
                if (!AnnotationGroups.InContext(state, obj.Attributes)) continue;
                commentGroups.Add(group);
                // One remark about one place: what was written, where it is, what it was put on,
                // where it was seen from, and what was attached to it there.
                string attachedTo = obj.Attributes.GetUserString("SketchingTool.CommentOn") ?? "";
                var comment = new JsonMap { ["id"] = obj.Id.ToString(), ["group"] = group };
                if (int.TryParse(obj.Attributes.GetUserString(SketchController.CommentKey), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int label))
                    comment["number"] = label; // as its label shows in the viewport
                comment["text"] = obj.Attributes.GetUserString("SketchingTool.CommentText") ?? "";
                comment["point"] = obj.Geometry is Rhino.Geometry.Point point ? Point(point.Location) : null;
                comment["attachedTo"] = attachedTo;
                JsonMap on = On(doc, attachedTo, sketchNames, sentSketches);
                if (on != null) comment["on"] = on;
                JsonMap madeIn = MadeIn(obj.Attributes.GetUserString("SketchingTool.CommentView"));
                if (madeIn != null) comment["madeIn"] = madeIn;

                // What the comment carries goes with the prompt as files: here, what each is.
                // How it is attached is added when the prompt is sent and the file written out
                // (Agent.Send). Six pictures and eight other files at most; the rest are named only.
                List<SketchController.CommentFileRef> carried = SketchController.FileRefsOf(obj);
                if (carried.Count > 0)
                {
                    var listed = new List<object>();
                    foreach (SketchController.CommentFileRef file in carried)
                    {
                        var entry = new JsonMap { ["name"] = file.Name, ["type"] = file.IsPicture ? "image" : "file" };
                        if (file.IsPicture)
                        {
                            entry["width"] = file.Width;
                            entry["height"] = file.Height;
                        }
                        else if (file.Size > 0) entry["bytes"] = file.Size;
                        if (file.IsPicture ? pictures < MaxImages : others < MaxFiles)
                        {
                            if (file.IsPicture) pictures++;
                            else others++;
                            file.FileName = Unique(file.FileName, fileNames); // two files of one name, or two comments with one number
                            file.Entry = entry;
                            files.Add(file);
                        }
                        else
                        {
                            entry["attached"] = false;
                            leftOut = true;
                        }
                        listed.Add(entry);
                    }
                    comment["files"] = listed;
                }
                comments.Add(comment);
            }

            // The saved views ticked in Layers: each as its camera. A picture of the model
            // from there goes along as an image file, made when the prompt is sent (Agent.Send).
            var views = new List<ViewRef>();
            foreach (ViewInfo info in TickedViews(doc, state))
            {
                var view = new ViewRef { Key = SketchController.NamedViewKey(info), Name = info.Name, Entry = ViewEntry(info) };
                if (views.Count < MaxViewPictures) view.PictureName = "view-" + (views.Count + 1) + FileWord(info.Name);
                views.Add(view);
            }

            var context = new JsonMap { ["scope"] = "the sketch and comment groups, and the saved views, checked for the agent in Crayon's Layers tab" };
            context["activeDocument"] = new JsonMap { ["name"] = doc.Name, ["readOnly"] = doc.IsReadOnly };
            if (comments.Count > 0)
                context["commentNote"] = "Each comment is one remark by the user about one place in the model: text is what they wrote, point is that place in world coordinates, " +
                    "on is the sketch or model object it was put on (none: a point in space or on the construction plane; a sketch with listed true is among this prompt's sketches), " +
                    "and madeIn is the viewport they were looking through, with its camera." +
                    (files.Count > 0 || leftOut
                        ? " files are what the user attached to that remark, at that place: read them together with its text, its point and what it is on. " +
                          "A file with attachedAs is attached to this prompt as the file of that name (an image is shown to you as an image; any other file is to be read from its path)." +
                          (leftOut ? " A file with attached false was left out: a prompt takes " + MaxImages + " comment pictures and " + MaxFiles + " other comment files." : "")
                        : "");
            if (overViews)
                context["note"] = "overView identifies the saved Rhino Named View used for drawing. The sketch points are world coordinates on a fixed plane facing the original camera.";
            if (views.Count > 0)
                context["viewNote"] = "views are Rhino Named Views the user checked for you to look at, each with its camera in world coordinates. " +
                    "A view with picture has an image of the model seen from it, as the user's viewport shows it, attached to this prompt as the image file of that name.";
            context["sketchGroups"] = state.Sketches.Where(g => sketchGroups.Contains(g.Id)).Select(g => (object)new JsonMap { ["id"] = g.Id, ["name"] = g.Name }).ToList();
            context["commentGroups"] = state.Comments.Where(g => commentGroups.Contains(g.Id)).Select(g => (object)new JsonMap { ["id"] = g.Id, ["name"] = g.Name }).ToList();
            context["units"] = doc.ModelUnitSystem.ToString();
            context["sketches"] = sketches;
            context["comments"] = comments;
            if (views.Count > 0) context["views"] = views.Select(view => (object)view.Entry).ToList();
            return new DrawingContextSnapshot { SketchGroups = sketchGroups.ToArray(), CommentGroups = commentGroups.ToArray(), Files = files, Views = views, Data = context };
        }

        // What a comment was put on: a sketch (by its name in Layers) or an object of the model
        // (its kind, name and layer). Null for a comment on neither.
        static JsonMap On(RhinoDoc doc, string attachedTo, Dictionary<System.Guid, string> sketchNames, HashSet<System.Guid> sentSketches)
        {
            string[] parts = (attachedTo ?? "").Split(' ');
            if (parts.Length != 2 || !System.Guid.TryParse(parts[1], out System.Guid id)) return null;
            var on = new JsonMap { ["kind"] = parts[0] == "sketch" ? "sketch" : "object", ["id"] = id.ToString() };
            if (parts[0] == "sketch")
            {
                if (sketchNames.TryGetValue(id, out string name))
                {
                    on["name"] = name;
                    on["listed"] = sentSketches.Contains(id);
                }
                else on["missing"] = true; // erased since
                return on;
            }
            RhinoObject obj = doc.Objects.FindId(id);
            if (obj == null)
            {
                on["missing"] = true; // deleted since
                return on;
            }
            on["type"] = obj.ObjectType.ToString();
            if (!string.IsNullOrEmpty(obj.Name)) on["name"] = obj.Name;
            int layer = obj.Attributes.LayerIndex;
            if (layer >= 0 && layer < doc.Layers.Count && doc.Layers[layer] != null) on["layer"] = doc.Layers[layer].FullPath;
            return on;
        }

        // The viewport a comment was made in, and where its camera was: "name;x,y,z;x,y,z" as the comment keeps it.
        static JsonMap MadeIn(string kept)
        {
            string[] parts = (kept ?? "").Split(';');
            if (parts.Length == 0 || parts[0].Length == 0) return null;
            var madeIn = new JsonMap { ["view"] = parts[0] };
            List<object> camera = parts.Length > 1 ? Numbers(parts[1]) : null, target = parts.Length > 2 ? Numbers(parts[2]) : null;
            if (camera != null) madeIn["cameraLocation"] = camera;
            if (target != null) madeIn["cameraTarget"] = target;
            return madeIn;
        }

        static List<object> Numbers(string text)
        {
            string[] parts = (text ?? "").Split(',');
            if (parts.Length != 3) return null;
            var numbers = new List<object>();
            foreach (string part in parts)
            {
                if (!double.TryParse(part, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double number)) return null;
                numbers.Add(number);
            }
            return numbers;
        }

        // A file name no other file of the prompt has: a second "comment-3-image.png" is "comment-3-image-2.png".
        static string Unique(string name, HashSet<string> taken)
        {
            if (taken.Add(name)) return name;
            int dot = name.LastIndexOf('.');
            string stem = dot > 0 ? name.Substring(0, dot) : name, ending = dot > 0 ? name.Substring(dot) : "";
            for (int n = 2; ; n++)
                if (taken.Add(stem + "-" + n + ending)) return stem + "-" + n + ending;
        }

        // What a prompt says of a saved view: its name, as it is restored by, and its camera.
        static JsonMap ViewEntry(ViewInfo info)
        {
            var entry = new JsonMap { ["name"] = info.Name };
            ViewportInfo camera = info.Viewport;
            if (camera == null || !camera.IsValidCamera) return entry;
            entry["projection"] = camera.IsParallelProjection ? "parallel" : camera.IsTwoPointPerspectiveProjection ? "two-point perspective" : "perspective";
            if (camera.CameraLocation.IsValid) entry["cameraLocation"] = Point(camera.CameraLocation);
            if (camera.TargetPoint.IsValid) entry["cameraTarget"] = Point(camera.TargetPoint);
            Vector3d direction = camera.CameraDirection, up = camera.CameraUp;
            if (direction.IsValid && direction.Unitize()) entry["cameraDirection"] = Vector(direction);
            if (up.IsValid && up.Unitize()) entry["cameraUp"] = Vector(up);
            if (!camera.IsParallelProjection)
            {
                double lens = camera.Camera35mmLensLength;
                if (lens > 0 && lens < 1e6) entry["lensLength"] = System.Math.Round(lens, 1); // millimetres, as on a 35 mm camera
            }
            return entry;
        }

        // A view's name as part of a file's name: letters and digits, the rest as hyphens. Empty for a name with none.
        static string FileWord(string name)
        {
            var word = new System.Text.StringBuilder();
            foreach (char c in name ?? "")
            {
                if (word.Length >= 40) break;
                if (char.IsLetterOrDigit(c)) word.Append(c);
                else if (word.Length > 0 && word[word.Length - 1] != '-') word.Append('-');
            }
            string text = word.ToString().Trim('-');
            return text.Length > 0 ? "-" + text : "";
        }

        static List<object> Point(Point3d point) => new List<object> { point.X, point.Y, point.Z };
        static List<object> Vector(Vector3d vector) => new List<object> { System.Math.Round(vector.X, 6), System.Math.Round(vector.Y, 6), System.Math.Round(vector.Z, 6) };
    }
}
