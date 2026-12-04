using System;
using System.Collections.Generic;
using Rhino;
using Rhino.ApplicationSettings;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Color = System.Drawing.Color;
using ScreenPoint = System.Drawing.Point;
#if MAC // no WPF on a Mac: the same names, made with Eto (Mac/MacDrawing.cs)
using Wpf = RhinoSketchingTool.MacDrawing;
#else
using Wpf = System.Windows;
#endif

namespace RhinoSketchingTool
{
    /// <summary>
    /// The little grid on a picked drawing plane.
    ///
    /// Picking a face with the pen's Plane method moves the viewport's construction plane
    /// onto it (see BorrowPlane). The grid is what shows where that plane now is, and what
    /// it is moved by: a square of cells centred on the picked point, there for as long as
    /// the plane is picked and Crayon is on, whatever the tool.
    ///
    /// It is a real curve in the document, kept the way strokes are (see ShowOrHideStrokes).
    /// With the Select tool it is an ordinary object, which Rhino picks up by itself when
    /// it is clicked, so the gumball comes up on it as on anything else, and it can be
    /// moved, turned and scaled with that, by dragging, with Move or Rotate, with the nudge
    /// keys. With any other tool it is a hidden object, which nothing can select or snap
    /// to, and SketchConduit paints it. The dot in its middle, there with Select only,
    /// marks where to click: it sits where two of the grid's lines cross, and is no larger
    /// than Rhino's pick box, so a click anywhere on it is a click on the grid.
    ///
    /// Whenever Rhino is idle the plane is read back from wherever the grid has got to
    /// (PlaneGridShape), and the construction plane put there. Undo therefore takes a move
    /// of the plane back like any other change. Deleting the grid gives the plane back, as
    /// the chip in the option row does.
    ///
    /// What keeps it from being more than a marker:
    ///   - it is added, removed, hidden and shown without a step for Undo, and without
    ///     making an untouched file ask to be saved;
    ///   - it is taken out for the length of a save, so that it is never in a file;
    ///   - a grid that belongs to no plane (a copy, one left in a file by a crash) is
    ///     removed, except one that Undo has just brought back: that one says where the
    ///     plane is again.
    /// </summary>
    public sealed partial class SketchController
    {
        /// <summary>On a grid's curve. Its value is the id of the viewport whose plane it shows.</summary>
        internal const string PlaneGridKey = "Crayon.DrawingPlane";
        const string PlaneGridName = "Crayon drawing plane";

        const double GridPixels = 150;    // the width of a new grid on screen, where its face was picked (at 100 % display scaling)
        const double GridDotRadius = 3.5; // the dot in its middle, to the edge of its white rim, in pixels (at 100 %)
        const double GridDotLeast = 2;    // ... the smallest it is made, however small Rhino's pick box
        const double GridDotBox = 12;     // the picture the dot is drawn in, in pixels (at 100 %)
        const int GridFailureLimit = 3;   // after this many failures the grids are left alone
        static readonly Color GridColor = Color.FromArgb(52, 120, 226);

        readonly Dictionary<string, DisplayBitmap> gridHandles = new Dictionary<string, DisplayBitmap>();
        readonly HashSet<Guid> planeGridsBack = new HashSet<Guid>(); // grids Undo or Redo has put back in a document
        bool planeGridStrays = true; // time to look for grids that belong to no plane
        bool addingPlaneGrid;
        int planeGridFailures;
        Guid overPlaneGrid;          // the grid whose middle the pointer is on

        // A picked plane has its grid whatever the tool. Only with Crayon off is there none.
        bool PlaneGridsWanted => active;

        // Only the Select tool picks things up. With any other the grids are hidden from Rhino.
        bool PlaneGridsShown => active && tool == SketchTool.Select;

        // Called once, when painting starts.
        void StartPlaneGrids()
        {
            RhinoDoc.AddRhinoObject += (s, e) => NotePlaneGrid(e.TheObject, false);
            RhinoDoc.UndeleteRhinoObject += (s, e) => NotePlaneGrid(e.TheObject, true);
            RhinoDoc.EndOpenDocument += (s, e) => planeGridStrays = true;
        }

        // An object has appeared in a document. If it is a grid that is not one of the
        // planes' own, it is looked at the next time Rhino is idle.
        void NotePlaneGrid(RhinoObject obj, bool undeleted)
        {
            if (addingPlaneGrid || obj == null || obj.ObjectType != ObjectType.Curve) return;
            if (obj.Attributes.GetUserString(PlaneGridKey) == null) return;
            if (obj.Document != null && IsPlaneGrid(obj.Document, obj.Id)) return; // Undo of a move: the same grid, where it was before
            planeGridStrays = true;
            if (undeleted) planeGridsBack.Add(obj.Id);
        }

        bool IsPlaneGrid(RhinoDoc doc, Guid id)
        {
            foreach (BorrowedPlane loan in borrowed.Values)
                if (loan.Grid == id && loan.Doc == doc.RuntimeSerialNumber) return true;
            return false;
        }

        /// <summary>
        /// Puts the grids right: one on every picked plane while Crayon is on, an ordinary
        /// object with the Select tool and a hidden one with any other; and each plane where
        /// its grid has been moved to. Called whenever Rhino is idle, and when the tool, the
        /// method or a plane changes. Never while a command is running: the document is
        /// that command's to change (and a save is one).
        /// </summary>
        void SyncPlaneGrids()
        {
            if (planeGridFailures >= GridFailureLimit) return;
            if (borrowed.Count == 0 && !planeGridStrays)
            {
                overPlaneGrid = Guid.Empty;
                return;
            }
            try
            {
                if (Rhino.Commands.Command.InCommand()) return;
                if (planeGridStrays) SweepPlaneGrids();
                UpdatePlaneGrids();
            }
            catch (Exception ex)
            {
                // Not again and again, every time Rhino is idle.
                if (++planeGridFailures >= GridFailureLimit)
                    RhinoApp.WriteLine("Crayon: the drawing plane's grid has been turned off (" + ex.Message + ").");
            }
        }

        void UpdatePlaneGrids()
        {
            bool wanted = PlaneGridsWanted, shown = PlaneGridsShown, changed = false;
            var documents = new List<RhinoDoc>();

            foreach (var entry in new List<KeyValuePair<Guid, BorrowedPlane>>(borrowed))
            {
                BorrowedPlane loan = entry.Value;
                RhinoDoc doc = RhinoDoc.FromRuntimeSerialNumber(loan.Doc);
                if (doc != null && !documents.Contains(doc)) documents.Add(doc);
                RhinoViewport viewport = doc != null ? ViewportById(doc, entry.Key) : null;
                if (viewport == null)
                {
                    // Its view is not there (for now, or any more): no plane to show.
                    changed |= RemovePlaneGrid(loan);
                    continue;
                }

                RhinoObject grid = null;
                if (loan.Grid != Guid.Empty)
                {
                    grid = doc.Objects.FindId(loan.Grid);
                    if (grid == null)
                    {
                        // The user has deleted the grid: the plane is given back.
                        loan.Grid = Guid.Empty;
                        ReturnPlane(viewport);
                        changed = true;
                        continue;
                    }
                    if (grid.RuntimeSerialNumber != loan.GridSerial && !FollowPlaneGrid(viewport, loan, grid, ref changed))
                    {
                        // Its points have been edited, or it has been squashed flat: not a
                        // grid any more. A new one is made below, where the plane is.
                        RemovePlaneGrid(loan);
                        grid = null;
                        changed = true;
                    }
                }

                // If the construction plane is no longer where the tool put it, the user has
                // set it themselves since, and theirs stands (see ReturnPlane): strokes go
                // on that plane, and a grid must not say they go on the picked one.
                if (!wanted || loan.Parked || !Same(viewport.ConstructionPlane(), loan.Moved))
                {
                    changed |= RemovePlaneGrid(loan);
                    continue;
                }

                if (grid == null)
                {
                    if (loan.NoGrid) continue;
                    grid = AddPlaneGrid(doc, viewport, loan, shown);
                    changed = true;
                    if (grid == null) continue;
                }
                else
                {
                    KeepPlaneGridInSight(doc, loan, ref grid);
                }
                if (grid.IsHidden == shown) changed |= ShowPlaneGrid(doc, loan, ref grid, shown);
            }

            if (!changed) return;
            foreach (RhinoDoc doc in documents) doc.Views.Redraw();
            Changed?.Invoke(this, EventArgs.Empty); // the option row: "On a face", or "Pick a face" again
        }

        // The grid is not as it was last seen: moved, turned or scaled like any other
        // object, or put back where it was by Undo. The drawing plane goes with it. False
        // if what is there is not a grid any more.
        bool FollowPlaneGrid(RhinoViewport viewport, BorrowedPlane loan, RhinoObject grid, ref bool changed)
        {
            Point3d[] points = GridPoints(grid);
            if (!PlaneGridShape.TryGetPlane(points, out Plane plane)) return false;
            loan.Shape = points;
            loan.GridSerial = grid.RuntimeSerialNumber;
            if (Same(plane, loan.Moved)) return true; // made larger or smaller, or only its layer or colour changed
            // Unless the user has set the construction plane themselves since: theirs stands, and the caller takes the grid away.
            if (loan.Parked || !Same(viewport.ConstructionPlane(), loan.Moved)) return true;
            MovePlane(viewport, plane);
            loan.Moved = plane;
            changed = true;
            return true;
        }

        static Point3d[] GridPoints(RhinoObject grid) =>
            grid.Geometry is Curve curve && curve.TryGetPolyline(out Polyline polyline) ? polyline.ToArray() : null;

        RhinoObject AddPlaneGrid(RhinoDoc doc, RhinoViewport viewport, BorrowedPlane loan, bool shown)
        {
            // The shape it had when it was last in the document, if it still lies in the plane.
            if (!PlaneGridShape.TryGetPlane(loan.Shape, out Plane lies) || !Same(lies, loan.Moved))
                loan.Shape = PlaneGridShape.Make(loan.Moved, GridHalf(viewport, loan.Moved.Origin));

            var attributes = new ObjectAttributes
            {
                LayerIndex = doc.Layers.CurrentLayerIndex, // never hidden or locked
                ColorSource = ObjectColorSource.ColorFromObject,
                ObjectColor = GridColor,
                PlotWeightSource = ObjectPlotWeightSource.PlotWeightFromObject,
                PlotWeight = -1, // on screen only: it is not printed
                Name = PlaneGridName,
                Mode = shown ? ObjectMode.Normal : ObjectMode.Hidden,
            };
            attributes.SetUserString(PlaneGridKey, viewport.Id.ToString());

            Guid id = Guid.Empty;
            addingPlaneGrid = true;
            try
            {
                Quietly(doc, () => id = doc.Objects.AddCurve(new PolylineCurve(loan.Shape), attributes));
            }
            finally
            {
                addingPlaneGrid = false;
            }
            RhinoObject grid = id != Guid.Empty ? doc.Objects.FindId(id) : null;
            if (grid == null)
            {
                loan.NoGrid = true; // not tried again every time Rhino is idle
                return null;
            }
            loan.Grid = id;
            loan.GridSerial = grid.RuntimeSerialNumber;
            if (loan.Reselect && shown) grid.Select(true);
            loan.Reselect = false;
            return grid;
        }

        // Half the width of a new grid, in model units: GridPixels across on screen, at the picked point.
        static double GridHalf(RhinoViewport viewport, Point3d at)
        {
            RhinoView view = viewport.ParentView;
            double pixels = GridPixels / 2 * (view != null ? Toolbar.Scale(view) : 1);
            if (viewport.GetWorldToScreenScale(at, out double pixelsPerUnit) && pixelsPerUnit > 0) return pixels / pixelsPerUnit;
            return 1;
        }

        // A grid whose layer has since been turned off or locked could not be seen, or
        // picked up. It moves to the current layer, which is never either.
        void KeepPlaneGridInSight(RhinoDoc doc, BorrowedPlane loan, ref RhinoObject grid)
        {
            int index = grid.Attributes.LayerIndex, current = doc.Layers.CurrentLayerIndex;
            if (index == current) return;
            Layer layer = index >= 0 && index < doc.Layers.Count ? doc.Layers[index] : null;
            if (layer != null && !layer.IsDeleted && layer.IsVisible && !layer.IsLocked) return;

            ObjectAttributes attributes = grid.Attributes.Duplicate();
            attributes.LayerIndex = current;
            RhinoObject hidden = grid;
            Quietly(doc, () => doc.Objects.ModifyAttributes(hidden, attributes, true));
            grid = doc.Objects.FindId(loan.Grid) ?? grid;
            loan.GridSerial = grid.RuntimeSerialNumber; // its points were read a moment ago
            doc.Views.Redraw();
        }

        // An ordinary object for the Select tool, a hidden one for every other tool (as
        // strokes are), also after Undo, or Rhino's Show, has made it the other. True if it
        // is now as it should be. A grid that is let go of this way is let go of first.
        bool ShowPlaneGrid(RhinoDoc doc, BorrowedPlane loan, ref RhinoObject grid, bool shown)
        {
            RhinoObject target = grid;
            Quietly(doc, () =>
            {
                if (!shown && target.IsSelected(false) != 0) target.Select(false);
                if (shown) doc.Objects.Show(target.Id, true);
                else doc.Objects.Hide(target.Id, true);
            });
            grid = doc.Objects.FindId(loan.Grid) ?? grid;
            loan.GridSerial = grid.RuntimeSerialNumber; // its points have not moved
            return grid.IsHidden != shown;
        }

        // Takes a plane's grid out of its document. True if there was one to take out.
        // Never throws: giving a plane back must not fail over its marker.
        bool RemovePlaneGrid(BorrowedPlane loan)
        {
            if (loan.Grid == Guid.Empty) return false;
            Guid id = loan.Grid;
            loan.Grid = Guid.Empty;
            loan.GridSerial = 0;
            if (overPlaneGrid == id) overPlaneGrid = Guid.Empty;
            try
            {
                RhinoDoc doc = RhinoDoc.FromRuntimeSerialNumber(loan.Doc);
                RhinoObject grid = doc?.Objects.FindId(id);
                if (grid == null) return false;
                Quietly(doc, () => doc.Objects.Delete(grid, true, true)); // whatever its layer, or the user, has done to it
                return true;
            }
            catch (Exception)
            {
                planeGridStrays = true; // it is found, and removed, the next time Rhino is idle
                return false;
            }
        }

        // The grids of a document about to be saved: they are not for the file. They come
        // back, selected if they were, once the save is over and Rhino is idle again.
        void ParkPlaneGrids(RhinoDoc doc)
        {
            foreach (BorrowedPlane loan in borrowed.Values)
            {
                if (loan.Grid == Guid.Empty || loan.Doc != doc.RuntimeSerialNumber) continue;
                try
                {
                    RhinoObject grid = doc.Objects.FindId(loan.Grid);
                    loan.Reselect = grid != null && grid.IsSelected(false) != 0;
                }
                catch (Exception)
                {
                    loan.Reselect = false;
                }
                RemovePlaneGrid(loan);
            }
        }

        // Grids that are no plane's: a copy the user made of one, the earlier state of one
        // that Undo has put back, or one left in a file by a session that did not end well.
        void SweepPlaneGrids()
        {
            planeGridStrays = false;
            foreach (RhinoDoc doc in RhinoDoc.OpenDocuments())
            {
                RhinoObject[] found = doc.Objects.FindByUserString(PlaneGridKey, "*", false, false, true, AnyCurve);
                if (found == null) continue;
                bool removed = false;
                foreach (RhinoObject obj in found)
                {
                    if (IsPlaneGrid(doc, obj.Id)) continue;
                    if (planeGridsBack.Contains(obj.Id) && AdoptPlaneGrid(doc, obj)) continue;
                    RhinoObject stray = obj;
                    Quietly(doc, () => doc.Objects.Delete(stray, true, true));
                    removed = true;
                }
                if (removed) doc.Views.Redraw();
            }
            planeGridsBack.Clear();
        }

        // Undo (or Redo) has put back a grid that was since deleted, or replaced by a newer
        // one. Rhino has brought the object back, so the plane comes back with it: this is
        // the grid of its viewport's plane from now on. False if there is no place for it.
        bool AdoptPlaneGrid(RhinoDoc doc, RhinoObject grid)
        {
            if (!Guid.TryParse(grid.Attributes.GetUserString(PlaneGridKey), out Guid viewportId)) return false;
            RhinoViewport viewport = ViewportById(doc, viewportId);
            Point3d[] points = GridPoints(grid);
            if (viewport == null || !PlaneGridShape.TryGetPlane(points, out Plane plane)) return false;

            if (borrowed.TryGetValue(viewportId, out BorrowedPlane loan))
            {
                // A plane is picked there: it goes where this grid is (UpdatePlaneGrids
                // sees to that next), and the grid made since goes.
                if (loan.Doc != doc.RuntimeSerialNumber || loan.Parked) return false;
                RemovePlaneGrid(loan);
                loan.Grid = grid.Id;
                loan.GridSerial = 0;
                loan.NoGrid = false;
                return true;
            }

            // The plane had been given back (the grid was deleted): it is picked again.
            if (!PlaneGridsWanted) return false;
            borrowed[viewportId] = new BorrowedPlane
            {
                Before = viewport.GetConstructionPlane(),
                Doc = doc.RuntimeSerialNumber,
                Moved = plane,
                Shape = points,
                Grid = grid.Id,
                GridSerial = grid.RuntimeSerialNumber,
            };
            MovePlane(viewport, plane);
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }

        // Not something the user did: it must not become a step for Undo, nor make an
        // untouched file ask to be saved.
        static void Quietly(RhinoDoc doc, Action change)
        {
            bool modified = doc.Modified, recording = doc.UndoRecordingEnabled;
            doc.UndoRecordingEnabled = false;
            try
            {
                change();
            }
            finally
            {
                doc.UndoRecordingEnabled = recording;
                doc.Modified = modified;
            }
        }

        static RhinoViewport ViewportById(RhinoDoc doc, Guid id)
        {
            foreach (RhinoView view in doc.Views)
                if (view.ActiveViewportID == id) return view.ActiveViewport;
            return null;
        }

        // ------------------------------------------------------------- the dot

        // The loan's grid, if it is in this document and can be picked: an ordinary object
        // (the Select tool is on), and not one the user has locked.
        static bool PlaneGridInReach(RhinoDoc doc, BorrowedPlane loan, out RhinoObject grid)
        {
            grid = loan.Grid != Guid.Empty && loan.Doc == doc.RuntimeSerialNumber ? doc.Objects.FindId(loan.Grid) : null;
            return grid != null && grid.IsSelectable(true, false, false, false);
        }

        // The radius of the dot, in the view's pixels: no larger than Rhino's pick box. The
        // dot sits where the grid's middle row and column cross (it has an even number of
        // cells), so a click anywhere on it is within the pick box of both, and it is Rhino
        // that picks the grid up, as it would anything else. That is what brings the gumball.
        static double GridDot(RhinoView view)
        {
            double scale = Toolbar.Scale(view);
            return Math.Min(GridDotRadius * scale, Math.Max(ModelAidSettings.MousePickboxRadius, GridDotLeast * scale));
        }

        // The grid whose dot is under a point of the view.
        Guid PlaneGridAt(RhinoView view, ScreenPoint point)
        {
            RhinoDoc doc = view?.Document;
            if (doc == null || borrowed.Count == 0) return Guid.Empty;
            var pointer = new Point2d(point.X, point.Y);
            double nearest = GridDot(view);
            Guid found = Guid.Empty;
            foreach (BorrowedPlane loan in borrowed.Values)
            {
                if (!PlaneGridInReach(doc, loan, out RhinoObject grid) || grid.IsSelected(false) != 0) continue;
                Point2d? middle = ToScreen(view.ActiveViewport, loan.Moved.Origin);
                if (!middle.HasValue) continue;
                double distance = middle.Value.DistanceTo(pointer);
                if (distance > nearest) continue;
                nearest = distance;
                found = loan.Grid;
            }
            return found;
        }

        // The pointer has moved over a view with no button down: with the Select tool, the
        // dot in the middle of a grid grows a little under it, to say it can be clicked.
        void HoverPlaneGrid(RhinoView view, ScreenPoint point)
        {
            Guid over = borrowed.Count > 0 && PlaneGridsShown ? PlaneGridAt(view, point) : Guid.Empty;
            if (over == overPlaneGrid) return;
            overPlaneGrid = over;
            view.Redraw();
        }

        // ------------------------------------------------------------- painting

        // The loan's grid, if it is in this document as a hidden object (any tool but
        // Select) on a layer that is on: Rhino does not draw it then, so Crayon does.
        static RhinoObject HiddenPlaneGrid(RhinoDoc doc, BorrowedPlane loan)
        {
            if (loan.Grid == Guid.Empty || loan.Doc != doc.RuntimeSerialNumber) return null;
            RhinoObject grid = doc.Objects.FindId(loan.Grid);
            if (grid == null || !grid.IsHidden) return null;
            int index = grid.Attributes.LayerIndex;
            Layer layer = index >= 0 && index < doc.Layers.Count ? doc.Layers[index] : null;
            return layer == null || layer.IsVisible ? grid : null;
        }

        /// <summary>
        /// The grids that are hidden objects for now, drawn as Rhino draws them when they
        /// are not: thin lines in their colour, among the objects, so that what is in
        /// front of one hides it.
        /// </summary>
        internal void PaintPlaneGrids(DrawEventArgs e)
        {
            if (borrowed.Count == 0 || planeGridFailures >= GridFailureLimit) return;
            try
            {
                RhinoDoc doc = e.RhinoDoc;
                if (doc == null || e.Viewport.ViewportType == ViewportType.PageViewMainViewport) return;
                foreach (BorrowedPlane loan in borrowed.Values)
                {
                    RhinoObject grid = HiddenPlaneGrid(doc, loan);
                    Point3d[] points = grid != null ? GridPoints(grid) : null;
                    if (points != null) e.Display.DrawPolyline(points, GridColor, 1);
                }
            }
            catch (Exception ex)
            {
                planeGridFailures = GridFailureLimit; // a conduit that throws does so on every frame
                RhinoApp.WriteLine("Crayon: the drawing plane's grid has been turned off (" + ex.Message + ").");
            }
        }

        /// <summary>Rhino sizes the view volume to the objects it draws, which a hidden grid is not.</summary>
        internal void IncludePlaneGrids(CalculateBoundingBoxEventArgs e)
        {
            if (borrowed.Count == 0 || planeGridFailures >= GridFailureLimit) return;
            RhinoDoc doc = e.RhinoDoc;
            if (doc == null) return;
            foreach (BorrowedPlane loan in borrowed.Values)
            {
                RhinoObject grid = HiddenPlaneGrid(doc, loan);
                if (grid != null) e.IncludeBoundingBox(grid.Geometry.GetBoundingBox(false));
            }
        }

        /// <summary>
        /// The dot in the middle of each grid, over everything, with the Select tool: where
        /// to click to pick the grid up. Not on a grid that is selected: Rhino's gumball is
        /// there then.
        /// </summary>
        internal void PaintPlaneGridHandles(DrawEventArgs e)
        {
            if (borrowed.Count == 0 || !PlaneGridsShown || planeGridFailures >= GridFailureLimit) return;
            try
            {
                RhinoDoc doc = e.RhinoDoc;
                RhinoView view = e.Viewport.ParentView;
                if (doc == null || view == null || e.Viewport.ViewportType == ViewportType.PageViewMainViewport) return;
                double scale = Toolbar.Scale(view), radius = GridDot(view);
                foreach (BorrowedPlane loan in borrowed.Values)
                {
                    if (!PlaneGridInReach(doc, loan, out RhinoObject grid) || grid.IsSelected(false) != 0) continue;
                    Point2d? middle = ToScreen(e.Viewport, loan.Moved.Origin);
                    if (!middle.HasValue) continue;
                    double half = GridDotBox * scale / 2;
                    e.Display.DrawBitmap(GridHandle(overPlaneGrid == loan.Grid, scale, radius), (int)Math.Round(middle.Value.X - half), (int)Math.Round(middle.Value.Y - half));
                }
            }
            catch (Exception ex)
            {
                planeGridFailures = GridFailureLimit; // a conduit that throws does so on every frame
                RhinoApp.WriteLine("Crayon: the drawing plane's grid has been turned off (" + ex.Message + ").");
            }
        }

        // A dot in the grid's colour with a white rim, so that it shows on any background;
        // a little larger while the pointer is on it. Radius in the view's pixels.
        DisplayBitmap GridHandle(bool pointedAt, double scale, double radius)
        {
            string key = pointedAt + "|" + scale + "|" + Math.Round(radius, 2);
            if (gridHandles.TryGetValue(key, out DisplayBitmap made)) return made;
            double rim = radius / scale + (pointedAt ? 1 : 0), dot = Math.Max(rim - 1.25, 1);
            System.Drawing.Bitmap bitmap = Picture.Render(GridDotBox, GridDotBox, scale, context =>
            {
                var middle = new Wpf.Point(GridDotBox / 2, GridDotBox / 2);
                context.DrawEllipse(Picture.Fill(Picture.Rgb(16, 20, 28), 0.2), null, middle, rim + 1, rim + 1);
                context.DrawEllipse(Picture.Fill(Picture.Rgb(255, 255, 255)), null, middle, rim, rim);
                context.DrawEllipse(Picture.Fill(Picture.Rgb(GridColor.R, GridColor.G, GridColor.B)), null, middle, dot, dot);
            });
            using (bitmap) return gridHandles[key] = new DisplayBitmap(bitmap);
        }
    }
}
