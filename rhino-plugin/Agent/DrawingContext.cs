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
        internal List<SketchController.CommentImageRef> Images = new List<SketchController.CommentImageRef>(); // the pictures on those comments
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
            var images = new List<SketchController.CommentImageRef>();
            int number = 0;
            bool overViews = false;
            // The agent gets every sketch and comment group ticked in Layers, without the
            // items whose own eye is off.
            foreach (RhinoObject obj in SketchController.StrokeObjects(doc))
            {
                number++;
                int group = AnnotationGroups.GroupOf(state, obj.Attributes);
                if (!AnnotationGroups.InContext(state, obj.Attributes)) continue;
                sketchGroups.Add(group);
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
                var comment = new JsonMap { ["id"] = obj.Id.ToString(), ["group"] = group,
                    ["text"] = obj.Attributes.GetUserString("SketchingTool.CommentText") ?? "",
                    ["point"] = obj.Geometry is Rhino.Geometry.Point point ? Point(point.Location) : null,
                    ["attachedTo"] = obj.Attributes.GetUserString("SketchingTool.CommentOn") ?? "" };
                // A picture on the comment goes with the prompt as an image file: here, its name. Six at most.
                SketchController.CommentImageRef image = images.Count < MaxImages ? SketchController.ImageRefOf(obj) : null;
                if (image != null)
                {
                    if (images.Any(other => other.FileName == image.FileName)) image.FileName = image.ImageId + "-" + image.FileName; // two comments with one number
                    comment["image"] = image.FileName;
                    images.Add(image);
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
            if (images.Count > 0)
                context["imageNote"] = "A comment with image has a picture the user put on it. That picture is attached to this prompt as the image file of that name.";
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
            return new DrawingContextSnapshot { SketchGroups = sketchGroups.ToArray(), CommentGroups = commentGroups.ToArray(), Images = images, Views = views, Data = context };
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
