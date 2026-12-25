using System;
using System.Collections;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Rhino.Display;
using Wpf = System.Windows;

// Measure the actual Windows editor against the label in the viewport. Comparing
// Eto locations to each other would miss offsets in a secondary monitor's origin.
static class CommentDisplay
{
    const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static object Field(object obj, string name) => obj.GetType().GetField(name, Members).GetValue(obj);
    static object Call(object obj, string name, params object[] args) =>
        obj.GetType().GetMethod(name, Members).Invoke(obj, args);

    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr handle, uint flags);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr handle, out Rectangle rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr handle);

    static void CenterView(RhinoView view, Point pin, Screen display)
    {
        // Only move this test's own hidden host. Keep the viewport point fixed.
        var host = GetAncestor(view.Handle, 2); // GA_ROOT
        GetWindowThreadProcessId(host, out uint pid);
        if (pid != Environment.ProcessId || !GetWindowRect(host, out var rect))
            throw new Exception("Cannot locate the isolated host window.");
        var screen = display.Bounds;
        var current = view.ClientToScreen(pin);
        int x = rect.Left + screen.Left + screen.Width / 2 - current.X;
        int y = rect.Top + screen.Top + screen.Height / 2 - current.Y;
        const uint keepSizeOrderAndFocus = 0x0001 | 0x0004 | 0x0010;
        if (!SetWindowPos(host, IntPtr.Zero, x, y, 0, 0, keepSizeOrderAndFocus) ||
            !screen.Contains(view.ClientToScreen(pin))) throw new Exception("Could not position the test viewport.");
    }

    public static int Check(object controller, RhinoView view)
    {
        var doc = view.Document;
        var vp = view.ActiveViewport;
        var pin = new Point(vp.Size.Width / 2, vp.Size.Height / 2);
        object editor = null;
        IList Comments() => (IList)Field(Call(controller, "SceneOf", doc), "Comments");
        void Reopen(object mark)
        {
            var label = Label(mark);
            var hit = Point.Round(new PointF(label.Left + label.Width / 2, label.Top + label.Height / 2));
            Call(controller, "CommentClick", view, hit);
            if ((Guid)Field(Field(controller, "writing"), "Id") != (Guid)Field(mark, "Id"))
                throw new Exception("Click missed the saved comment.");
            Measure("Reopened");
        }
        RectangleF Label(object mark)
        {
            object[] args = { vp, doc, mark, GetDpiForWindow(view.Handle) / 96.0, null, null, null };
            if (!(bool)Call(controller, "LabelBox", args)) throw new Exception("No visible label.");
            return (RectangleF)args[4];
        }
        double Measure(string step)
        {
            var form = (Eto.Forms.Form)Field(editor, "form");
            var window = (Wpf.Window)form.ControlObject;
            window.UpdateLayout();
            var top = window.PointToScreen(new Wpf.Point());
            var bottom = window.PointToScreen(new Wpf.Point(window.ActualWidth, window.ActualHeight));
            var pill = Label(Field(controller, "writing"));
            var origin = view.ClientToScreen(Point.Empty);
            pill.Offset(origin);
            double scale = GetDpiForWindow(view.Handle) / 96.0;
            double dy = bottom.Y - (pill.Bottom - 3 * scale);
            Console.WriteLine($"{step} label {pill}, editor {top} to {bottom}, vertical error {dy:F1}px");
            if (Math.Abs(dy) > 2 || top.X < pill.Left || top.Y < pill.Top || bottom.X > pill.Right ||
                Math.Abs(bottom.X - (pill.Right - 10 * scale)) > 2)
                throw new Exception("The editor is outside its place in the label.");
            return bottom.Y - top.Y;
        }
        try
        {
            Call(controller, "StartComments");
            Call(controller, "CommentClick", view, pin);
            editor = Field(controller, "editor");
            double one = Measure("New comment");
            const string words = "First\nSecond\nThird";
            Call(editor, "Type", words);
            if (Measure("Three lines") <= one) throw new Exception("Editor did not grow.");
            foreach (var screen in Screen.AllScreens)
            {
                CenterView(view, pin, screen);
                Call(controller, "PlaceEditor", false);
                Measure(screen.DeviceName);
                Call(editor, "Commit");
                if (Comments().Count != 1 || (string)Field(Comments()[0], "Text") != words)
                    throw new Exception("The committed comment was not preserved.");
                Reopen(Comments()[0]);
            }
            Call(editor, "Type", "Discard this edit");
            if (Measure("Shrunk") > 20 * GetDpiForWindow(view.Handle) / 96.0)
                throw new Exception("The editor did not shrink.");
            Call(editor, "Cancel");
            if (Comments().Count != 1 || (string)Field(Comments()[0], "Text") != words)
                throw new Exception("Cancel changed the saved comment.");

            // Use the test project's own small file as an attachment, without a file picker.
            Call(controller, "CommentClick", view, new Point(pin.X, pin.Y + vp.Size.Height / 4));
            Measure("Empty");
            var draft = Field(controller, "writing");
            var file = controller.GetType().GetMethod("FileFrom", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { Path.Combine(AppContext.BaseDirectory, "StrokeDisplay.runtimeconfig.json") });
            ((IList)Field(draft, "Files")).Add(file ?? throw new Exception("Cannot attach test file."));
            Call(editor, "Type", "Attached");
            Call(controller, "PlaceEditor", false);
            Measure("With file chip");
            Call(editor, "Commit");
            if (Comments().Count != 2 || (string)Field(Comments()[1], "Text") != "Attached" ||
                ((IList)Field(Comments()[1], "Files")).Count != 1)
                throw new Exception("The second comment or its attachment was lost.");
            Reopen(Comments()[1]);
            Call(editor, "Type", "Updated");
            Call(editor, "Commit");
            if (Comments().Count != 2 || (string)Field(Comments()[1], "Text") != "Updated" ||
                ((IList)Field(Comments()[1], "Files")).Count != 1)
                throw new Exception("Editing the attached comment failed.");
            using var image = DisplayPipeline.DrawToBitmap(vp, vp.Size.Width, vp.Size.Height);
            foreach (var mark in Comments())
            {
                var pill = Rectangle.Round(Label(mark));
                int purple = 0;
                for (int y = pill.Top; y < pill.Bottom; y++)
                    for (int x = pill.Left; x < pill.Right; x++)
                    {
                        Color pixel = image.GetPixel(x, y);
                        if (pixel.R > pixel.G + 40 && pixel.B > pixel.G + 40) purple++;
                    }
                if (purple < 30) throw new Exception("Missing numbered label in the rendered viewport.");
            }
            Console.WriteLine($"PASS comment editing on {Screen.AllScreens.Length} screen(s)");
            return 0;
        }
        finally
        {
            Call(controller, "StopComments");
            doc.Modified = false;
        }
    }
}
