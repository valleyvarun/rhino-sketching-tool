using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
#if MAC // no WPF on a Mac: the same names, made with Eto (Mac/MacDrawing.cs)
using Media = RhinoSketchingTool.MacDrawing;
using ScreenPoint = System.Drawing.Point;
using Wpf = RhinoSketchingTool.MacDrawing;
#else
using Media = System.Windows.Media;
using ScreenPoint = System.Drawing.Point;
using Wpf = System.Windows;
#endif

namespace RhinoSketchingTool
{
    /// <summary>A comment pinned in the model: a number and some words at a point.</summary>
    internal sealed class Comment
    {
        public Guid Id;          // its Rhino object: empty for one that is still being written
        public int Number;
        public string Text = "";
        public Point3d Point;
        public Vector3d Normal;
        public Guid Sketch;      // the sketch it was put on, if any
        public Guid Object;      // or the object
        public bool Visible = true; // false while its layer is turned off
        public List<CommentFile> Files = new List<CommentFile>(); // what it carries: pictures and other files (see CommentFiles.cs)

        /// <summary>Its one picture, when that is all it carries: it shows as a thumbnail. Anything else shows as chips.</summary>
        public CommentFile Picture => Files.Count == 1 && Files[0].IsPicture ? Files[0] : null;
    }

    /// <summary>A file a comment carries: a picture, or a file of any other kind.</summary>
    internal sealed class CommentFile
    {
        public string Id = "";    // its own, new for every file put on a comment
        public string Name = "";  // as it shows, and as the agent is given it: "image.png", "brief.pdf"
        public string Kind = "";  // "png" or "jpg" for a picture, which is how it is kept; empty for any other file
        public int Width, Height; // a picture's size in pixels
        public long Size;         // in bytes, as kept
        public byte[] New;        // a file given while the comment's text is being typed: not in the document yet

        public bool IsPicture => Kind.Length > 0 && Width > 0 && Height > 0;
    }

    /// <summary>
    /// The Comment tool (the design calls it Marks). Click anywhere to pin a comment,
    /// then type: Return keeps it (Shift + Return starts a new line), Esc or leaving it
    /// empty removes it. Clicking a comment that is already there opens it to be changed.
    /// The eraser removes comments too. A label shows up to four lines of its words, and
    /// all of them while the pointer is on it.
    /// A comment can carry files, put on with the paperclip: a single picture shows as a
    /// thumbnail above its label (CommentImages.cs), anything more as chips inside the
    /// label, above its words (CommentFiles.cs).
    ///
    /// Where a click lands, in this order: on a sketch line within 14 pixels of the
    /// pointer (the pin snaps onto the line), on the surface under the pointer, on the
    /// construction plane. Before the click, a ring shows where that would be (filled
    /// once it has snapped to a sketch), with a chip naming the sketch or the object's
    /// layer. Hovering a comment shows what it is on in the same way.
    ///
    /// A comment is a point object on its group's sublayer of the "Comments" layer (see
    /// AnnotationGroups), with its number, its text,
    /// what it is on and the view it was made in saved on it as user strings: so it is
    /// part of the 3dm file and of Rhino's undo. Like sketches, the points are hidden
    /// objects that only this plug-in paints, so nothing snaps to or selects them.
    /// </summary>
    public sealed partial class SketchController
    {
        public const string CommentLayerName = "Comments";
        public const string CommentKey = "SketchingTool.Comment"; // the comment's number
        const string CommentTextKey = "SketchingTool.CommentText";
        const string CommentNormalKey = "SketchingTool.CommentNormal";
        const string CommentOnKey = "SketchingTool.CommentOn";    // "sketch <id>" or "object <id>"
        const string CommentViewKey = "SketchingTool.CommentView"; // the view it was made in, and its camera

        const double CommentSnap = 14; // pixels: a sketch line this near the pointer takes the comment

        // The label: a white card above the point, with the number in a violet disc. With one
        // line of words it is a pill; more lines, or files, make it taller.
        // (design/prototype: .mlabel, .mnum, .mlink, .cmt-ghost, .snapchip)
        const double PillHeight = 25, DiscSize = 19, PillGap = 6, PillEnd = 10, WritingWidth = 240, MaxTextWidth = 260;
        const double LabelTextSize = 11.5;
        const int RestLines = 4;      // the lines of its words a label shows,
        const int MostLines = 60;     // and with the pointer on it: all of them, within reason
        const double WritingRow = PillHeight - 6; // how tall the box a comment is typed in is, with one line in it
        const double LabelLift = 10;  // from the label down to the point it marks
#if MAC
        const double WritingClip = 0;  // a Mac's dialog has its own button for files
#else
        const double WritingClip = 20; // the paperclip at the head of the box a comment is typed in
#endif
        const double TagHeight = 19, TagGap = 5;
        const double PictureMargin = 8;
        static readonly Media.Color TagDark = Picture.Rgb(0x16, 0x17, 0x1b), ChipDark = Picture.Rgb(0x11, 0x11, 0x11), White = Picture.Rgb(255, 255, 255);
        internal static readonly System.Drawing.Color CommentLayerColor = System.Drawing.Color.FromArgb(0x97, 0x31, 0xb0);

        // What is known of one document, read again once it has changed.
        sealed class Scene
        {
            public bool CommentsStale = true, AimStale = true;
            public List<Comment> Comments = new List<Comment>();
            public List<Stroke> Strokes = new List<Stroke>();
            public SurfaceTargets Targets;
        }

        // Where a comment would land if the pointer were clicked now.
        sealed class Aim
        {
            public uint View;        // RhinoView.RuntimeSerialNumber
            public Point2d Screen;
            public Point3d Point;
            public Vector3d Normal;
            public Guid Sketch, Object;
            public string Chip = ""; // "Sketch · name" or "Layer · name": empty on the grid
        }

        // A label as painted: the picture, and where things are in it (pixels at 100 %).
        sealed class LabelPicture
        {
            public DisplayBitmap Bitmap;
            public double AnchorX, AnchorY; // the marked point
            public Wpf.Rect Pill;     // the card: a pill while it holds one line
            public double TextLeft;   // where its words begin, and the box they are typed in
            public Wpf.Rect AddImage; // the paperclip at the end of the card: no width unless it is there
            // The files it shows as chips (CommentFiles.cs): no width when there are none. And
            // each chip's x, which has no width unless the chips have them.
            public Wpf.Rect Chips;
            public Wpf.Rect[] Removes = new Wpf.Rect[0];
        }

        readonly Dictionary<uint, Scene> scenes = new Dictionary<uint, Scene>(); // by RhinoDoc.RuntimeSerialNumber
        readonly Dictionary<string, LabelPicture> labels = new Dictionary<string, LabelPicture>();
        CommentMarks marks;
        bool sceneNotice;

        Aim aim;
        Guid overComment;        // the comment whose label the pointer is on
        Comment writing;         // the comment whose text is being typed,
        RhinoView writingView;   // in this view,
        CommentEditor editor;    // in this box
        Guid lastWritten;        // the comment whose box closed last with its text kept,
        int lastWrittenAt;       // and when (Environment.TickCount)

        /// <summary>Raised (once Rhino is idle) after sketches, comments or layers have changed.</summary>
        public event EventHandler SceneChanged;

        // Called once, when painting starts.
        void StartComments()
        {
            marks = new CommentMarks(this) { Enabled = true };
            RhinoDoc.AddRhinoObject += (s, e) => SceneStale();
            RhinoDoc.DeleteRhinoObject += (s, e) => SceneStale();
            RhinoDoc.UndeleteRhinoObject += (s, e) => SceneStale();
            RhinoDoc.ReplaceRhinoObject += (s, e) => SceneStale();
            RhinoDoc.ModifyObjectAttributes += (s, e) => SceneStale();
            RhinoDoc.LayerTableEvent += (s, e) => SceneStale();
            RhinoDoc.InstanceDefinitionTableEvent += (s, e) => SceneStale();
            RhinoDoc.GroupTableEvent += (s, e) => SceneStale();
            AnnotationGroups.Changed += doc => SceneStale();
            RhinoDoc.EndOpenDocument += (s, e) => SceneStale();
            RhinoDoc.CloseDocument += (s, e) => { scenes.Remove(e.Document.RuntimeSerialNumber); SceneStale(); };
            RhinoApp.Idle += (s, e) =>
            {
                if (!sceneNotice) return;
                sceneNotice = false;
                SceneChanged?.Invoke(this, EventArgs.Empty);
            };
            KeyHook.TextEntry.Add(() => editor != null && editor.IsOpen); // Esc there is for the comment
        }

        void StopComments()
        {
            editor?.Cancel();
            if (marks != null) marks.Enabled = false;
        }

        void SceneStale()
        {
            foreach (Scene scene in scenes.Values) scene.CommentsStale = scene.AimStale = true;
            sceneNotice = true;
        }

        Scene SceneOf(RhinoDoc doc)
        {
            if (!scenes.TryGetValue(doc.RuntimeSerialNumber, out Scene scene)) scenes[doc.RuntimeSerialNumber] = scene = new Scene();
            if (scene.CommentsStale)
            {
                scene.CommentsStale = false;
                scene.Comments = ReadComments(doc);
            }
            return scene;
        }

        // Comments are hidden objects, which Rhino's ordinary ways of listing objects skip.
        static readonly ObjectEnumeratorSettings AnyPoint = new ObjectEnumeratorSettings
        {
            ObjectTypeFilter = ObjectType.Point,
            NormalObjects = true,
            LockedObjects = true,
            HiddenObjects = true,
            DeletedObjects = false,
            VisibleFilter = false,
        };

        static List<Comment> ReadComments(RhinoDoc doc)
        {
            var comments = new List<Comment>();
            foreach (RhinoObject obj in doc.Objects.FindByUserString(CommentKey, "*", false, false, true, AnyPoint) ?? new RhinoObject[0])
            {
                if (!(obj.Geometry is Point point)) continue;
                ObjectAttributes attributes = obj.Attributes;
                int.TryParse(attributes.GetUserString(CommentKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number);
                var comment = new Comment
                {
                    Id = obj.Id,
                    Number = number,
                    Text = attributes.GetUserString(CommentTextKey) ?? "",
                    Point = point.Location,
                    Normal = Vector(attributes.GetUserString(CommentNormalKey)),
                    Visible = OnVisibleLayer(doc, obj),
                };
                string[] on = (attributes.GetUserString(CommentOnKey) ?? "").Split(' ');
                if (on.Length == 2 && Guid.TryParse(on[1], out Guid id))
                {
                    if (on[0] == "sketch") comment.Sketch = id;
                    else comment.Object = id;
                }
                // What it carries, by name and size: a file itself is only read when it is shown or sent.
                comment.Files = ReadFiles(attributes);
                comments.Add(comment);
            }
            comments.Sort((a, b) => a.Number.CompareTo(b.Number));
            return comments;
        }

        static Vector3d Vector(string text)
        {
            string[] parts = (text ?? "").Split(',');
            if (parts.Length == 3 &&
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) &&
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double z)) return new Vector3d(x, y, z);
            return Vector3d.ZAxis;
        }

        static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

        /// <summary>The document's comments, in the order of their numbers.</summary>
        internal IReadOnlyList<Comment> Comments(RhinoDoc doc) => SceneOf(doc).Comments;

        // ------------------------------------------------------------- aiming

        Aim AimAt(RhinoView view, ScreenPoint point)
        {
            RhinoDoc doc = view.Document;
            RhinoViewport viewport = view.ActiveViewport;
            Scene scene = SceneOf(doc);
            if (scene.AimStale || scene.Targets == null || scene.Targets.ViewportId != viewport.Id)
            {
                scene.Strokes = CollectStrokes(doc);
                scene.Targets = CollectTargets(doc, viewport);
                scene.AimStale = false;
            }

            Vector3d towardCamera = -viewport.CameraDirection;
            towardCamera.Unitize();
            var pointer = new Point2d(point.X, point.Y);

            // 1. A sketch line near the pointer: the comment snaps onto the line.
            Aim best = null;
            double nearest = CommentSnap * Toolbar.Scale(view);
            foreach (Stroke stroke in scene.Strokes)
            {
                Point2d? a = ToScreen(viewport, stroke.Points[0]);
                for (int i = 1; i < stroke.Points.Length; i++)
                {
                    Point2d? b = ToScreen(viewport, stroke.Points[i]);
                    if (a.HasValue && b.HasValue)
                    {
                        Vector2d ab = b.Value - a.Value, ap = pointer - a.Value;
                        double lengthSquared = ab.X * ab.X + ab.Y * ab.Y;
                        double t = lengthSquared > 0 ? Math.Max(0, Math.Min(1, (ap.X * ab.X + ap.Y * ab.Y) / lengthSquared)) : 0;
                        Point2d on = a.Value + ab * t;
                        double distance = on.DistanceTo(pointer);
                        if (distance < nearest)
                        {
                            nearest = distance;
                            best = new Aim
                            {
                                Screen = on,
                                Point = stroke.Points[i - 1] + (stroke.Points[i] - stroke.Points[i - 1]) * t,
                                Normal = towardCamera,
                                Sketch = stroke.Id,
                                Chip = "Sketch · " + SketchName(stroke.Attributes),
                            };
                        }
                    }
                    a = b;
                }
            }

            if (best == null && ViewLine(viewport, point, out Line line))
            {
                // 2. The surface under the pointer. 3. The construction plane.
                Hit hit = HitSurface(viewport, line, scene.Targets);
                if (hit != null)
                {
                    RhinoObject obj = doc.Objects.FindId(hit.ObjectId);
                    best = new Aim { Screen = pointer, Point = hit.Point, Normal = hit.Normal, Object = hit.ObjectId, Chip = obj != null ? "Layer · " + LayerPath(doc, obj) : "" };
                }
                else
                {
                    hit = HitPlane(viewport, line, viewport.ConstructionPlane());
                    if (hit != null) best = new Aim { Screen = pointer, Point = hit.Point, Normal = hit.Normal };
                }
            }
            if (best == null) return null;
            if (best.Normal * towardCamera < 0) best.Normal = -best.Normal; // it faces whoever made it
            best.View = view.RuntimeSerialNumber;
            return best;
        }

        static string SketchName(ObjectAttributes attributes) => string.IsNullOrEmpty(attributes.Name) ? "Sketch" : attributes.Name;

        static string LayerPath(RhinoDoc doc, RhinoObject obj)
        {
            int index = obj.Attributes.LayerIndex;
            return index >= 0 && index < doc.Layers.Count && doc.Layers[index] != null ? doc.Layers[index].FullPath : "";
        }

        // What a comment is on, as two words for its tag: ("Sketch", its name) or
        // ("Layer", the object's layer). Null once that sketch or object is gone.
        static string[] LinkOf(RhinoDoc doc, Comment comment)
        {
            if (comment.Sketch != Guid.Empty)
            {
                RhinoObject sketch = doc.Objects.FindId(comment.Sketch);
                return sketch != null && !sketch.IsDeleted ? new[] { "Sketch", SketchName(sketch.Attributes) } : null;
            }
            if (comment.Object != Guid.Empty)
            {
                RhinoObject obj = doc.Objects.FindId(comment.Object);
                string layer = obj != null && !obj.IsDeleted ? LayerPath(doc, obj) : "";
                return layer.Length > 0 ? new[] { "Layer", layer } : null;
            }
            return null;
        }

        // "Sketch 4" for the next sketch, going by the names already given.
        static string NextSketchName(RhinoDoc doc)
        {
            int highest = 0;
            foreach (RhinoObject obj in StrokeObjects(doc))
            {
                string name = obj.Attributes.Name ?? "";
                if ((name.StartsWith("Sketch ", StringComparison.Ordinal) || name.StartsWith("Stroke ", StringComparison.Ordinal)) && int.TryParse(name.Substring(7), out int number)) highest = Math.Max(highest, number);
            }
            return "Stroke " + (highest + 1);
        }

        // -------------------------------------------------------------- mouse

        // A click with the Comment tool.
        void CommentClick(RhinoView view, ScreenPoint point)
        {
            editor?.Commit(); // a comment still being written is kept as it stands
            Comment existing = LabelAt(view, point);
            if (existing != null)
            {
                // The paperclip at the end of the label chooses files for the comment;
                // anywhere else on the label opens its text.
                if (PlaceLabel(view.ActiveViewport, view.Document, existing, Toolbar.Scale(view), out LabelPlace place) &&
                    place.AddImage.Width > 0 && place.AddImage.Contains(point))
                    PickCommentFiles(view, existing);
                else
                    Write(view, existing);
                return;
            }
            Aim target = AimAt(view, point);
            if (target == null) return;
            int number = 1;
            foreach (Comment comment in SceneOf(view.Document).Comments) number = Math.Max(number, comment.Number + 1);
            Write(view, new Comment { Number = number, Point = target.Point, Normal = target.Normal, Sketch = target.Sketch, Object = target.Object });
        }

        /// <summary>The pointer has moved over a view with no button down.</summary>
        internal void Hover(RhinoView view, ScreenPoint point)
        {
            if (!active || view == null || Dragging) return;
            HoverPlaneGrid(view, point); // the middle of a picked plane's grid: see PlaneGrid.cs
            Comment over = writing == null ? LabelAt(view, point) : null;
            Aim next = tool == SketchTool.Comment && over == null && writing == null ? AimAt(view, point) : null;
            Guid overId = over?.Id ?? Guid.Empty;
            bool same = overId == overComment && (aim == null) == (next == null) &&
                        (aim == null || (aim.View == next.View && aim.Screen.DistanceTo(next.Screen) < 0.5 && aim.Chip == next.Chip && aim.Sketch == next.Sketch));
            overComment = overId;
            aim = next;
            if (!same) view.Redraw();
        }

        /// <summary>The pointer has left the views, or is on the toolbar.</summary>
        internal void HoverEnd()
        {
            if (aim == null && overComment == Guid.Empty && overPlaneGrid == Guid.Empty) return;
            aim = null;
            overComment = Guid.Empty;
            overPlaneGrid = Guid.Empty;
            RhinoDoc.ActiveDoc?.Views.Redraw();
        }

        // The comment whose label is under a point of the view: its card, or the picture it carries above that.
        Comment LabelAt(RhinoView view, ScreenPoint point)
        {
            if (view?.Document == null) return null;
            RhinoDoc doc = view.Document;
            double scale = Toolbar.Scale(view);
            List<Comment> comments = SceneOf(doc).Comments;
            for (int i = comments.Count - 1; i >= 0; i--) // the last painted is on top
            {
                Comment comment = comments[i];
                if (!comment.Visible) continue;
                if (PlaceLabel(view.ActiveViewport, doc, comment, scale, out LabelPlace place) &&
                    (place.Pill.Contains(point) || place.FilesBox.Contains(point))) return comment;
            }
            return null;
        }

        // Where a comment's label is in a viewport, in the viewport's pixels: the pill,
        // and where the picture goes. False when its point is out of sight.
        bool LabelBox(RhinoViewport viewport, RhinoDoc doc, Comment comment, double scale, out System.Drawing.RectangleF pill, out ScreenPoint corner, out LabelPicture label)
        {
            bool there = PlaceLabel(viewport, doc, comment, scale, out LabelPlace place);
            pill = place.Pill;
            corner = place.Corner;
            label = place.Label;
            return there;
        }

        // The same, with what the comment carries (its one picture and that picture's buttons,
        // or the chips inside the label), and the paperclip at the end of the label while the
        // pointer is on it with the Comment tool.
        bool PlaceLabel(RhinoViewport viewport, RhinoDoc doc, Comment comment, double scale, out LabelPlace place)
        {
            place = default(LabelPlace);
            Point2d? screen = ToScreen(viewport, comment.Point);
            System.Drawing.Size size = viewport.Size;
            if (!screen.HasValue || screen.Value.X < 0 || screen.Value.Y < 0 || screen.Value.X > size.Width || screen.Value.Y > size.Height) return false;

            bool beingWritten = writing != null && writing.Id == comment.Id && writingView != null && writingView.ActiveViewportID == viewport.Id;
            bool pointedAt = !beingWritten && comment.Id != Guid.Empty && comment.Id == overComment;
            string[] link = pointedAt ? LinkOf(doc, comment) : null;
            bool addImage = pointedAt && active && tool == SketchTool.Comment;
            double writingHeight = beingWritten ? WritingHeight : 0;

            // Its one picture goes above the label, as a thumbnail, under the tag that says what
            // the comment is on. Anything else it carries goes inside the label, as chips, each
            // with an x to take its file off while the Comment tool is in use.
            CommentFile picture = comment.Picture;
            bool hasImage = picture != null;
            List<CommentFile> chips = !hasImage && comment.Files.Count > 0 ? comment.Files : null;
            bool removable = chips != null && active && tool == SketchTool.Comment;
            double imageWidth = 0, imageHeight = 0, room = 0;
            if (hasImage)
            {
                // What there is between the label and the top of the viewport, for a picture made larger.
                double card = CardHeight(comment.Text, beingWritten, writingHeight, pointedAt);
                double above = screen.Value.Y / scale - LabelLift - card - ImageGap - 2 * ImagePad - 6;
                ImageSize(picture, enlarged.Contains(comment.Id), size.Width / scale - 16, above, out imageWidth, out imageHeight);
                room = imageHeight + 2 * ImagePad + ImageGap;
            }

            // (With the pointer on it, a label shows all of its words.)
            LabelPicture label = LabelFor(comment, link, beingWritten, scale, addImage, room, chips, removable, pointedAt, writingHeight);
            double left = Math.Round(screen.Value.X - label.AnchorX * scale), top = Math.Round(screen.Value.Y - label.AnchorY * scale);
            place.Label = label;
            place.Corner = new ScreenPoint((int)left, (int)top);
            place.Pill = new System.Drawing.RectangleF((float)(left + label.Pill.X * scale), (float)(top + label.Pill.Y * scale), (float)(label.Pill.Width * scale), (float)(label.Pill.Height * scale));
            if (label.AddImage.Width > 0)
                place.AddImage = new System.Drawing.RectangleF((float)(left + label.AddImage.X * scale), (float)(top + label.AddImage.Y * scale), (float)(label.AddImage.Width * scale), (float)(label.AddImage.Height * scale));
            if (hasImage) PlaceImage(ref place, imageWidth, imageHeight, screen.Value.X, size.Width, scale);
            else if (label.Chips.Width > 0)
            {
                place.HasChips = true;
                place.FilesBox = new System.Drawing.Rectangle((int)Math.Round(left + label.Chips.X * scale), (int)Math.Round(top + label.Chips.Y * scale),
                    (int)Math.Ceiling(label.Chips.Width * scale), (int)Math.Ceiling(label.Chips.Height * scale));
            }
            return true;
        }

        // How tall the box a comment is being typed in is: on Windows it grows with the lines typed.
#if MAC
        double WritingHeight => WritingRow; // typed in a dialog: the label keeps a line's room
#else
        double WritingHeight => editor != null && editor.IsOpen ? editor.BoxHeight : WritingRow;
#endif

        // ------------------------------------------------------------ writing

        // Open the box for a comment's text: a new comment's, or one already there.
        void Write(RhinoView view, Comment comment)
        {
            writing = comment;
            writingView = view;
            aim = null;
            overComment = Guid.Empty;
            if (editor == null) editor = new CommentEditor { Finished = FinishWriting };
#if MAC
            editor.Attach = AttachWhileWriting;             // the dialog's Attach button
            editor.Attached = () => FilesInWords(writing);  // what the comment carries, for the dialog to say
            editor.Open(view.Document, comment.Text);
#else
            editor.PasteImage = PasteCommentFiles; // Ctrl + V with a picture, or copied files, on the clipboard
            editor.Attach = AttachWhileWriting;    // the paperclip at the head of the box
            editor.Resized = () => writingView?.Redraw(); // the label under the box grows with it
            PlaceEditor(true);
#endif
            if (!editor.IsOpen)
            {
                // No box, so nothing can be typed: the comment is let go.
                writing = null;
                writingView = null;
            }
            view.Redraw();
        }

#if !MAC
        // Put the box over the label's words, which move when the view does. The box is held
        // by its lower left corner: as lines are typed it grows upwards, as the label does.
        void PlaceEditor(bool open)
        {
            if (writing == null || writingView?.Document == null) return;
            double scale = Toolbar.Scale(writingView);
            if (!LabelBox(writingView.ActiveViewport, writingView.Document, writing, scale, out System.Drawing.RectangleF pill, out ScreenPoint corner, out LabelPicture label))
            {
                if (!open) editor.Commit(); // its point has gone out of sight
                return;
            }
            var at = new ScreenPoint(corner.X + (int)Math.Round(label.TextLeft * scale), (int)Math.Round(pill.Bottom - 3 * scale));
            ScreenPoint onScreen = writingView.ClientToScreen(at);
            // The box begins with the paperclip, then the words.
            if (open) editor.Open(onScreen, scale, WritingClip + WritingWidth, WritingRow, writing.Text, WritingClip, ClipIcon(scale, false), ClipIcon(scale, true));
            else editor.MoveTo(onScreen, scale);
        }
#endif

        /// <summary>
        /// The text box has closed. Null means Esc: a new comment is dropped, an old one
        /// stays as it was (files given while typing are dropped with it). Text is kept; no
        /// text removes the comment, unless it carries a file, which is a comment in itself.
        /// </summary>
        internal void FinishWriting(string text)
        {
            Comment comment = writing;
            RhinoView view = writingView;
            writing = null;
            writingView = null;
            if (comment == null) return;
            RhinoDoc doc = view?.Document;
            if (doc != null)
            {
                text = text?.Trim();
                bool newFiles = comment.Files.Exists(file => file.New != null); // given while the text was being typed
                Guid kept = text != null ? comment.Id : Guid.Empty; // the comment as it is in the document afterwards
                if (comment.Id == Guid.Empty)
                {
                    if (!string.IsNullOrEmpty(text) || (text != null && newFiles)) kept = AddComment(doc, view, comment, text);
                }
                else if (text != null && (text != comment.Text || newFiles))
                {
                    uint record = doc.BeginUndoRecord("Comment");
                    RhinoObject obj = doc.Objects.FindId(comment.Id);
                    if (obj != null && text.Length == 0 && comment.Files.Count == 0)
                    {
                        doc.Objects.Delete(obj, true, true);
                        kept = Guid.Empty;
                    }
                    else if (obj != null)
                    {
                        ObjectAttributes attributes = obj.Attributes.Duplicate();
                        attributes.SetUserString(CommentTextKey, text);
                        if (newFiles) WriteFiles(attributes, comment.Files);
                        doc.Objects.ModifyAttributes(obj, attributes, true);
                    }
                    doc.EndUndoRecord(record);
                }
                lastWritten = kept;
                lastWrittenAt = System.Environment.TickCount;
                SceneStale();
                doc.Views.Redraw();
            }
            RhinoApp.SetFocusToMainWindow();
        }

        // Its object's id: empty if Rhino would not add it.
        Guid AddComment(RhinoDoc doc, RhinoView view, Comment comment, string text)
        {
            // Its group's layer: a sublayer of "Comments", made here if it is not there yet.
            int layer = AnnotationGroups.LayerForNew(doc, true, out int group);
            var attributes = new ObjectAttributes();
            if (layer >= 0) attributes.LayerIndex = layer;
            attributes.Mode = ObjectMode.Hidden; // Rhino is to leave comments alone, as it does sketches
            attributes.Name = "Comment " + comment.Number;
            attributes.SetUserString(CommentKey, comment.Number.ToString(CultureInfo.InvariantCulture));
            attributes.SetUserString(AnnotationGroups.GroupKey, group.ToString(CultureInfo.InvariantCulture));
            attributes.SetUserString(CommentTextKey, text);
            attributes.SetUserString(CommentNormalKey, Number(comment.Normal.X) + "," + Number(comment.Normal.Y) + "," + Number(comment.Normal.Z));
            if (comment.Sketch != Guid.Empty) attributes.SetUserString(CommentOnKey, "sketch " + comment.Sketch);
            else if (comment.Object != Guid.Empty) attributes.SetUserString(CommentOnKey, "object " + comment.Object);
            if (comment.Files.Count > 0) WriteFiles(attributes, comment.Files);
            RhinoViewport viewport = view.ActiveViewport;
            Point3d camera = viewport.CameraLocation, target = viewport.CameraTarget;
            attributes.SetUserString(CommentViewKey, string.Join(";", viewport.Name,
                Number(camera.X) + "," + Number(camera.Y) + "," + Number(camera.Z),
                Number(target.X) + "," + Number(target.Y) + "," + Number(target.Z)));

            uint record = doc.BeginUndoRecord("Comment");
            Guid id = doc.Objects.AddPoint(comment.Point, attributes);
            doc.EndUndoRecord(record);
            return id;
        }

        // The eraser passes over a view: comments whose label or point it touches go.
        bool EraseCommentsAt(RhinoView view, ScreenPoint point, double radius)
        {
            RhinoDoc doc = view.Document;
            double scale = Toolbar.Scale(view);
            bool erased = false;
            foreach (Comment comment in SceneOf(doc).Comments.ToArray())
            {
                if (!comment.Visible) continue;
                if (!LabelBox(view.ActiveViewport, doc, comment, scale, out System.Drawing.RectangleF pill, out _, out _)) continue;
                Point2d? at = ToScreen(view.ActiveViewport, comment.Point);
                bool touched = pill.Contains(point) || (at.HasValue && at.Value.DistanceTo(new Point2d(point.X, point.Y)) < radius);
                if (!touched) continue;
                RhinoObject obj = doc.Objects.FindId(comment.Id);
                if (obj == null) continue;
                BeginChange(doc);
                erased |= doc.Objects.Delete(obj, true, true);
            }
            if (erased) SceneStale();
            return erased;
        }

        // ----------------------------------------------------------- painting

        sealed class CommentMarks : DisplayConduit
        {
            readonly SketchController controller;

            public CommentMarks(SketchController controller) => this.controller = controller;

            // Over everything: a comment is read, not modelled with.
            protected override void DrawForeground(DrawEventArgs e)
            {
                try
                {
                    controller.PaintComments(e);
                }
                catch (Exception ex)
                {
                    Enabled = false;
                    RhinoApp.WriteLine("Crayon comments: " + ex.Message);
                }
            }
        }

        void PaintComments(DrawEventArgs e)
        {
            RhinoDoc doc = e.RhinoDoc;
            RhinoView view = e.Viewport.ParentView;
            if (doc == null || view == null) return;
#if MAC
            MacDisplay.Note(e); // how dense the display is where this view is being drawn
#endif
            double scale = Toolbar.Scale(view);

            // (A picture being made for the agent shows the comments as they stand: not the one being typed, nor where the next would go.)
            bool writingHere = !PicturingView && writing != null && writingView != null && writingView.ActiveViewportID == e.Viewport.Id && writingView.Document == doc;
            foreach (Comment comment in SceneOf(doc).Comments)
            {
                if (!comment.Visible) continue;
                Comment shown = writingHere && writing.Id == comment.Id ? writing : comment;
                if (PlaceLabel(e.Viewport, doc, shown, scale, out LabelPlace place))
                {
                    e.Display.DrawBitmap(place.Label.Bitmap, place.Corner.X, place.Corner.Y);
                    if (place.HasImage) PaintCommentImage(e, doc, shown, place, scale);
                }
            }
            if (writingHere)
            {
                // A new comment is not in the document until it has text.
                if (writing.Id == Guid.Empty && PlaceLabel(e.Viewport, doc, writing, scale, out LabelPlace place))
                {
                    e.Display.DrawBitmap(place.Label.Bitmap, place.Corner.X, place.Corner.Y);
                    if (place.HasImage) PaintCommentImage(e, doc, writing, place, scale);
                }
#if !MAC
                // The view may have moved under the in-place text box.
                Eto.Forms.Application.Instance.AsyncInvoke(() => PlaceEditor(false));
#endif
            }

            if (active && !PicturingView && tool == SketchTool.Comment && aim != null && aim.View == view.RuntimeSerialNumber && view.ActiveViewportID == e.Viewport.Id)
            {
                LabelPicture ghost = GhostFor(aim.Sketch != Guid.Empty, aim.Chip, scale);
                e.Display.DrawBitmap(ghost.Bitmap, (int)Math.Round(aim.Screen.X - ghost.AnchorX * scale), (int)Math.Round(aim.Screen.Y - ghost.AnchorY * scale));
            }
        }

        LabelPicture Cached(string key, Func<LabelPicture> make)
        {
            if (labels.TryGetValue(key, out LabelPicture picture)) return picture;
            if (labels.Count > 400)
            {
                foreach (LabelPicture old in labels.Values) old.Bitmap.Dispose();
                labels.Clear();
            }
            return labels[key] = make();
        }

        // A comment's label. With a link, the dark tag above it says what the comment is
        // on. While it is being written, the words are left out: the text box sits there,
        // writingHeight tall. chips are the files shown inside the label, above the words
        // (removable: each with an x); whole shows every line of the words, not only the
        // first few. addImage puts the paperclip at the end of the label; imageRoom is the
        // height left clear above it for the comment's one picture, which is painted separately.
        LabelPicture LabelFor(Comment comment, string[] link, bool beingWritten, double scale, bool addImage = false, double imageRoom = 0,
            List<CommentFile> chips = null, bool removable = false, bool whole = false, double writingHeight = 0)
        {
            const char next = '\u001f'; // between the parts of the key: nothing a comment's words have in them
            var key = new StringBuilder();
            key.Append(comment.Number).Append(next).Append(beingWritten ? "" : comment.Text).Append(next)
               .Append(link == null ? "" : link[0] + " " + link[1]).Append(next)
               .Append(beingWritten).Append(writingHeight.ToString("R", CultureInfo.InvariantCulture)).Append(next)
               .Append(scale.ToString("R", CultureInfo.InvariantCulture)).Append(Theme.Dark).Append(addImage).Append(whole).Append(removable).Append(next)
               .Append(imageRoom.ToString("R", CultureInfo.InvariantCulture));
            if (chips != null)
                foreach (CommentFile file in chips)
                    key.Append(next).Append(file.Id).Append('|').Append(file.Name).Append('|').Append(file.Width).Append('x').Append(file.Height).Append('|').Append(file.Size);
            int number = comment.Number;
            string words = comment.Text;
            return Cached(key.ToString(), () =>
            {
                var label = new LabelPicture();
                using (System.Drawing.Bitmap bitmap = LabelBitmap(number, words, chips, removable, link, beingWritten, writingHeight, whole, addImage, imageRoom, scale, label))
                    label.Bitmap = new DisplayBitmap(bitmap);
                return label;
            });
        }

        // The painting of a label, which needs nothing of Rhino: its picture, and, put into
        // "label", where things are in it.
        static System.Drawing.Bitmap LabelBitmap(int number, string words, List<CommentFile> files, bool removable, string[] link,
            bool beingWritten, double writingHeight, bool whole, bool addImage, double imageRoom, double scale, LabelPicture label)
        {
            words = words ?? "";
            Media.FormattedText digits = Picture.Text(number.ToString(CultureInfo.InvariantCulture), 10.5, Wpf.FontWeights.Bold, White);
            ChipSet chips = files != null && files.Count > 0 ? ChipSet.Of(files, removable) : null;

            // The words, line by line. None while they are being typed, and none for a comment
            // that is only its files.
            string shown = words.Length > 0 || chips != null ? words : "Comment";
            string[] lines = beingWritten || shown.Length == 0 ? new string[0] : LinesOf(shown, whole ? MostLines : RestLines);
            var texts = new Media.FormattedText[lines.Length];
            double wordsWidth = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Length == 0) continue; // a line left empty
                texts[i] = Picture.Text(lines[i], LabelTextSize, Wpf.FontWeights.SemiBold, Picture.Ink, MaxTextWidth);
                wordsWidth = Math.Max(wordsWidth, Math.Ceiling(texts[i].WidthIncludingTrailingWhitespace));
            }
            double lineHeight = LabelLine, pad = (PillHeight - lineHeight) / 2;

            // Down the card: the chips, then the words or the box they are typed in. One line of
            // words and no chips make it PillHeight tall.
            double contentWidth = Math.Max(beingWritten ? WritingClip + WritingWidth : wordsWidth, chips != null ? chips.Width : 0);
            double down = 0, chipsTop = 0, wordsTop = 0;
            if (chips != null)
            {
                chipsTop = ChipInset;
                down = chipsTop + chips.Height;
            }
            if (beingWritten) down += (chips != null ? 2 : 3) + writingHeight + 3;
            else if (lines.Length > 0)
            {
                wordsTop = down + (chips != null ? 1 : pad);
                down = wordsTop + lines.Length * lineHeight + pad;
            }
            else down += ChipInset;
            double cardHeight = Math.Max(PillHeight, down);

            // The paperclip lengthens the card to the right only: the words stay where they were.
            double plainWidth = 3 + DiscSize + PillGap + contentWidth + PillEnd;
            double pillWidth = plainWidth + (addImage ? AddImageRoom : 0);

            Media.FormattedText kind = null, name = null;
            double tagWidth = 0;
            if (link != null)
            {
                kind = Picture.Text(link[0], 10.5, Wpf.FontWeights.Medium, White);
                name = Picture.Text(link[1], 10.5, Wpf.FontWeights.SemiBold, White, 220);
                tagWidth = 7 + kind.WidthIncludingTrailingWhitespace + 5 + name.WidthIncludingTrailingWhitespace + 8;
            }
            double above = (link != null ? TagHeight + TagGap : 0) + imageRoom;
            double width = Math.Ceiling(Math.Max(plainWidth + 2 * (pillWidth - plainWidth), tagWidth)) + 2 * PictureMargin;
            double pillTop = PictureMargin + above, pillLeft = (width - plainWidth) / 2;
            double height = pillTop + cardHeight + LabelLift + 5 + PictureMargin;
            var pill = new Wpf.Rect(pillLeft, pillTop, pillWidth, cardHeight);
            var anchor = new Wpf.Point(width / 2, pillTop + cardHeight + LabelLift);
            double contentLeft = pillLeft + 3 + DiscSize + PillGap;
            var add = addImage ? new Wpf.Rect(pill.Right - PillEnd - AddImageRoom + 4, pillTop + 2, AddImageRoom, PillHeight - 4) : new Wpf.Rect(0, 0, 0, 0);

            label.AnchorX = anchor.X;
            label.AnchorY = anchor.Y;
            label.Pill = pill;
            label.TextLeft = contentLeft;
            label.AddImage = add;
            label.Chips = chips != null ? new Wpf.Rect(contentLeft, pillTop + chipsTop, chips.Width, chips.Height) : new Wpf.Rect(0, 0, 0, 0);
            label.Removes = chips != null ? chips.RemovesAt(contentLeft, pillTop + chipsTop) : new Wpf.Rect[0];

            return Picture.Render(width, height, scale, context =>
            {
                // The point itself, then the card above it.
                context.DrawEllipse(Picture.Fill(White), null, anchor, 4.5, 4.5);
                context.DrawEllipse(Picture.Fill(Picture.Accent), null, anchor, 3, 3);
                Picture.Card(context, pill, PillHeight / 2);
                var disc = new Wpf.Point(pillLeft + 3 + DiscSize / 2, pillTop + PillHeight / 2);
                context.DrawEllipse(Picture.Fill(Picture.Accent), null, disc, DiscSize / 2, DiscSize / 2);
                context.DrawText(digits, new Wpf.Point(disc.X - digits.Width / 2, disc.Y - digits.Height / 2));
                if (chips != null) chips.Paint(context, contentLeft, pillTop + chipsTop);
                for (int i = 0; i < texts.Length; i++)
                    if (texts[i] != null) context.DrawText(texts[i], new Wpf.Point(contentLeft, pillTop + wordsTop + i * lineHeight));
                if (addImage) PaintAddImage(context, add);

                if (link != null)
                {
                    var tag = new Wpf.Rect((width - tagWidth) / 2, PictureMargin, tagWidth, TagHeight);
                    context.DrawRoundedRectangle(Picture.Fill(TagDark), null, tag, 8, 8);
                    context.PushOpacity(0.55);
                    context.DrawText(kind, new Wpf.Point(tag.X + 7, tag.Y + (TagHeight - kind.Height) / 2));
                    context.Pop();
                    context.DrawText(name, new Wpf.Point(tag.X + 7 + kind.WidthIncludingTrailingWhitespace + 5, tag.Y + (TagHeight - name.Height) / 2));
                }
            });
        }

        static double labelLine;

        // How tall a line of a label's words is.
        static double LabelLine => labelLine > 0 ? labelLine : (labelLine = Picture.Text("Ag", LabelTextSize, Wpf.FontWeights.SemiBold, Picture.Ink).Height);

        // How tall a label's card is when it holds words and no chips: what a picture above it has to clear.
        static double CardHeight(string words, bool beingWritten, double writingHeight, bool whole)
        {
            if (beingWritten) return Math.Max(PillHeight, writingHeight + 6);
            int lines = LinesOf(string.IsNullOrEmpty(words) ? "Comment" : words, whole ? MostLines : RestLines).Length;
            return PillHeight + (Math.Max(1, lines) - 1) * LabelLine;
        }

        static readonly Dictionary<string, string[]> wrapped = new Dictionary<string, string[]>();

        // A label's words as the lines it shows them in, no more than "most" of them: the last
        // then ends in an ellipsis. Remembered, because a label asks every time it is placed.
        static string[] LinesOf(string words, int most)
        {
            string key = most + "\u001f" + words;
            if (wrapped.TryGetValue(key, out string[] lines)) return lines;
            Func<string, double> measure = text => Picture.Text(text, LabelTextSize, Wpf.FontWeights.SemiBold, Picture.Ink).WidthIncludingTrailingWhitespace;
            List<string> made = WrapWords(words, MaxTextWidth, measure, most, out bool more);
            if (more)
            {
                // The ellipsis goes after the last words shown, not on a line left empty.
                while (made.Count > 1 && made[made.Count - 1].Length == 0) made.RemoveAt(made.Count - 1);
                string last = made[made.Count - 1];
                while (last.Length > 0 && measure(last + "…") > MaxTextWidth) last = last.Substring(0, last.Length - 1).TrimEnd();
                made[made.Count - 1] = last + "…";
            }
            if (wrapped.Count > 400) wrapped.Clear();
            return wrapped[key] = made.ToArray();
        }

        /// <summary>
        /// Words as lines no wider than "width", going by "measure": broken at every new line
        /// typed, and where a line is full at its last space (a word longer than a whole line
        /// is broken where it must be). No more than "most" lines: "more" says there were more.
        /// </summary>
        internal static List<string> WrapWords(string words, double width, Func<string, double> measure, int most, out bool more)
        {
            var lines = new List<string>();
            more = false;
            foreach (string typed in (words ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string rest = typed.TrimEnd();
                do
                {
                    if (lines.Count >= most)
                    {
                        more = true;
                        return lines;
                    }
                    int take = rest.Length;
                    if (take > 1 && measure(rest) > width)
                    {
                        // The most letters that fit,
                        int fits = 1, tooMany = rest.Length;
                        while (tooMany - fits > 1)
                        {
                            int middle = (fits + tooMany) / 2;
                            if (measure(rest.Substring(0, middle)) <= width) fits = middle;
                            else tooMany = middle;
                        }
                        take = fits;
                        if (rest[fits] != ' ')
                        {
                            // back to the end of the last whole word among them, if there is one.
                            int space = rest.LastIndexOf(' ', fits - 1);
                            if (space > 0 && rest.Substring(0, space).Trim().Length > 0) take = space;
                            else if (take > 1 && char.IsLowSurrogate(rest[take])) take--; // not through the middle of one character
                        }
                    }
                    lines.Add(rest.Substring(0, take).TrimEnd());
                    rest = rest.Substring(take).TrimStart();
                } while (rest.Length > 0);
            }
            return lines;
        }

        // Where a comment would land: a ring, filled once it has snapped onto a sketch
        // line, and beside it a dark chip naming the sketch or the layer.
        LabelPicture GhostFor(bool snapped, string chip, double scale)
        {
            return Cached(string.Join("\n", "ghost", snapped, chip, scale), () =>
            {
                Media.FormattedText words = chip.Length > 0 ? Picture.Text(chip, 10.5, Wpf.FontWeights.Medium, White, 260) : null;
                double chipWidth = words != null ? Math.Ceiling(words.WidthIncludingTrailingWhitespace) + 14 : 0;
                var centre = new Wpf.Point(PictureMargin + 10, PictureMargin + 10);
                double width = centre.X + 12 + chipWidth + PictureMargin, height = centre.Y + 10 + 18 + PictureMargin;
                System.Drawing.Bitmap bitmap = Picture.Render(width, height, scale, context =>
                {
                    if (snapped)
                    {
                        context.DrawEllipse(Picture.Fill(Picture.Accent), null, centre, 10, 10);
                        context.DrawEllipse(Picture.Fill(White), null, centre, 8.5, 8.5);
                        context.DrawEllipse(Picture.Fill(Picture.Accent), null, centre, 6, 6);
                    }
                    else
                    {
                        context.DrawEllipse(Picture.Fill(Picture.Accent), null, centre, 8, 8);
                        context.DrawEllipse(Picture.Fill(White), null, centre, 6, 6);
                    }
                    if (words != null)
                    {
                        var box = new Wpf.Rect(centre.X + 12, centre.Y + 10, chipWidth, 18);
                        context.DrawRoundedRectangle(Picture.Fill(ChipDark), null, box, 6, 6);
                        context.DrawText(words, new Wpf.Point(box.X + 7, box.Y + (18 - words.Height) / 2));
                    }
                });
                using (bitmap)
                    return new LabelPicture { Bitmap = new DisplayBitmap(bitmap), AnchorX = centre.X, AnchorY = centre.Y };
            });
        }
    }

#if MAC
    /// <summary>
    /// Where a comment's text is typed on a Mac: a small dialog. Return (or Save) keeps the
    /// text, Shift + Return starts a new line, Esc (or Cancel) gives up, and saving no text
    /// removes the comment unless it carries files. Attach chooses files for it; the dialog
    /// names what it carries.
    ///
    /// On Windows the text is typed in place, in a bare box floating over the label (the
    /// class below). Putting that box in the right spot takes the viewport's place on
    /// screen in the window system's own units, which nobody has been able to try on a Mac.
    /// A dialog needs none of it, and takes the same calls.
    /// </summary>
    internal sealed class CommentEditor
    {
        Eto.Forms.Dialog<string> dialog;
        Eto.Forms.TextArea box;
        string pendingText;
        int session;

        /// <summary>Called once when the dialog closes, with the text: null if it was given up.</summary>
        public Action<string> Finished;

        /// <summary>The Attach button: choose files for the comment. Says what the comment then carries.</summary>
        public Func<string> Attach;

        /// <summary>What the comment carries as the dialog opens, in words: empty for nothing.</summary>
        public Func<string> Attached;

        public bool IsOpen => pendingText != null;

        public void Open(RhinoDoc doc, string text)
        {
            Commit();
            pendingText = text ?? "";
            int current = ++session;
            // Once the click that asked for it has been dealt with: a dialog must not open in the
            // middle of Rhino's mouse handling.
            Eto.Forms.Application.Instance.AsyncInvoke(() => Ask(doc, current));
        }

        void Ask(RhinoDoc doc, int current)
        {
            if (!IsOpen || session != current) return;
            string result = null;
            try
            {
                // Four lines' room: with more, the box scrolls.
                var input = box = new Eto.Forms.TextArea { Text = pendingText, Size = new Eto.Drawing.Size(320, 76), Wrap = true, AcceptsReturn = true, AcceptsTab = false };
                var keys = new Eto.Forms.Label { Text = "Return keeps the comment. Shift + Return starts a new line.", Width = 320, Wrap = Eto.Forms.WrapMode.Word, TextColor = Eto.Drawing.Colors.Gray };
                var save = new Eto.Forms.Button { Text = "Save" };
                var cancel = new Eto.Forms.Button { Text = "Cancel" };
                var attach = new Eto.Forms.Button { Text = "Attach…", ToolTip = "Attach files to the comment" };
                // What the comment carries, by name: nothing to say until it carries something.
                var carried = new Eto.Forms.Label { Width = 320, Wrap = Eto.Forms.WrapMode.Word, TextColor = Eto.Drawing.Colors.Gray };
                Action<string> say = names =>
                {
                    carried.Text = string.IsNullOrEmpty(names) ? "" : "Attached: " + names;
                    carried.Visible = !string.IsNullOrEmpty(names);
                };
                say(Attached?.Invoke());
                using var asking = dialog = new Eto.Forms.Dialog<string> { Title = "Comment", Padding = 16, Resizable = false };
                save.Click += (s, e) => asking.Close(Plain(input.Text));
                cancel.Click += (s, e) => asking.Close(null);
                input.KeyDown += (s, e) =>
                {
                    // Return alone is Save's; with Shift it is left to the box, which starts a new line.
                    if (e.Key != Eto.Forms.Keys.Enter || e.Shift) return;
                    e.Handled = true;
                    asking.Close(Plain(input.Text));
                };
                attach.Click += (s, e) =>
                {
                    if (Attach != null) say(Attach());
                    input.Focus();
                };
                asking.DefaultButton = save;
                asking.AbortButton = cancel;
                asking.Content = new Eto.Forms.StackLayout
                {
                    Spacing = 12,
                    Items = { input, keys, carried, new Eto.Forms.StackLayout { Orientation = Eto.Forms.Orientation.Horizontal, Spacing = 8, Items = { attach, cancel, save } } },
                };
                asking.Shown += (s, e) => input.Focus();
                result = asking.ShowModal(Rhino.UI.RhinoEtoApp.MainWindowForDocument(doc));
            }
            catch (Exception ex)
            {
                Rhino.RhinoApp.WriteLine("Crayon comments: " + ex.Message);
            }
            Finish(current, result);
        }

        /// <summary>Close, keeping what has been typed.</summary>
        public void Commit()
        {
            if (IsOpen) Close(Plain(box?.Text ?? pendingText));
        }

        /// <summary>Close as Esc does.</summary>
        public void Cancel()
        {
            if (IsOpen) Close(null);
        }

        // What was typed, with its new lines written one way.
        static string Plain(string text) => (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

        /// <summary>For tests: type into the box.</summary>
        internal void Type(string text)
        {
            if (box != null) box.Text = text;
            else if (IsOpen) pendingText = text ?? "";
        }

        void Close(string text)
        {
            int current = session;
            try
            {
                dialog?.Close(text);
            }
            finally { Finish(current, text); }
        }

        void Finish(int current, string text)
        {
            if (!IsOpen || session != current) return;
            pendingText = null;
            dialog = null;
            box = null;
            Finished?.Invoke(text);
        }
    }
#else
    /// <summary>
    /// The box a comment's text is typed in: a bare text area floating over the comment's
    /// label in the viewport, with a paperclip at its head that attaches files. Return keeps
    /// the text, Shift + Return starts a new line, Esc gives up, and clicking anywhere else
    /// keeps it too. The box is a line tall and grows upwards with the lines typed, up to
    /// MostLines; with more it scrolls, and a bar a few pixels wide shows at its right.
    /// </summary>
    internal sealed class CommentEditor
    {
        /// <summary>The most lines the box shows before it scrolls.</summary>
        public const int MostLines = 4;

        const string Hint = "Add a comment, then Return";
        const float FontPoints = 8.6f;
        const double LineGuess = 15.3; // a line of the box's font, until the box itself says

        Eto.Forms.Form form;
        Eto.Forms.TextArea box;
        Wpf.Controls.TextBox native; // the same box as WPF has it: null if that is not what Eto made of it
        Eto.Drawing.Color back;      // the label's own colour, light or dark: the box is part of the label
        bool done = true;
        bool held;             // the focus is away for a moment (the file picker): the box stays open
        ScreenPoint at;        // the box's lower left corner on screen, in pixels
        double scale = 1;
        double width, textWidth; // of the box, and of the words in it (the box less the paperclip)
        double row;            // how tall it is with one line
        double line = LineGuess;

        /// <summary>Called once when the box closes, with the text: null if Esc was pressed.</summary>
        public Action<string> Finished;

        /// <summary>
        /// Ctrl + V was pressed. True if there was a picture (or copied files) on the clipboard
        /// and it has been taken for the comment; false leaves the paste to the box, which takes text.
        /// </summary>
        public Func<bool> PasteImage;

        /// <summary>The paperclip was clicked: choose files for the comment.</summary>
        public Action Attach;

        /// <summary>The box has grown or shrunk with the lines in it.</summary>
        public Action Resized;

        public bool IsOpen => !done;

        /// <summary>How tall the box is, in pixels at 100 % display scaling.</summary>
        public double BoxHeight { get; private set; }

        /// <summary>
        /// Open with its lower left corner at a place on screen (in pixels). Width and row
        /// (its height with one line in it) are in pixels at 100 % display scaling. With
        /// clipWidth, that much of the width at the head is the paperclip (clip, and clipOver
        /// while the pointer is on it); the rest is the text.
        /// </summary>
        public void Open(ScreenPoint corner, double scale, double width, double row, string text,
            double clipWidth = 0, Eto.Drawing.Image clip = null, Eto.Drawing.Image clipOver = null)
        {
            Commit();
            held = false;
            at = corner;
            this.scale = scale;
            Eto.Forms.Control content = Build(text, width, row, clipWidth, clip, clipOver);
            // An earlier box can still report losing the focus after this one has opened:
            // each box only ever speaks for itself.
            Eto.Forms.TextArea mine = box;
            form = new Eto.Forms.Form
            {
                WindowStyle = Eto.Forms.WindowStyle.None,
                ShowInTaskbar = false,
                Resizable = false,
                Minimizable = false,
                Maximizable = false,
                BackgroundColor = back,
                Padding = 0,
                Content = content,
                ClientSize = new Eto.Drawing.Size((int)width, (int)Math.Round(BoxHeight)),
                Owner = Rhino.UI.RhinoEtoApp.MainWindow,
            };
            done = false;
            box.KeyDown += (s, e) =>
            {
                if (box != mine) return;
                if (e.Key == Eto.Forms.Keys.Enter && !e.Shift)
                {
                    e.Handled = true; // Return keeps the comment; with Shift it is the box's, and starts a new line
                    Commit();
                }
                else if (e.Key == Eto.Forms.Keys.Escape)
                {
                    e.Handled = true;
                    Cancel();
                }
                else if (e.Key == Eto.Forms.Keys.V && e.Control && !e.Alt && !e.Shift && PasteImage != null && PasteImage())
                {
                    e.Handled = true; // a picture or files: there is no text to put in the box
                }
            };
            box.LostFocus += (s, e) => { if (box == mine && !held) Commit(); };
            box.TextChanged += (s, e) => { if (box == mine && !done) Fit(); };
            Place();
            form.Show();
            box.Focus();
            box.CaretIndex = box.Text.Length;
            Fit(); // on screen now, the box can count its own lines
        }

        /// <summary>
        /// The box, and the paperclip at its head, as they fill the form. Made apart from the
        /// form, so that they can be looked at without Rhino (mac/tests/Drawing).
        /// </summary>
        internal Eto.Forms.Control Build(string text, double width, double row, double clipWidth, Eto.Drawing.Image clip, Eto.Drawing.Image clipOver)
        {
            this.width = width;
            this.row = row;
            textWidth = clip != null ? width - clipWidth : width;
            Media.Color glass = Picture.Glass, ink = Picture.Ink;
            back = Eto.Drawing.Color.FromArgb(glass.R, glass.G, glass.B);
            box = new Eto.Forms.TextArea
            {
                Text = text ?? "",
                Wrap = true,
                AcceptsReturn = true, // for Shift + Return: Return alone is taken before the box sees it
                AcceptsTab = false,
                BackgroundColor = back,
                TextColor = Eto.Drawing.Color.FromArgb(ink.R, ink.G, ink.B),
                Font = new Eto.Drawing.Font("Segoe UI", FontPoints),
                Size = new Eto.Drawing.Size(10, 10), // it takes the room the form gives it, not the room a text area asks for
            };
            Eto.Forms.TextArea mine = box;
            line = LineGuess;
            native = box.ControlObject as Wpf.Controls.TextBox;
            if (native != null)
            {
                try
                {
                    line = native.FontFamily.LineSpacing * native.FontSize;
                    Dress(native, Hint, Math.Max(0, (row - line) / 2), glass, ink, Picture.Muted);
                }
                catch (Exception)
                {
                    native = null; // a plain text area then: it takes lines all the same, with the system's own frame and bar
                }
            }
            BoxHeight = HeightFor(GuessLines(box.Text));
            if (!(clipWidth > 0) || clip == null) return box;

            // The paperclip is painted, not a button: it never takes the focus from the text.
            bool over = false;
            var button = new Eto.Forms.Drawable
            {
                Size = new Eto.Drawing.Size((int)clipWidth, (int)row),
                BackgroundColor = back,
                Cursor = Eto.Forms.Cursors.Pointer,
                ToolTip = "Attach files",
            };
            // Beside the first line, however many lines there are.
            button.Paint += (s, e) => e.Graphics.DrawImage(over && clipOver != null ? clipOver : clip, 0, 0, (float)clipWidth, (float)row);
            button.MouseEnter += (s, e) => { over = true; button.Invalidate(); };
            button.MouseLeave += (s, e) => { over = false; button.Invalidate(); };
            button.MouseDown += (s, e) =>
            {
                if (box != mine || done || held || Attach == null) return;
                e.Handled = true;
                held = true; // whatever the click and the picker do to the focus, the box stays
                // Once the click has been dealt with: a dialog must not open in the middle of it.
                Eto.Forms.Application.Instance.AsyncInvoke(() =>
                {
                    try
                    {
                        if (box == mine && !done) Attach?.Invoke();
                    }
                    finally
                    {
                        held = false;
                        if (box == mine && !done) TakeFocus();
                    }
                });
            };
            return new Eto.Forms.TableLayout
            {
                Padding = 0,
                Spacing = new Eto.Drawing.Size(0, 0),
                BackgroundColor = back,
                Rows = { new Eto.Forms.TableRow(new Eto.Forms.TableCell(button, false), new Eto.Forms.TableCell(box, true)) { ScaleHeight = true } },
            };
        }

        // The bar at the right of a box with more lines than it shows: four pixels wide, a
        // rounded grey thumb and nothing else. (THUMB is the thumb's colour.)
        const string ThinBar =
            "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ScrollBar'>" +
            "<Setter Property='Width' Value='4'/><Setter Property='MinWidth' Value='4'/>" +
            "<Setter Property='Background' Value='Transparent'/>" +
            "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>" +
            "<Grid Background='Transparent'><Track Name='PART_Track' IsDirectionReversed='True'><Track.Thumb><Thumb>" +
            "<Thumb.Template><ControlTemplate TargetType='Thumb'><Border Background='THUMB' CornerRadius='1.5' Margin='0,1,1,1'/></ControlTemplate></Thumb.Template>" +
            "</Thumb></Track.Thumb></Track></Grid>" +
            "</ControlTemplate></Setter.Value></Setter></Style>";

        /// <summary>
        /// The box as WPF has it, made to look like part of the label: no frame, the label's
        /// own colours, lines that wrap, "pad" above and below them, a bar a few pixels wide in
        /// place of the system's, and a hint while the box is empty. (WPF's text box has no
        /// hint of its own: it is painted as the box's background.)
        /// </summary>
        internal static void Dress(Wpf.Controls.TextBox box, string hint, double pad, Media.Color back, Media.Color ink, Media.Color muted)
        {
            box.BorderThickness = new Wpf.Thickness(0);
            box.Padding = new Wpf.Thickness(0, pad, 0, pad);
            box.TextWrapping = Wpf.TextWrapping.Wrap;
            box.AcceptsReturn = true;
            box.AcceptsTab = false;
            box.VerticalContentAlignment = Wpf.VerticalAlignment.Top;
            box.HorizontalScrollBarVisibility = Wpf.Controls.ScrollBarVisibility.Disabled;
            box.VerticalScrollBarVisibility = Wpf.Controls.ScrollBarVisibility.Hidden; // until there is more than the box shows (Lines)
            box.SpellCheck.IsEnabled = false;
            box.Foreground = new Media.SolidColorBrush(ink);
            box.CaretBrush = new Media.SolidColorBrush(ink);
            // The thumb: the hint's grey, half as strong.
            string thumb = "#80" + muted.R.ToString("X2") + muted.G.ToString("X2") + muted.B.ToString("X2");
            box.Resources[typeof(Wpf.Controls.Primitives.ScrollBar)] = Wpf.Markup.XamlReader.Parse(ThinBar.Replace("THUMB", thumb));

            var plain = new Media.SolidColorBrush(back);
            var words = new Wpf.Controls.TextBlock
            {
                Text = hint,
                FontFamily = box.FontFamily,
                FontSize = box.FontSize,
                Foreground = new Media.SolidColorBrush(muted),
            };
            // Where the box's own first line begins: it sets its words in by two pixels.
            var plate = new Wpf.Controls.Border { Background = plain, Padding = new Wpf.Thickness(2, pad, 0, 0), Child = words };
            var shown = new Media.VisualBrush(plate) { Stretch = Media.Stretch.None, AlignmentX = Media.AlignmentX.Left, AlignmentY = Media.AlignmentY.Top };
            Action show = () => box.Background = string.IsNullOrEmpty(box.Text) ? (Media.Brush)shown : plain;
            box.TextChanged += (s, e) => show();
            show();
        }

        // How tall the box is with this many lines in it: no more than MostLines' worth. With
        // more than one line it has a pixel to spare, so that at no display scaling does
        // rounding leave the last line a hair short of fitting (which would make it scroll).
        double HeightFor(int lines)
        {
            int shown = Math.Max(1, Math.Min(MostLines, lines));
            return Math.Ceiling(row + (shown - 1) * line) + (shown > 1 ? 1 : 0);
        }

        // Size the box to the lines in it.
        void Fit()
        {
            double height = HeightFor(Lines());
            if (height == BoxHeight) return;
            BoxHeight = height;
            Place();
            Resized?.Invoke();
        }

        // The lines the words take, wrapped as the box wraps them. The bar shows only when
        // there are more than the box does: the count is made without it, so that the bar
        // coming and going (it takes a little of the width) can never change the count.
        int Lines()
        {
            if (native != null)
            {
                try
                {
                    native.VerticalScrollBarVisibility = Wpf.Controls.ScrollBarVisibility.Hidden;
                    native.UpdateLayout();
                    int count = native.LineCount;
                    if (count > MostLines) native.VerticalScrollBarVisibility = Wpf.Controls.ScrollBarVisibility.Auto;
                    if (count > 0) return count;
                }
                catch (Exception)
                {
                    // Not laid out yet: a guess will do until it is.
                }
            }
            return GuessLines(box?.Text);
        }

        // The same without asking the box, which cannot say before it is on screen.
        int GuessLines(string text)
        {
            if (string.IsNullOrEmpty(text)) return 1;
            double pixels = FontPoints * 96 / 72;
            return Math.Max(1, SketchController.WrapWords(text, textWidth - 6,
                words => Picture.Text(words, pixels, Wpf.FontWeights.Normal, Picture.Ink).WidthIncludingTrailingWhitespace, MostLines + 1, out _).Count);
        }

        // Where the box is and how large: held by its lower left corner, so that it grows upwards.
        void Place()
        {
            if (form == null || done) return;
            // The form uses logical pixels. Rhino 9's Eto screen origins can differ
            // from physical monitor origins divided by DPI, even at equal scales.
            int height = (int)Math.Round(BoxHeight);
            var size = new Eto.Drawing.Size((int)width, height);
#if RHINO9
            var anchor = Rhino.UI.EtoExtensions.ToEtoScreen(at);
            var corner = new Eto.Drawing.Point((int)Math.Round(anchor.X), (int)Math.Round(anchor.Y) - height);
#else
            var corner = new Eto.Drawing.Point((int)Math.Round(at.X / scale), (int)Math.Round(at.Y / scale) - height);
#endif
            if (form.ClientSize != size)
            {
                // Growing: up first, then longer, so that it never shows below its place. Shrinking: the other way.
                if (size.Height > form.ClientSize.Height)
                {
                    form.Location = corner;
                    form.ClientSize = size;
                    return;
                }
                form.ClientSize = size;
            }
            form.Location = corner;
        }

        /// <summary>
        /// Do something that takes the focus away (the file picker) without the box closing
        /// over it; the box has the focus again afterwards, to go on typing.
        /// </summary>
        public void Hold(Action work)
        {
            if (done) return;
            bool already = held;
            held = true;
            try
            {
                work();
            }
            finally
            {
                if (!already)
                {
                    held = false;
                    if (!done) TakeFocus();
                }
            }
        }

        // Back to the box, with the caret after what has been typed.
        void TakeFocus()
        {
            try
            {
                form?.BringToFront();
                if (box == null) return;
                box.Focus();
                box.CaretIndex = (box.Text ?? "").Length;
            }
            catch (Exception)
            {
                // The box is closing.
            }
        }

        /// <summary>The box's lower left corner has moved (the view under it has).</summary>
        public void MoveTo(ScreenPoint corner, double scale)
        {
            // Moving a viewport can change its screen origin without changing the point in the view.
            if (corner == at && scale == this.scale) return;
            at = corner;
            this.scale = scale;
            Place();
        }

        /// <summary>Close, keeping what has been typed.</summary>
        public void Commit() => Finish((box?.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n'));

        /// <summary>Close as Esc does.</summary>
        public void Cancel() => Finish(null);

        /// <summary>For tests: type into the box.</summary>
        internal void Type(string text)
        {
            if (!done) box.Text = text;
        }

        void Finish(string text)
        {
            if (done) return;
            done = true; // closing the box makes it lose the focus, which comes back here
            Eto.Forms.Form closing = form;
            form = null;
            try
            {
                closing?.Close();
            }
            catch (Exception)
            {
                // Already closing.
            }
            Finished?.Invoke(text);
        }
    }
#endif
}
