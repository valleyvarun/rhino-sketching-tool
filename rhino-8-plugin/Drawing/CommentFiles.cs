using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using JsonMap = System.Collections.Generic.Dictionary<string, object>;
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
    /// <summary>
    /// The files a comment carries: pictures, and files of any other kind.
    ///
    /// Putting them on, with the Comment tool:
    ///   - while a comment's text is being typed, the paperclip at the head of the text box
    ///     opens a file picker (any number of files), and Ctrl + V takes a picture, or
    ///     files copied in Explorer, from the clipboard (Windows; a Mac's dialog has a
    ///     button for it);
    ///   - point at a comment that is already there: the paperclip at the end of its label
    ///     does the same.
    ///
    /// A single picture shows as a thumbnail above the label (CommentImages.cs). Anything
    /// more, or a file that is not a picture, shows as chips inside the label, above its
    /// words: an icon, the file's name, and a picture's size in pixels or a file's in
    /// bytes. With the Comment tool each chip has an x that takes its file off.
    ///
    /// The files are kept on the comment's own Rhino object, as user text beside the
    /// comment's words: a short list saying what there is, and each file itself under a key
    /// of its own, so that listing the comments never has to read the files. So they are in
    /// the 3dm file, go with the comment when it is copied, and come back with it on Undo.
    /// A picture is made no larger than 1280 pixels first; any other file is kept as it is,
    /// up to 5 MB. Only what the document itself holds is ever handed to the agent: a
    /// document cannot name a file on this computer to be sent.
    /// </summary>
    public sealed partial class SketchController
    {
        const string CommentFilesKey = "SketchingTool.CommentFiles";    // what the comment carries: a JSON list of id, name, size and, for a picture, kind, width and height
        const string CommentFileDataKey = "SketchingTool.CommentFile."; // + a file's id: the file itself, as base64

        internal const int MaxCommentFiles = 8;           // on one comment
        const long MaxFileBytes = 5L * 1024 * 1024;       // a file that is not a picture, as it is kept

        const double ChipHeight = 20, ChipGap = 3;        // a file's chip, and the space between two
        const double ChipInset = (PillHeight - ChipHeight) / 2; // from the top of the label down to its first chips
        const double ChipsWidth = MaxTextWidth;           // a row of chips is no wider than a line of words: the next chip starts a new row
        const double ChipNameWidth = 130;                 // a longer name is cut short

        static readonly string[] PictureFiles = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff" };

        // ------------------------------------------------- kept on the comment

        static bool PlainId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 32) return false;
            foreach (char c in id)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))) return false;
            return true;
        }

        // A file's name as a name and nothing more: no folders, nothing a file system refuses.
        // (It comes from the document, and is used to name the file the agent is given.)
        static string PlainName(string name)
        {
            name = name ?? "";
            int cut = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
            if (cut >= 0) name = name.Substring(cut + 1);
            var plain = new StringBuilder();
            foreach (char c in name) plain.Append(c < ' ' || "\\/:*?\"<>|".IndexOf(c) >= 0 ? '-' : c);
            string text = plain.ToString().Trim(' ', '.');
            if (text.Length > 80)
            {
                // The end of a name says what kind of file it is: that is kept.
                int dot = text.LastIndexOf('.');
                string ending = dot > 0 && text.Length - dot <= 12 ? text.Substring(dot) : "";
                text = text.Substring(0, 80 - ending.Length).TrimEnd(' ', '.') + ending;
            }
            return text.Length > 0 ? text : "file";
        }

        static double Positive(object value) => value is double number && number > 0 && number < 1e12 ? Math.Floor(number) : 0;

        /// <summary>What a comment carries, going by what its object says: the files themselves are not read.</summary>
        internal static List<CommentFile> ReadFiles(ObjectAttributes attributes)
        {
            var files = new List<CommentFile>();
            string listed = attributes.GetUserString(CommentFilesKey);
            if (!string.IsNullOrEmpty(listed))
            {
                foreach (object item in Json.List(Json.Parse(listed)))
                {
                    JsonMap map = Json.Map(item);
                    string id = Json.Text(map.At("id")), kind = Json.Text(map.At("kind"));
                    if (!PlainId(id) || files.Count >= MaxCommentFiles || files.Exists(other => other.Id == id)) continue;
                    var file = new CommentFile { Id = id, Name = PlainName(Json.Text(map.At("name"))), Size = (long)Positive(map.At("size")) };
                    int width = (int)Positive(map.At("width")), height = (int)Positive(map.At("height"));
                    if ((kind == "png" || kind == "jpg") && width > 0 && height > 0)
                    {
                        file.Kind = kind;
                        file.Width = width;
                        file.Height = height;
                    }
                    files.Add(file);
                }
                return files;
            }
            // A comment from before it could carry files: its one picture.
            string[] image = (attributes.GetUserString(CommentImageKey) ?? "").Split(';');
            if (image.Length >= 3 && PlainId(image[0]) &&
                int.TryParse(image[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int imageWidth) && imageWidth > 0 &&
                int.TryParse(image[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int imageHeight) && imageHeight > 0)
            {
                string kind = image.Length > 3 && image[3] == "jpg" ? "jpg" : "png";
                files.Add(new CommentFile { Id = image[0], Name = "image." + kind, Kind = kind, Width = imageWidth, Height = imageHeight });
            }
            return files;
        }

        // A file as it is kept: base64 text. Null if the comment has none by that id.
        static string StoredData(ObjectAttributes attributes, string fileId)
        {
            string data = attributes.GetUserString(CommentFileDataKey + fileId);
            if (!string.IsNullOrEmpty(data)) return data;
            // The one picture of a comment from before it could carry files.
            string old = attributes.GetUserString(CommentImageKey) ?? "";
            return old.StartsWith(fileId + ";", StringComparison.Ordinal) ? attributes.GetUserString(CommentImageDataKey) : null;
        }

        static byte[] StoredBytes(RhinoDoc doc, Guid commentId, string fileId)
        {
            if (doc == null || commentId == Guid.Empty) return null;
            RhinoObject obj = doc.Objects.FindId(commentId);
            string data = obj == null ? null : StoredData(obj.Attributes, fileId);
            return string.IsNullOrEmpty(data) ? null : Convert.FromBase64String(data);
        }

        // Make a comment's attributes carry exactly these files. What a file that stays has
        // in the document is left as it is (and moved to its own key, for the picture of a
        // comment from before it could carry files); a new file is written.
        static void WriteFiles(ObjectAttributes attributes, List<CommentFile> files)
        {
            foreach (CommentFile old in ReadFiles(attributes))
            {
                string key = CommentFileDataKey + old.Id;
                if (!files.Exists(file => file.Id == old.Id && file.New == null)) attributes.SetUserString(key, null);
                else if (string.IsNullOrEmpty(attributes.GetUserString(key)))
                {
                    string data = StoredData(attributes, old.Id);
                    if (!string.IsNullOrEmpty(data)) attributes.SetUserString(key, data);
                }
            }
            attributes.SetUserString(CommentImageKey, null);
            attributes.SetUserString(CommentImageDataKey, null);

            var list = new List<object>();
            foreach (CommentFile file in files)
            {
                string key = CommentFileDataKey + file.Id;
                if (file.New != null) attributes.SetUserString(key, Convert.ToBase64String(file.New));
                else if (string.IsNullOrEmpty(attributes.GetUserString(key))) continue; // there is nothing of it to keep
                var item = new JsonMap { ["id"] = file.Id, ["name"] = file.Name, ["size"] = file.Size };
                if (file.IsPicture)
                {
                    item["kind"] = file.Kind;
                    item["width"] = file.Width;
                    item["height"] = file.Height;
                }
                list.Add(item);
            }
            attributes.SetUserString(CommentFilesKey, list.Count > 0 ? Json.Write(list) : null);
        }

        // Give a comment that is in the document these files, in place of the ones it had. One step for Undo.
        void StoreFiles(RhinoDoc doc, Guid commentId, List<CommentFile> files)
        {
            RhinoObject obj = doc.Objects.FindId(commentId);
            if (obj == null) return;
            uint record = doc.BeginUndoRecord("Comment file");
            try
            {
                ObjectAttributes attributes = obj.Attributes.Duplicate();
                WriteFiles(attributes, files);
                doc.Objects.ModifyAttributes(obj, attributes, true);
            }
            finally { if (record != 0) doc.EndUndoRecord(record); }
            if (files.Count != 1 || !files[0].IsPicture) enlarged.Remove(commentId); // there is no picture left to show large
            SceneStale();
            doc.Views.Redraw();
        }

        // Take one file off a comment that is in the document.
        void RemoveFile(RhinoDoc doc, Guid commentId, string fileId)
        {
            RhinoObject obj = doc.Objects.FindId(commentId);
            if (obj == null) return;
            List<CommentFile> files = ReadFiles(obj.Attributes);
            if (files.RemoveAll(file => file.Id == fileId) > 0) StoreFiles(doc, commentId, files);
        }

        // ------------------------------------------------------------- making

        static string NewFileId() => Guid.NewGuid().ToString("N").Substring(0, 12);

        // A picture, as a comment keeps it. Null if it cannot be made ready.
        static CommentFile PictureFrom(Eto.Drawing.Image image, string stem)
        {
            if (!PrepareImage(image, out byte[] bytes, out int width, out int height)) return null;
            string kind = IsPng(bytes) ? "png" : "jpg";
            return new CommentFile { Id = NewFileId(), Name = PlainName(stem + "." + kind), Kind = kind, Width = width, Height = height, Size = bytes.Length, New = bytes };
        }

        // A file on this computer, as a comment keeps it: a picture made small enough, or
        // the file as it is. Null, with a line saying why, for one that cannot be kept.
        static CommentFile FileFrom(string path)
        {
            string name = "That file";
            try
            {
                name = Path.GetFileName(path);
                if (Array.IndexOf(PictureFiles, Path.GetExtension(path).ToLowerInvariant()) >= 0)
                {
                    try
                    {
                        using (var image = new Eto.Drawing.Bitmap(path))
                        {
                            CommentFile picture = PictureFrom(image, Path.GetFileNameWithoutExtension(path));
                            if (picture != null) return picture;
                        }
                    }
                    catch (Exception)
                    {
                        // Not a picture this system reads: kept as the file it is.
                    }
                }
                var info = new FileInfo(path);
                if (!info.Exists) return null;
                if (info.Length == 0)
                {
                    RhinoApp.WriteLine("Crayon comments: " + name + " is empty, so there is nothing to attach.");
                    return null;
                }
                if (info.Length > MaxFileBytes)
                {
                    RhinoApp.WriteLine("Crayon comments: " + name + " is larger than 5 MB, which is the most a comment keeps of one file.");
                    return null;
                }
                return new CommentFile { Id = NewFileId(), Name = PlainName(name), Size = info.Length, New = File.ReadAllBytes(path) };
            }
            catch (Exception ex)
            {
                RhinoApp.WriteLine("Crayon comments: " + name + " could not be attached (" + ex.Message + ").");
                return null;
            }
        }

        // As many of the files offered as a comment that already has some can still take.
        static List<CommentFile> Room(int has, List<CommentFile> offered)
        {
            int room = Math.Max(0, MaxCommentFiles - has);
            if (offered.Count <= room) return offered;
            RhinoApp.WriteLine("Crayon comments: a comment carries up to " + MaxCommentFiles + " files, so " +
                (offered.Count - room == 1 ? "one was" : (offered.Count - room) + " were") + " left out.");
            return offered.GetRange(0, room);
        }

        // ------------------------------------------------------------- adding

        // The file picker: any number of files, of any kind. Empty if it was given up.
        static List<CommentFile> ChooseFiles(RhinoDoc doc)
        {
            var chosen = new List<CommentFile>();
            try
            {
                var dialog = new Eto.Forms.OpenFileDialog { Title = "Attach files to the comment", MultiSelect = true };
                Func<bool> textEntry = () => true; // Esc is the dialog's while it is open
                KeyHook.TextEntry.Add(textEntry);
                Eto.Forms.DialogResult result;
#if MAC
                try { result = dialog.ShowDialog(Rhino.UI.RhinoEtoApp.MainWindowForDocument(doc)); }
#else
                try { result = dialog.ShowDialog(Rhino.UI.RhinoEtoApp.MainWindow); }
#endif
                finally { KeyHook.TextEntry.Remove(textEntry); }
                if (result != Eto.Forms.DialogResult.Ok) return chosen;
                foreach (string path in dialog.Filenames ?? new string[0])
                {
                    CommentFile file = string.IsNullOrEmpty(path) ? null : FileFrom(path);
                    if (file != null) chosen.Add(file);
                }
            }
            catch (Exception ex)
            {
                RhinoApp.WriteLine("Crayon comments: those files could not be attached (" + ex.Message + ").");
            }
            return chosen;
        }

        // The paperclip at the end of a comment's label: choose files for a comment that is in the document.
        void PickCommentFiles(RhinoView view, Comment comment)
        {
            Guid id = comment.Id;
            RhinoDoc doc = view.Document;
            // Once the click has been dealt with: a dialog must not open in the middle of Rhino's mouse handling.
            Eto.Forms.Application.Instance.AsyncInvoke(() =>
            {
                List<CommentFile> chosen = ChooseFiles(doc);
                RhinoObject obj = chosen.Count > 0 ? doc.Objects.FindId(id) : null;
                if (obj == null) return;
                List<CommentFile> files = ReadFiles(obj.Attributes);
                files.AddRange(Room(files.Count, chosen));
                StoreFiles(doc, id, files);
            });
        }

#if MAC
        // The Mac's dialog: its Attach button. Says what the comment then carries, for the dialog to show.
        string AttachWhileWriting()
        {
            Comment target = writing;
            if (target == null) return "";
            List<CommentFile> chosen = ChooseFiles(writingView?.Document);
            if (writing == target && chosen.Count > 0)
            {
                target.Files.AddRange(Room(target.Files.Count, chosen));
                writingView?.Redraw();
            }
            return FilesInWords(target);
        }

        static string FilesInWords(Comment comment)
        {
            if (comment == null || comment.Files.Count == 0) return "";
            var names = new List<string>();
            foreach (CommentFile file in comment.Files) names.Add(file.Name);
            return string.Join(", ", names);
        }
#else
        // The paperclip at the head of the box a comment is typed in. The files go into the
        // document with the text: until then they are the typed comment's own.
        void AttachWhileWriting()
        {
            Comment target = writing;
            if (target == null || editor == null) return;
            RhinoDoc doc = writingView?.Document;
            // The picker takes the focus, which would otherwise close the box and keep the comment as it stands.
            editor.Hold(() =>
            {
                List<CommentFile> chosen = ChooseFiles(doc);
                if (writing != target || chosen.Count == 0) return;
                target.Files.AddRange(Room(target.Files.Count, chosen));
                writingView?.Redraw();
            });
        }

        readonly Dictionary<string, Eto.Drawing.Image> clipIcons = new Dictionary<string, Eto.Drawing.Image>();

        // The paperclip as the text box shows it, in the label's colours, light or dark.
        Eto.Drawing.Image ClipIcon(double scale, bool pointedAt)
        {
            string key = scale.ToString("R", CultureInfo.InvariantCulture) + (pointedAt ? " over" : "") + (Theme.Dark ? " dark" : "");
            if (clipIcons.TryGetValue(key, out Eto.Drawing.Image made)) return made;
            using (System.Drawing.Bitmap bitmap = ClipPicture(scale, pointedAt))
            using (var stream = new MemoryStream())
            {
                bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                // Its pixels are the display's own: said so, it is drawn one for one and stays sharp.
                return clipIcons[key] = new Eto.Drawing.Icon((float)scale, new Eto.Drawing.Bitmap(stream.ToArray()));
            }
        }

        // The painting of it: grey, and dark while the pointer is on it.
        static System.Drawing.Bitmap ClipPicture(double scale, bool pointedAt)
        {
            double height = WritingRow; // beside the first line, however many lines the box has
            const double size = 13;
            Media.Color colour = pointedAt ? Picture.Ink : Picture.Muted;
            return Picture.Render(WritingClip, height, scale, context =>
                PaintGlyph(context, ClipGlyph, (WritingClip - size) / 2 - 1, (height - size) / 2, size, colour, 1.5));
        }

        // Ctrl + V in a comment's text box: a picture on the clipboard, or files copied in
        // Explorer, go onto the comment. False when there are none: text is the box's own to paste.
        bool PasteCommentFiles()
        {
            Comment target = writing;
            if (target == null) return false;
            try
            {
                Eto.Forms.Clipboard clipboard = Eto.Forms.Clipboard.Instance;
                var pasted = new List<CommentFile>();
                if (clipboard.ContainsUris)
                {
                    foreach (Uri uri in clipboard.Uris ?? new Uri[0])
                    {
                        CommentFile file = uri.IsFile && File.Exists(uri.LocalPath) ? FileFrom(uri.LocalPath) : null;
                        if (file != null) pasted.Add(file);
                    }
                }
                else if (!clipboard.ContainsText && clipboard.ContainsImage)
                {
                    using (Eto.Drawing.Image image = clipboard.Image)
                    {
                        CommentFile picture = image == null ? null : PictureFrom(image, "image");
                        if (picture != null) pasted.Add(picture);
                    }
                }
                if (pasted.Count == 0) return false;
                target.Files.AddRange(Room(target.Files.Count, pasted));
                writingView?.Redraw();
                return true;
            }
            catch (Exception ex)
            {
                RhinoApp.WriteLine("Crayon comments: that could not be pasted (" + ex.Message + ").");
                return false;
            }
        }
#endif

        // -------------------------------------------------------------- chips

        static string SizeInWords(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return Math.Max(1, (long)Math.Round(bytes / 1024.0)) + " KB";
            return (bytes / (1024.0 * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        }

        // What a comment carries, set out as chips: an icon, the name, and a picture's size in
        // pixels or a file's in bytes. Rows of them, the first on top. With removable, each
        // has an x at its end. They are painted inside the comment's label, above its words
        // (LabelBitmap), on the label's card: a shade darker than it, with no shadow of their own.
        sealed class ChipSet
        {
            const double Pad = 6, Icon = 12, Cross = 9;

            List<CommentFile> files;
            bool removable;
            Media.FormattedText[] names, details;
            Wpf.Rect[] boxes, removes; // from the chips' own top left corner

            public double Width, Height;

            public static ChipSet Of(List<CommentFile> files, bool removable)
            {
                int count = files.Count;
                var set = new ChipSet
                {
                    files = files,
                    removable = removable,
                    names = new Media.FormattedText[count],
                    details = new Media.FormattedText[count],
                    boxes = new Wpf.Rect[count],
                    removes = new Wpf.Rect[count],
                };
                double x = 0, y = 0;
                for (int i = 0; i < count; i++)
                {
                    CommentFile file = files[i];
                    set.names[i] = Picture.Text(file.Name, 11, Wpf.FontWeights.Medium, Picture.Ink, ChipNameWidth);
                    string detail = file.IsPicture
                        ? file.Width.ToString(CultureInfo.InvariantCulture) + "×" + file.Height.ToString(CultureInfo.InvariantCulture)
                        : SizeInWords(file.Size);
                    set.details[i] = Picture.Text(detail, 10.5, Wpf.FontWeights.Medium, Picture.Muted);
                    double chip = Pad + Icon + 5 + Math.Ceiling(set.names[i].WidthIncludingTrailingWhitespace) + 6 +
                                  Math.Ceiling(set.details[i].WidthIncludingTrailingWhitespace) + (removable ? 5 + Cross : 0) + Pad;
                    if (x > 0 && x + chip > ChipsWidth)
                    {
                        x = 0;
                        y += ChipHeight + ChipGap;
                    }
                    set.boxes[i] = new Wpf.Rect(x, y, chip, ChipHeight);
                    // The x answers over the whole end of the chip: it is a small thing to hit.
                    set.removes[i] = removable ? new Wpf.Rect(x + chip - Pad - Cross - 4, y, Cross + Pad + 4, ChipHeight) : new Wpf.Rect(0, 0, 0, 0);
                    x += chip + ChipGap;
                    set.Width = Math.Max(set.Width, set.boxes[i].X + chip);
                }
                set.Height = y + ChipHeight;
                return set;
            }

            /// <summary>Where each chip's x is, with the chips' top left corner at a place: no width for chips without one.</summary>
            public Wpf.Rect[] RemovesAt(double left, double top)
            {
                var placed = new Wpf.Rect[removes.Length];
                for (int i = 0; i < removes.Length; i++)
                    placed[i] = removes[i].Width > 0 ? new Wpf.Rect(left + removes[i].X, top + removes[i].Y, removes[i].Width, removes[i].Height) : new Wpf.Rect(0, 0, 0, 0);
                return placed;
            }

            public void Paint(Media.DrawingContext context, double left, double top)
            {
                for (int i = 0; i < files.Count; i++)
                {
                    var box = new Wpf.Rect(left + boxes[i].X, top + boxes[i].Y, boxes[i].Width, ChipHeight);
                    context.DrawRoundedRectangle(Picture.Fill(Picture.Well), new Media.Pen(Picture.Fill(Picture.Shade, Theme.Dark ? 0.1 : 0.07), 1), box, 6, 6);
                    double at = box.X + Pad, middle = box.Y + ChipHeight / 2;
                    if (files[i].IsPicture)
                        foreach (string part in PictureGlyph) PaintGlyph(context, part, at, middle - Icon / 2, Icon, Picture.Ink2, 1.5);
                    else
                        PaintGlyph(context, FileGlyph, at, middle - Icon / 2, Icon, Picture.Ink2, 1.5);
                    at += Icon + 5;
                    context.DrawText(names[i], new Wpf.Point(at, middle - names[i].Height / 2));
                    at += Math.Ceiling(names[i].WidthIncludingTrailingWhitespace) + 6;
                    context.DrawText(details[i], new Wpf.Point(at, middle - details[i].Height / 2));
                    at += Math.Ceiling(details[i].WidthIncludingTrailingWhitespace);
                    if (removable) PaintGlyph(context, RemoveGlyph, at + 5, middle - Cross / 2, Cross, Picture.Muted, 1.6);
                }
            }
        }

        // Where the x of a chip is in the viewport: empty when the chips have none.
        static System.Drawing.RectangleF RemoveBox(LabelPlace place, int chip, double scale)
        {
            Wpf.Rect box = place.Label.Removes[chip];
            if (box.Width <= 0) return System.Drawing.RectangleF.Empty;
            return new System.Drawing.RectangleF((float)(place.Corner.X + box.X * scale), (float)(place.Corner.Y + box.Y * scale),
                (float)(box.Width * scale), (float)(box.Height * scale));
        }

        // ------------------------------------------------------------- clicks

        // A click on what a comment carries. On its one picture: larger or smaller with any
        // tool, and (Comment tool, picture large) take it off. On a chip's x (Comment tool):
        // take that file off. True if the click was one of those.
        //
        // A click in the viewport closes the box a comment is being typed in, keeping the
        // comment as it stands (the box loses the focus). When that click was on the x of one
        // of that comment's own chips, the file is taken off and the box opens again, so that
        // taking a file off does not end the typing.
        bool CommentFileClick(RhinoView view, ScreenPoint point)
        {
            RhinoDoc doc = view.Document;
            if (doc == null) return false;
            double scale = Toolbar.Scale(view);
            // A comment still being typed is kept as it stands when the click is on what it
            // carries: a new one is then in the document, to be changed there like any other.
            if (writing != null && writingView == view && writing.Files.Count > 0 &&
                PlaceLabel(view.ActiveViewport, doc, writing, scale, out LabelPlace typed) && typed.FilesBox.Contains(point))
                editor?.Commit();

            List<Comment> comments = SceneOf(doc).Comments;
            for (int i = comments.Count - 1; i >= 0; i--) // the last painted is on top
            {
                Comment comment = comments[i];
                if (!comment.Visible || comment.Files.Count == 0) continue;
                if (!PlaceLabel(view.ActiveViewport, doc, comment, scale, out LabelPlace place) || !place.FilesBox.Contains(point)) continue;
                if (place.HasImage)
                {
                    if (place.Expand.Contains(point))
                    {
                        EndDrag();
                        if (!enlarged.Remove(comment.Id)) enlarged.Add(comment.Id);
                        view.Redraw();
                        return true;
                    }
                    if (tool == SketchTool.Comment && enlarged.Contains(comment.Id) && place.Remove.Contains(point))
                    {
                        EndDrag();
                        editor?.Commit(); // a comment still being written is kept as it stands
                        RemoveFile(doc, comment.Id, comment.Files[0].Id);
                        return true;
                    }
                }
                else if (place.HasChips && tool == SketchTool.Comment)
                {
                    for (int chip = 0; chip < comment.Files.Count && chip < place.Label.Removes.Length; chip++)
                    {
                        if (!RemoveBox(place, chip, scale).Contains(point)) continue;
                        EndDrag();
                        editor?.Commit();
                        Guid id = comment.Id;
                        bool typing = id != Guid.Empty && id == lastWritten && unchecked(System.Environment.TickCount - lastWrittenAt) < 600;
                        RemoveFile(doc, id, comment.Files[chip].Id);
                        if (typing)
                        {
                            Comment again = SceneOf(doc).Comments.Find(other => other.Id == id);
                            if (again != null) Write(view, again);
                        }
                        return true;
                    }
                }
            }
            return false;
        }

        // ------------------------------------------------------ for the agent

        /// <summary>A file on a comment that goes to the agent with a prompt.</summary>
        internal sealed class CommentFileRef
        {
            public Guid ObjectId;
            public string FileId;
            public string Name;     // as the comment shows it: "image.png"
            public string FileName; // as the file the prompt takes along is called: "comment-3-image.png"
            public string Label;    // what the chat calls it: "Comment 3 · image.png"
            public bool IsPicture;
            public int Width, Height;
            public long Size;
            public JsonMap Entry;   // what the prompt says of it; how it is attached is added once the file has been written out
        }

        /// <summary>
        /// What is said of a comment's files in the context a prompt carries: none for a
        /// comment that has none. The files are only written out when the prompt is sent.
        /// </summary>
        internal static List<CommentFileRef> FileRefsOf(RhinoObject obj)
        {
            var refs = new List<CommentFileRef>();
            string number = obj.Attributes.GetUserString(CommentKey) ?? "";
            foreach (CommentFile file in ReadFiles(obj.Attributes))
                refs.Add(new CommentFileRef
                {
                    ObjectId = obj.Id,
                    FileId = file.Id,
                    Name = file.Name,
                    FileName = PlainName("comment-" + (number.Length > 0 ? number : file.Id) + "-" + file.Name),
                    Label = "Comment " + number + " · " + file.Name,
                    IsPicture = file.IsPicture,
                    Width = file.Width,
                    Height = file.Height,
                    Size = file.Size,
                });
            return refs;
        }

        /// <summary>
        /// The file as a file, for the assistants: what the document holds of it, written
        /// once into Crayon's own folder under the name the prompt gives it. Null if the
        /// document no longer holds it.
        /// </summary>
        internal static string ExportFile(RhinoDoc doc, CommentFileRef file, string folder)
        {
            RhinoObject obj = doc.Objects.FindId(file.ObjectId);
            if (obj == null || !PlainId(file.FileId)) return null;
            string data = StoredData(obj.Attributes, file.FileId);
            if (string.IsNullOrEmpty(data)) return null;
            string home = Path.Combine(folder, file.FileId);
            Directory.CreateDirectory(home);
            string path = Path.Combine(home, PlainName(file.FileName));
            // Written once, and again only if what is there is not this file's length (another document's file of the same id).
            long length = (long)data.Length / 4 * 3 - (data.EndsWith("==", StringComparison.Ordinal) ? 2 : data.EndsWith("=", StringComparison.Ordinal) ? 1 : 0);
            var there = new FileInfo(path);
            if (!there.Exists || there.Length != length) File.WriteAllBytes(path, Convert.FromBase64String(data));
            return path;
        }
    }
}
