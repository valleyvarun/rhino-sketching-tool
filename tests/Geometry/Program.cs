using System;
using System.Collections.Generic;
using Rhino.Geometry;
using RhinoSketchingTool;

static class Program
{
    static int checks;
    static void Check(bool pass, string description)
    {
        if (!pass) throw new Exception(description);
        checks++;
        Console.WriteLine("PASS " + description);
    }

    static int Main()
    {
        try
        {
            var line = new Point2d[41];
            for (int i = 0; i < line.Length; i++) line[i] = new Point2d(i * 4, i * 2 + Math.Sin(i) * 1.2);
            var snapped = ShapeRecognition.Recognize(line);
            Check(snapped != null && snapped.Length == line.Length, "Noisy line is recognized");
            Check(snapped[0] == line[0] && snapped[snapped.Length - 1] == line[line.Length - 1], "Line endpoints are preserved");
            var direction = snapped[snapped.Length - 1] - snapped[0];
            foreach (var point in snapped)
                if (Math.Abs(direction.X * (point.Y - snapped[0].Y) - direction.Y * (point.X - snapped[0].X)) > 1e-6)
                    throw new Exception("Snapped line is not straight");
            Check(true, "Line output is collinear");

            foreach (int winding in new[] { -1, 1 })
            {
                var ellipse = new Point2d[101];
                for (int i = 0; i < ellipse.Length; i++)
                {
                    double angle = winding * i * Math.PI * 2 / 100;
                    double noise = 1 + Math.Sin(i * 2.7) * .025;
                    ellipse[i] = new Point2d(170 + 95 * Math.Cos(angle) * noise, 120 + 52 * Math.Sin(angle) * noise);
                }
                snapped = ShapeRecognition.Recognize(ellipse);
                Check(snapped != null && snapped.Length == 65, "Noisy ellipse is recognized in winding " + winding);
                Check(ShapeRecognition.Distance(snapped[0], snapped[64]) < 1e-6, "Ellipse closes in winding " + winding);
                double area = 0;
                for (int i = 1; i < snapped.Length; i++) area += snapped[i - 1].X * snapped[i].Y - snapped[i].X * snapped[i - 1].Y;
                Check(Math.Sign(area) == winding, "Ellipse winding is preserved " + winding);
            }

            var rectangle = new List<Point2d>();
            var corners = new[] { new Point2d(10, 20), new Point2d(150, 20), new Point2d(150, 110), new Point2d(10, 110), new Point2d(10, 20) };
            for (int edge = 0; edge < 4; edge++)
                for (int j = 0; j < 20; j++) rectangle.Add(corners[edge] + (corners[edge + 1] - corners[edge]) * (j / 20.0));
            rectangle.Add(corners[0]);
            snapped = ShapeRecognition.Recognize(rectangle.ToArray());
            Check(snapped != null && snapped.Length == 65, "Rectangle is recognized");
            Check(snapped[0] == snapped[64] && snapped[16] == corners[1] && snapped[32] == corners[2] && snapped[48] == corners[3], "Rectangle retains four corners and closure");

            var wave = new Point2d[101];
            for (int i = 0; i < wave.Length; i++) wave[i] = new Point2d(i * 2, 45 * Math.Sin(i * .15));
            Check(ShapeRecognition.Recognize(wave) == null, "Freehand wave is left unchanged");
            Check(ShapeRecognition.Recognize(new[] { new Point2d(0, 0), new Point2d(2, 1), new Point2d(4, 0) }) == null, "Tiny gesture is left unchanged");
            Check(ShapeRecognition.Recognize(new[] { new Point2d(5, 5), new Point2d(5, 5), new Point2d(5, 5) }) == null, "Coincident points are safe");
            PlaneGridChecks();
            Console.WriteLine(checks + " geometry checks passed.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    // The grid that marks a picked drawing plane (PlaneGridShape): its shape, and that the
    // plane can be read back from it after it has been moved about like any Rhino object.
    static void PlaneGridChecks()
    {
        const double half = 4;
        int cells = PlaneGridShape.Cells;

        // A plane that is square to nothing in particular.
        Plane frame = Plane.WorldXY;
        Vector3d fx = Unit(new Vector3d(1, 2, 0.5));
        Vector3d fz = Unit(Vector3d.CrossProduct(fx, new Vector3d(0, 0, 1)));
        frame.Origin = new Point3d(3, -2, 5);
        frame.XAxis = fx;
        frame.YAxis = Vector3d.CrossProduct(fz, fx);
        frame.ZAxis = fz;

        Point3d[] grid = PlaneGridShape.Make(frame, half);
        Check(grid.Length == PlaneGridShape.PointCount && Near(grid[0], grid[grid.Length - 1]), "Plane grid is one closed polyline");

        int lines = 0;
        for (int k = 0; k <= cells; k++)
        {
            double at = -half + k * 2 * half / cells;
            if (HasSegment(grid, frame.PointAt(-half, at), frame.PointAt(half, at))) lines++;
            if (HasSegment(grid, frame.PointAt(at, -half), frame.PointAt(at, half))) lines++;
        }
        Check(lines == 2 * (cells + 1), "Plane grid draws every row and column in full");

        bool square = true;
        for (int i = 1; i < grid.Length; i++)
        {
            Vector3d step = grid[i] - grid[i - 1];
            double along = Math.Abs(step * frame.XAxis), across = Math.Abs(step * frame.YAxis);
            if (Math.Min(along, across) > 1e-9 || Math.Abs(step * frame.ZAxis) > 1e-9 || Math.Max(along, across) < 1e-9) square = false;
        }
        Check(square, "Plane grid has no diagonal or empty segments and stays in its plane");

        Plane back;
        Check(PlaneGridShape.TryGetPlane(grid, out back) && Near(back.Origin, frame.Origin) && Near(back.XAxis, frame.XAxis) && Near(back.YAxis, frame.YAxis) && Near(back.ZAxis, frame.ZAxis),
            "Plane is read back from a new grid exactly");

        // What the gumball, Move, Rotate, Scale, Mirror and Shear do: a matrix and a shift.
        double c = Math.Cos(0.65), s = Math.Sin(0.65);
        var maps = new Dictionary<string, double[,]>
        {
            { "moved", new double[,] { { 1, 0, 0, 12 }, { 0, 1, 0, -7 }, { 0, 0, 1, 3.5 } } },
            { "turned", new double[,] { { c, -s, 0, 1 }, { s * 0.6, c * 0.6, -0.8, 2 }, { s * 0.8, c * 0.8, 0.6, -4 } } },
            { "scaled", new double[,] { { 2.5, 0, 0, -3 }, { 0, 2.5, 0, 6 }, { 0, 0, 2.5, 1 } } },
            { "stretched", new double[,] { { 3, 0, 0, 0 }, { 0, 0.5, 0, 0 }, { 0, 0, 1.7, 0 } } },
            { "mirrored", new double[,] { { -1, 0, 0, 10 }, { 0, 1, 0, 0 }, { 0, 0, 1, 0 } } },
            { "sheared", new double[,] { { 1, 0.4, 0, 0 }, { 0, 1, 0, 0 }, { 0.3, 0, 1, 0 } } },
        };
        foreach (var map in maps)
        {
            var mapped = new Point3d[grid.Length];
            for (int i = 0; i < grid.Length; i++) mapped[i] = Apply(map.Value, grid[i]);
            Point3d origin = Apply(map.Value, frame.Origin);
            Vector3d x = Unit(Apply(map.Value, frame.Origin + frame.XAxis) - origin);

            bool found = PlaneGridShape.TryGetPlane(mapped, out back);
            bool flat = found;
            for (int i = 0; flat && i < mapped.Length; i++)
                flat = Math.Abs((mapped[i] - back.Origin) * back.ZAxis) < 1e-9;
            bool frameOk = found && Math.Abs(back.XAxis.Length - 1) < 1e-12 && Math.Abs(back.YAxis.Length - 1) < 1e-12 && Math.Abs(back.ZAxis.Length - 1) < 1e-12 &&
                           Math.Abs(back.XAxis * back.YAxis) < 1e-12 && Near(Vector3d.CrossProduct(back.XAxis, back.YAxis), back.ZAxis);
            Check(found && flat && frameOk && Near(back.Origin, origin) && Near(back.XAxis, x), "Plane follows a grid that has been " + map.Key);
        }

        // Squashed into a line along either side, the grid no longer says where a plane is.
        foreach (bool alongX in new[] { true, false })
        {
            Vector3d gone = alongX ? frame.XAxis : frame.YAxis;
            var squashed = new Point3d[grid.Length];
            for (int i = 0; i < grid.Length; i++) squashed[i] = grid[i] - gone * ((grid[i] - frame.Origin) * gone);
            Check(!PlaneGridShape.TryGetPlane(squashed, out back), "A grid squashed flat along its " + (alongX ? "rows" : "columns") + " is refused");
        }
        var broken = (Point3d[])grid.Clone();
        broken[5] = new Point3d(double.NaN, 0, 0);
        Check(!PlaneGridShape.TryGetPlane(null, out back) && !PlaneGridShape.TryGetPlane(new Point3d[10], out back) && !PlaneGridShape.TryGetPlane(broken, out back),
            "Missing, short and invalid point lists are refused");
    }

    static Vector3d Unit(Vector3d vector) { return vector / vector.Length; }

    static bool Near(Point3d a, Point3d b) { return (a - b).Length < 1e-9; }
    static bool Near(Vector3d a, Vector3d b) { return (a - b).Length < 1e-9; }

    static bool HasSegment(Point3d[] points, Point3d from, Point3d to)
    {
        for (int i = 1; i < points.Length; i++)
            if ((Near(points[i - 1], from) && Near(points[i], to)) || (Near(points[i - 1], to) && Near(points[i], from))) return true;
        return false;
    }

    static Point3d Apply(double[,] map, Point3d point)
    {
        return new Point3d(
            map[0, 0] * point.X + map[0, 1] * point.Y + map[0, 2] * point.Z + map[0, 3],
            map[1, 0] * point.X + map[1, 1] * point.Y + map[1, 2] * point.Z + map[1, 3],
            map[2, 0] * point.X + map[2, 1] * point.Y + map[2, 2] * point.Z + map[2, 3]);
    }
}
