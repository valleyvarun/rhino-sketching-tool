using System;
using System.IO;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace RhinoSketchingTool
{
    /// <summary>
    /// A picture of the model as a saved view sees it, for the agent: a saved view ticked
    /// in Layers goes with a prompt as its camera and such a picture (see DrawingContext).
    ///
    /// The picture is made in a viewport of the document without the user seeing it: the
    /// viewport's camera is put at the saved view's, Rhino draws it to a bitmap, and the
    /// camera is put back before the screen is drawn again. The viewport's construction
    /// plane and its list of earlier views are left as they were. What shows is what that
    /// viewport would show from there, in its display mode, sketches and comments
    /// included, without the grid and axes and without Crayon's own tools (the toolbar,
    /// the drawing plane's grid, the 3D cursor).
    /// </summary>
    public sealed partial class SketchController
    {
        const int ViewPictureSide = 1280;                    // pixels along the longer side
        const long ViewPictureBytes = 4L * 1024 * 1024;      // a larger PNG is kept as a JPEG: an attached image may be 5 MB

        /// <summary>True while a saved view's picture is being drawn: Crayon's own tools stay out of it.</summary>
        internal static bool PicturingView { get; private set; }

        /// <summary>
        /// Writes the picture of a saved view into the folder, under the given name with
        /// ".png" or ".jpg" after it. Returns the file, or null if no picture could be made.
        /// </summary>
        internal static string PictureView(RhinoDoc doc, string key, string folder, string name)
        {
            int index = NamedViewIndex(doc, key);
            if (index < 0) return null;
            ViewportInfo saved = doc.NamedViews[index].Viewport;
            if (saved == null || !saved.IsValidCamera || !saved.IsValidFrustum) return null;

            // A viewport of the model to draw it in: the active one, unless that is a layout.
            RhinoView view = doc.Views.ActiveView;
            if (view == null || view is RhinoPageView)
            {
                view = null;
                foreach (RhinoView candidate in doc.Views.GetStandardRhinoViews()) { view = candidate; break; }
            }
            if (view == null) return null;
            RhinoViewport viewport = view.MainViewport;

            // The saved view's own shape, so that the picture shows what the view frames.
            double aspect = saved.FrustumAspect;
            if (double.IsNaN(aspect) || double.IsInfinity(aspect) || aspect <= 0) aspect = 16.0 / 9;
            aspect = Math.Max(0.25, Math.Min(4, aspect));
            var size = aspect >= 1
                ? new System.Drawing.Size(ViewPictureSide, Math.Max(1, (int)Math.Round(ViewPictureSide / aspect)))
                : new System.Drawing.Size(Math.Max(1, (int)Math.Round(ViewPictureSide * aspect)), ViewPictureSide);

            System.Drawing.Bitmap picture = null;
            Point3d location = viewport.CameraLocation, target = viewport.CameraTarget;
            Vector3d direction = viewport.CameraDirection;
            bool parallel = viewport.IsParallelProjection;
            string userView = ViewKeyFor(doc, viewport); // the saved view the viewport is in, if it is in one
            using (var before = new ViewportInfo(viewport))
            {
                viewport.PushViewProjection(); // popped below: the list of earlier views ends as it began
                PicturingView = true;
                try
                {
                    if (viewport.SetViewProjection(saved, true)) picture = view.CaptureToBitmap(size, false, false, false);
                }
                finally
                {
                    PicturingView = false;
                    bool back = viewport.PopViewProjection();
                    // Should that not have put the camera back exactly, it is put back by hand.
                    double span = Math.Max(1, location.DistanceTo(target));
                    if (!back || viewport.IsParallelProjection != parallel || viewport.CameraLocation.DistanceTo(location) > span * 1e-9 ||
                        viewport.CameraTarget.DistanceTo(target) > span * 1e-9 ||
                        (viewport.CameraDirection - direction).Length > Math.Max(1e-12, direction.Length * 1e-9))
                    {
                        viewport.SetViewProjection(before, false);
                        viewport.SetCameraTarget(target, false);
                    }
                    // Drawing the picture may have noted the viewport as being in the pictured view: it is in the user's again.
                    if (userView != null) BindView(doc, viewport, userView);
                }
            }
            if (picture == null) return null;

            using (picture)
            {
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, name + ".png");
                picture.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                if (new FileInfo(path).Length <= ViewPictureBytes) return path;
                // A busy rendered view: as a JPEG it is a fraction of the size.
                string smaller = Path.Combine(folder, name + ".jpg");
                picture.Save(smaller, System.Drawing.Imaging.ImageFormat.Jpeg);
                File.Delete(path);
                return smaller;
            }
        }
    }
}
