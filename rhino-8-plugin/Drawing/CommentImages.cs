using System;
using System.Collections.Generic;
using System.IO;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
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
    /// A comment's one picture. A comment can carry files (CommentFiles.cs); when all it
    /// carries is a single picture, that shows as a small thumbnail above the comment's
    /// label, with a button in its corner (two diagonal arrows) that makes it larger, and
    /// smaller again. That button answers whatever tool is in use, for as long as Crayon is
    /// on. Made larger, the picture has an x in its other corner that takes it off (Comment
    /// tool). With more than one file, or a file that is not a picture, the comment shows
    /// them as chips inside its label instead.
    ///
    /// A picture is made no larger than 1280 pixels before it is kept.
    /// </summary>
    public sealed partial class SketchController
    {
        // A comment from before it could carry files has its one picture in these two.
        const string CommentImageKey = "SketchingTool.CommentImage";         // "<id>;<width>;<height>;<png or jpg>"
        const string CommentImageDataKey = "SketchingTool.CommentImageData"; // the picture file itself, as base64

        const double ThumbWidth = 76, ThumbHeight = 52;    // the picture fits in this while it is small
        const double LargeWidth = 360, LargeHeight = 270;  // and in this once it has been made larger
        const double ImagePad = 3, ImageGap = 6;           // its frame, and the space between frame and label
        const double ImageButton = 18;                     // the buttons in its corners
        const double AddImageRoom = 22;                    // what the paperclip adds to a label's length
        const int ImageStoredSide = 1280;                  // the longer side of a picture as it is kept
        const int ImageStoredBytes = 700 * 1024;           // a PNG larger than this is kept as a JPEG if that is smaller

        // design/icons style: a 24 grid, round caps.
        const string LargerGlyph = "M15 3h6v6M9 21H3v-6M21 3l-7 7M3 21l7 -7";
        const string SmallerGlyph = "M4 14h6v6M20 10h-6V4M14 10l7 -7M3 21l7 -7";
        const string RemoveGlyph = "M6 6l12 12M18 6L6 18";
        // The paperclip: the one the chat's attach button has (UI/Web/agent.html).
        const string ClipGlyph = "M21.44 11.05l-9.19 9.19a6 6 0 0 1 -8.49 -8.49l8.57 -8.57A4 4 0 1 1 18 8.84l-8.59 8.57a2 2 0 0 1 -2.83 -2.83l8.49 -8.48";
        // A file that is not a picture: a sheet with its corner turned down.
        const string FileGlyph = "M14 3H7a2 2 0 0 0 -2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2 -2V8zM14 3v5h5";
        static readonly string[] PictureGlyph =
        {
            "M5.5 4.5h13a2 2 0 0 1 2 2v11a2 2 0 0 1 -2 2h-13a2 2 0 0 1 -2 -2v-11a2 2 0 0 1 2 -2z",
            "M3.9 16.6l4.6 -4.6 4 4 2.6 -2.6 5 5",
            "M8.3 9.3a1.2 1.2 0 1 0 2.4 0a1.2 1.2 0 1 0 -2.4 0z",
        };

        // A picture as it has been read, and as it has been handed to Rhino at the sizes asked for.
        sealed class CommentPicture
        {
            public Eto.Drawing.Bitmap Source;
            public readonly Dictionary<long, DisplayBitmap> Sized = new Dictionary<long, DisplayBitmap>(); // by width and height in pixels
        }

        // A comment's label as it lies in a viewport, in the viewport's pixels.
        struct LabelPlace
        {
            public LabelPicture Label;
            public ScreenPoint Corner;                  // where the label's picture goes
            public System.Drawing.RectangleF Pill;
            public System.Drawing.RectangleF AddImage;  // the paperclip at the end of the pill: empty unless it shows
            public bool HasImage;                       // its one picture, shown as itself
            public System.Drawing.Rectangle Card, Image; // the picture's frame, and the picture in it
            public System.Drawing.Rectangle Expand, Remove; // its buttons: larger or smaller, and take it off
            public bool HasChips;                       // or what it carries, as chips inside the label
            public System.Drawing.Rectangle FilesBox;   // where the picture's frame, or the chips, are: empty for a comment with no files
        }

        readonly Dictionary<string, CommentPicture> pictures = new Dictionary<string, CommentPicture>(); // by file id; null for one that cannot be read
        readonly HashSet<Guid> enlarged = new HashSet<Guid>(); // the comments whose picture is showing large (not kept in the file)
        readonly HashSet<string> unpaintable = new HashSet<string>(); // pictures (by file id) that failed to paint: left out from then on

        // ------------------------------------------------------------- layout

        // How big a comment's picture shows, in pixels at 100 %: within the thumbnail's box,
        // or the large one, which gives way to what room there is in the viewport.
        static void ImageSize(CommentFile picture, bool large, double roomWidth, double roomHeight, out double width, out double height)
        {
            double maxWidth = large ? Math.Min(LargeWidth, Math.Max(ThumbWidth, roomWidth)) : ThumbWidth;
            double maxHeight = large ? Math.Min(LargeHeight, Math.Max(ThumbHeight, roomHeight)) : ThumbHeight;
            double fit = Math.Min(maxWidth / picture.Width, maxHeight / picture.Height);
            if (large) fit = Math.Min(fit, 2); // a small picture is not blown up beyond recognition
            width = Math.Max(ImageButton + 6, Math.Round(picture.Width * fit));
            height = Math.Max(ImageButton + 6, Math.Round(picture.Height * fit));
        }

        // The picture's frame sits above the label, centred on the marked point but kept inside the viewport.
        static void PlaceImage(ref LabelPlace place, double width, double height, double anchorX, int viewportWidth, double scale)
        {
            int w = Math.Max(1, (int)Math.Round(width * scale)), h = Math.Max(1, (int)Math.Round(height * scale));
            int pad = (int)Math.Round(ImagePad * scale);
            int cardWidth = w + 2 * pad, cardHeight = h + 2 * pad;
            int bottom = (int)Math.Round(place.Pill.Top - ImageGap * scale);
            int left = (int)Math.Round(anchorX - cardWidth / 2.0);
            left = Math.Max(0, Math.Min(left, viewportWidth - cardWidth));
            place.HasImage = true;
            place.Card = new System.Drawing.Rectangle(left, bottom - cardHeight, cardWidth, cardHeight);
            place.FilesBox = place.Card;
            place.Image = new System.Drawing.Rectangle(left + pad, bottom - cardHeight + pad, w, h);
            int button = (int)Math.Round(ImageButton * scale), inset = (int)Math.Round(3 * scale);
            place.Expand = new System.Drawing.Rectangle(place.Image.Right - button - inset, place.Image.Top + inset, button, button);
            place.Remove = new System.Drawing.Rectangle(place.Image.Left + inset, place.Image.Top + inset, button, button);
        }

        // ----------------------------------------------------------- painting

        // Nothing that goes wrong with a picture may take the comments' labels with it: the
        // conduit that paints them gives up for good on an error (CommentMarks).
        void PaintCommentImage(DrawEventArgs e, RhinoDoc doc, Comment comment, LabelPlace place, double scale)
        {
            CommentFile file = comment.Picture;
            if (file == null || unpaintable.Contains(file.Id)) return;
            try
            {
                int margin = (int)Math.Round(PictureMargin * scale);
                e.Display.DrawBitmap(ImageCard(place.Card.Width, place.Card.Height, scale).Bitmap, place.Card.X - margin, place.Card.Y - margin);
                CommentPicture picture = PictureOf(doc, comment, file);
                if (picture != null) e.Display.DrawBitmap(Sized(picture, place.Image.Width, place.Image.Height), place.Image.X, place.Image.Y);
                // The buttons only answer while Crayon is on, so they only show then. A comment
                // that is not in the document yet has nothing to make larger.
                if (!active || comment.Id == Guid.Empty) return;
                bool large = enlarged.Contains(comment.Id);
                e.Display.DrawBitmap(ImageButtonPicture(large ? "smaller" : "larger", scale).Bitmap, place.Expand.X, place.Expand.Y);
                if (large && tool == SketchTool.Comment)
                    e.Display.DrawBitmap(ImageButtonPicture("remove", scale).Bitmap, place.Remove.X, place.Remove.Y);
            }
            catch (Exception ex)
            {
                unpaintable.Add(file.Id); // said once, and not tried again on every frame
                RhinoApp.WriteLine("Crayon comments: a comment's picture could not be shown (" + ex.Message + ").");
            }
        }

        // The frame: a white card, as the label is.
        LabelPicture ImageCard(int width, int height, double scale)
        {
            return Cached(string.Join("\n", "imagecard", width, height, scale, Theme.Dark), () =>
            {
                double w = width / scale, h = height / scale;
                System.Drawing.Bitmap bitmap = Picture.Render(w + 2 * PictureMargin, h + 2 * PictureMargin, scale, context =>
                    Picture.Card(context, new Wpf.Rect(PictureMargin, PictureMargin, w, h), 7));
                using (bitmap) return new LabelPicture { Bitmap = new DisplayBitmap(bitmap) };
            });
        }

        // A button on the picture: a dark square with a white sign, to show on any picture.
        LabelPicture ImageButtonPicture(string kind, double scale)
        {
            return Cached(string.Join("\n", "imagebutton", kind, scale), () =>
            {
                System.Drawing.Bitmap bitmap = Picture.Render(ImageButton, ImageButton, scale, context =>
                {
                    context.DrawRoundedRectangle(Picture.Fill(Picture.TipBack, 0.8), null, new Wpf.Rect(0, 0, ImageButton, ImageButton), 5.5, 5.5);
                    string glyph = kind == "remove" ? RemoveGlyph : kind == "smaller" ? SmallerGlyph : LargerGlyph;
                    PaintGlyph(context, glyph, 4, 4, ImageButton - 8, White, 1.7);
                });
                using (bitmap) return new LabelPicture { Bitmap = new DisplayBitmap(bitmap) };
            });
        }

        // An icon drawn on a 24 grid, put down at the size and line width asked for.
        static void PaintGlyph(Media.DrawingContext context, string path, double left, double top, double size, Media.Color colour, double stroke)
        {
            var pen = new Media.Pen(Picture.Fill(colour), stroke * 24 / size)
            {
                StartLineCap = Media.PenLineCap.Round,
                EndLineCap = Media.PenLineCap.Round,
                LineJoin = Media.PenLineJoin.Round,
            };
            context.PushTransform(new Media.TranslateTransform(left, top));
            context.PushTransform(new Media.ScaleTransform(size / 24, size / 24));
            context.DrawGeometry(null, pen, Media.Geometry.Parse(path));
            context.Pop();
            context.Pop();
        }

        // The paperclip at the end of a label that the pointer is on: it attaches files.
        static void PaintAddImage(Media.DrawingContext context, Wpf.Rect box)
        {
            const double size = 13;
            double left = box.X + (box.Width - size) / 2, top = box.Y + (box.Height - size) / 2;
            PaintGlyph(context, ClipGlyph, left, top, size, Picture.Ink2, 1.5);
        }

        // ------------------------------------------------------- the pictures

        CommentPicture PictureOf(RhinoDoc doc, Comment comment, CommentFile file)
        {
            if (pictures.TryGetValue(file.Id, out CommentPicture picture)) return picture;
            picture = null;
            try
            {
                byte[] bytes = file.New ?? StoredBytes(doc, comment.Id, file.Id);
                if (bytes != null) picture = new CommentPicture { Source = new Eto.Drawing.Bitmap(bytes) };
            }
            catch (Exception)
            {
                // Not a picture this system can read.
            }
            if (pictures.Count > 80) ForgetPictures();
            return pictures[file.Id] = picture;
        }

        void ForgetPictures()
        {
            foreach (CommentPicture old in pictures.Values)
            {
                if (old == null) continue;
                foreach (DisplayBitmap sized in old.Sized.Values) sized.Dispose();
                old.Source?.Dispose();
            }
            pictures.Clear();
        }

        // The picture at a size on screen, as Rhino draws it.
        static DisplayBitmap Sized(CommentPicture picture, int width, int height)
        {
            long key = ((long)width << 32) | (uint)height;
            if (picture.Sized.TryGetValue(key, out DisplayBitmap made)) return made;
            if (picture.Sized.Count >= 6)
            {
                foreach (DisplayBitmap old in picture.Sized.Values) old.Dispose();
                picture.Sized.Clear();
            }
            using (var scaled = new Eto.Drawing.Bitmap(picture.Source, width, height, Eto.Drawing.ImageInterpolation.High))
            using (System.Drawing.Bitmap bitmap = ToSystemBitmap(scaled))
                return picture.Sized[key] = new DisplayBitmap(bitmap);
        }

        static System.Drawing.Bitmap ToSystemBitmap(Eto.Drawing.Bitmap picture)
        {
#if MAC
            return Media.Canvas.ToSystem(picture);
#else
            // As a PNG, which says for itself how its pixels are kept. The stream is left
            // open: the bitmap may read from it for as long as it lives.
            return new System.Drawing.Bitmap(new MemoryStream(picture.ToByteArray(Eto.Drawing.ImageFormat.Png)));
#endif
        }

        /// <summary>
        /// A picture as it is kept on a comment: no larger than it need be, as a PNG, or as a
        /// JPEG where that is the smaller file.
        /// </summary>
        internal static bool PrepareImage(Eto.Drawing.Image image, out byte[] bytes, out int width, out int height)
        {
            bytes = null;
            width = height = 0;
            if (image == null || image.Width < 1 || image.Height < 1) return false;
            double fit = Math.Min(1, (double)ImageStoredSide / Math.Max(image.Width, image.Height));
            width = Math.Max(1, (int)Math.Round(image.Width * fit));
            height = Math.Max(1, (int)Math.Round(image.Height * fit));
            using (var kept = new Eto.Drawing.Bitmap(image, width, height, Eto.Drawing.ImageInterpolation.High))
            {
                bytes = kept.ToByteArray(Eto.Drawing.ImageFormat.Png);
                if (bytes.Length > ImageStoredBytes)
                {
                    byte[] smaller = kept.ToByteArray(Eto.Drawing.ImageFormat.Jpeg);
                    if (smaller != null && smaller.Length > 0 && smaller.Length < bytes.Length) bytes = smaller;
                }
            }
            return bytes != null && bytes.Length > 0;
        }

        static bool IsPng(byte[] bytes) => bytes.Length > 4 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4e && bytes[3] == 0x47;
    }
}
