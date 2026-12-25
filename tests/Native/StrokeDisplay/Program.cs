using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using Rhino;
using Rhino.Display;
using Rhino.Geometry;
using Rhino.Runtime.InProcess;
using Point = System.Drawing.Point;

// Render an actual frame. Counting the saved curves alone misses invisible brushes.
static class StrokeDisplay
{
    [STAThread]
    static int Main(string[] args)
    {
        string system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Rhino 9", "System");
        RhinoInside.Resolver.Initialize(system);
        bool comments = args.Length > 0 && args[0] == "--comments";
        int index = comments ? 1 : 0;
        string path = Path.GetFullPath(args.Length == index ? @"rhino-9-plugin\bin\Validation\RhinoSketchingTool.rhp" : args[index]);
        return CheckViewport(path, comments);
    }

    static int CheckViewport(string path, bool comments)
    {
        using var engine = new RhinoCore(new[] { "/nosplash", "/notemplate", "/scheme=CrayonInkValidation" }, WindowStyle.Hidden);
        var doc = RhinoDoc.ActiveDoc ?? RhinoDoc.Create(null);
        var view = doc.Views.ActiveView;
        if (RhinoApp.Version.Major != 9 || !string.IsNullOrEmpty(doc.Path) || doc.Objects.Count != 0 || view == null)
            throw new InvalidOperationException("Expected a new, empty Rhino 9 viewport.");

        var viewport = view.ActiveViewport;
        view.Maximized = true;
        viewport.SetProjection(DefinedViewportProjection.Top, "Top", false);
        viewport.DisplayMode = DisplayModeDescription.GetDisplayMode(DisplayModeDescription.WireframeId);
        var size = viewport.Size;
        Console.WriteLine($"Rhino {RhinoApp.Version}, {size}, {path}");

        // Load just this build's drawing controller without registering a new plug-in.
        var type = Assembly.LoadFile(path).GetType("RhinoSketchingTool.SketchController", true);
        object instance = Activator.CreateInstance(type);
        if (comments) return CommentDisplay.Check(instance, view);
        dynamic pen = instance;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var conduit = (DisplayConduit)type.GetField("conduit", hidden).GetValue(instance);
        var toolbar = (DisplayConduit)type.GetProperty("Toolbar", hidden).GetValue(instance);
        string[] modes = { "Plane", "Surface", "Cursor", "View", "Live" };
        int Row(int index) => (index + 1) * size.Height / (modes.Length + 1);
        try
        {
            var extent = new Interval(-10000, 10000);
            using var surface = new PlaneSurface(Plane.WorldXY, extent, extent);
            if (doc.Objects.AddSurface(surface) == Guid.Empty) throw new Exception("Missing test surface.");
            conduit.Enabled = true;
            pen.Active = true;
            toolbar.Enabled = false;
            pen.StrokeColor = Color.FromArgb(234, 0, 235);
            var method = type.GetProperty("Method");
            for (int row = 0; row < modes.Length; row++)
            {
                string mode = modes[row];
                if (mode == "View")
                {
                    if (!pen.DrawOverView(pen.CaptureView("Ink test"))) throw new Exception("Cannot pick the saved view.");
                }
                else method.SetValue(instance, Enum.Parse(method.PropertyType, mode == "Live" ? "Plane" : mode));

                int y = Row(row);
                if (!pen.PointerDown(view, new Point(size.Width / 4, y), false, false, -1.0))
                    throw new Exception("PointerDown failed for " + mode);
                for (int x = size.Width / 4 + 4; x < 3 * size.Width / 4; x += 4)
                    pen.PointerMove(view, new Point(x, y), -1.0);
                if (pen.LivePoints.Count < 2) throw new Exception("No stroke points for " + mode);
                if (mode != "Live") pen.PointerUp();
            }
            var strokes = (Array)type.GetMethod("StrokeObjects", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { doc });
            Console.WriteLine($"Saved strokes: {strokes.Length}");
            if (strokes.Length != 4) throw new Exception("Expected one saved stroke for each mode.");

            // Capture once, with four finished strokes and one still being dragged.
            using var image = DisplayPipeline.DrawToBitmap(viewport, size.Width, size.Height);
            if (image == null) throw new Exception("The viewport did not render.");
            image.Save(Path.Combine(AppContext.BaseDirectory, "ink.png"), System.Drawing.Imaging.ImageFormat.Png);
            bool passed = true;
            for (int row = 0; row < modes.Length; row++)
            {
                int ink = 0;
                for (int x = size.Width / 4; x < 3 * size.Width / 4; x++)
                {
                    for (int y = Row(row) - 5; y <= Row(row) + 5; y++)
                    {
                        Color pixel = image.GetPixel(x, y);
                        if (pixel.R > pixel.G + 40 && pixel.B > pixel.G + 40) { ink++; break; }
                    }
                }
                bool visible = ink >= size.Width * .4;
                Console.WriteLine($"{(visible ? "PASS" : "FAIL")} {modes[row]} ink across {ink} columns");
                passed &= visible;
            }
            return passed ? 0 : 1;
        }
        finally
        {
            pen.Active = false;
            conduit.Enabled = false;
            doc.Modified = false;
        }
    }
}
