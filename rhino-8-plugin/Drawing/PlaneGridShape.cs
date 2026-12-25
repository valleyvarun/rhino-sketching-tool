using System;
using Rhino.Geometry;

namespace RhinoSketchingTool
{
    /// <summary>
    /// The shape of the little grid that marks a picked drawing plane (see PlaneGrid.cs):
    /// a square of cells drawn as one polyline, and the way back from such a polyline to
    /// the plane it lies in.
    ///
    /// One polyline, so that the grid is a single object in Rhino. It runs to and fro
    /// along the rows, then up and down the columns, and ends where it began. Its points
    /// are in a fixed order, which is what lets the plane be read back from them after
    /// the grid has been moved, turned, scaled or mirrored: the middle of the grid is the
    /// plane's origin, and its first row and first column give the plane's axes.
    ///
    /// Only arithmetic on points here, nothing that needs Rhino running: tests/Geometry
    /// checks it on its own.
    /// </summary>
    internal static class PlaneGridShape
    {
        /// <summary>Cells along each side. Even, so that a line runs through the middle each way.</summary>
        public const int Cells = 8;

        public const int PointCount = 4 * Cells + 3;

        const int RowEnd = 1;                // the far end of the first row, from point 0
        const int ColumnEnd = 2 * Cells;     // the start of the last row: the far end of the first column
        const int Opposite = 2 * Cells + 1;  // the corner across the grid from point 0

        /// <summary>A grid centred on the plane's origin, reaching half to each side of it.</summary>
        public static Point3d[] Make(Plane plane, double half)
        {
            var points = new Point3d[PointCount];
            double step = 2 * half / Cells;
            int count = 0;

            // The rows, bottom to top, each drawn the other way from the one before.
            for (int row = 0; row <= Cells; row++)
            {
                double y = -half + row * step;
                double from = row % 2 == 0 ? -half : half;
                points[count++] = plane.PointAt(from, y);
                points[count++] = plane.PointAt(-from, y);
            }

            // Now at the top right corner. The columns, right to left: the first one runs
            // down from there, and the last one ends at the corner the rows began at.
            for (int column = 0; column <= Cells; column++)
            {
                double x = half - column * step;
                double from = column % 2 == 0 ? half : -half;
                if (column > 0) points[count++] = plane.PointAt(x, from);
                points[count++] = plane.PointAt(x, -from);
            }
            return points;
        }

        /// <summary>
        /// The plane a grid lies in, however it has been moved, turned or scaled since it
        /// was made. False when the points are not a grid's any more: a different number
        /// of them, or the grid squashed into a line or a point.
        /// </summary>
        public static bool TryGetPlane(Point3d[] points, out Plane plane)
        {
            plane = Plane.WorldXY;
            if (points == null || points.Length != PointCount) return false;
            double farthest = 0; // the largest coordinate: what the sides are measured against
            foreach (Point3d point in points)
            {
                if (!Finite(point.X) || !Finite(point.Y) || !Finite(point.Z)) return false;
                farthest = Math.Max(farthest, Math.Max(Math.Abs(point.X), Math.Max(Math.Abs(point.Y), Math.Abs(point.Z))));
            }

            Point3d corner = points[0];
            Vector3d x = points[RowEnd] - corner, y = points[ColumnEnd] - corner;
            double width = x.Length, height = y.Length;
            // A side that is nothing but rounding error has no direction to give: the grid
            // has been scaled down to a point, or flat along one side.
            double longer = Math.Max(width, height), shorter = Math.Min(width, height);
            if (!(longer > 1e-12 * farthest) || !(shorter > 1e-6 * longer)) return false;
            x /= width;
            y /= height;

            Vector3d normal = Vector3d.CrossProduct(x, y);
            double sine = normal.Length; // of the angle between the two sides
            if (!(sine > 1e-6)) return false;
            normal /= sine;

            plane.Origin = corner + (points[Opposite] - corner) * 0.5;
            plane.XAxis = x;
            plane.YAxis = Vector3d.CrossProduct(normal, x); // square to x, whatever a shear has done to the columns
            plane.ZAxis = normal;
            return true;
        }

        // (Written out in full: tests/Geometry builds this file with the old C# 5 compiler.)
        static bool Finite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
