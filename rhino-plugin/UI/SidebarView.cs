using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Eto.Forms;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using JsonMap = System.Collections.Generic.Dictionary<string, object>;

namespace RhinoSketchingTool
{
    /// <summary>The shared design-token page for the panel header, brush controls and model list.</summary>
    internal sealed class SidebarView : Panel
    {
        readonly SketchController controller;
        readonly bool header;
        readonly Func<string> tab;
        readonly Func<bool> dark;
        readonly Action<string, string> shellAction;
#if MAC
        readonly WebView web = new WebView();
#else
        readonly WebView web = new WebView { BrowserContextMenuEnabled = false };
#endif
        readonly UITimer timer = new UITimer { Interval = 0.2 };
        bool ready, taking, dirty = true;
        int sinceLayers; // ticks since the Layers page was last brought up to date
        string told;
        uint document;
        bool? lastDark;

        public SidebarView(SketchController controller, bool header, Func<string> tab, Func<bool> dark, Action<string, string> shellAction)
        {
            this.controller = controller;
            this.header = header;
            this.tab = tab;
            this.dark = dark;
            this.shellAction = shellAction;
            Content = web;
            web.DocumentLoaded += (s, e) => { ready = true; told = null; dirty = true; };
#if MAC
            web.DocumentLoaded += (s, e) => web.BrowserContextMenuEnabled = false;
#endif
            web.DocumentLoading += (s, e) => { if (e.Uri != null && (e.Uri.Scheme == "http" || e.Uri.Scheme == "https")) e.Cancel = true; };
            web.OpenNewWindow += (s, e) => e.Cancel = true;
            var assembly = GetType().Assembly;
            var release = assembly.GetName().Version;
            string version = "v" + release.ToString(release.Build > 0 ? 3 : 2);
            using (Stream stream = assembly.GetManifestResourceStream("RhinoSketchingTool.sidebar.html"))
            using (var reader = new StreamReader(stream))
                web.LoadHtml(reader.ReadToEnd().Replace("{{MODE}}", header ? "header" : "body")
                    .Replace("{{VERSION}}", version).Replace("{{LOGO}}", SketchPlugin.BrandSvg));
            timer.Elapsed += (s, e) => Tick();
            timer.Start();
#if MAC
            SketchPanel.TrackTextFocus(this, () => Loaded && Visible && web.HasFocus);
#else
            KeyHook.TextEntry.Add(() => Loaded && Visible && web.HasFocus);
#endif
        }

        public void RefreshState() => dirty = true;

#if MAC
        /// <summary>Start or stop asking the page for news: Rhino for Mac drops a document's panel when the document closes.</summary>
        public void Listen(bool on)
        {
            if (on && !timer.Started) timer.Start();
            else if (!on && timer.Started) timer.Stop();
        }
#endif

        void Tick()
        {
            if (!ready || !Loaded || !Visible) return;
#if MAC
            if (!SketchPanel.IsCurrent(this)) return;
#endif
            bool appearance = dark();
            if (lastDark != appearance) { lastDark = appearance; dirty = true; }
            if (document != (RhinoDoc.ActiveDoc?.RuntimeSerialNumber ?? 0))
            {
                document = RhinoDoc.ActiveDoc?.RuntimeSerialNumber ?? 0;
                dirty = true;
            }
            Take();
            // Layers shows what is in the document, and Rhino's own Layers panel, Undo or opening a
            // file can change that: look again about once a second, whatever has been heard of.
            if (!header && tab() == "layers" && ++sinceLayers >= 5) dirty = true;
            // Header is tiny; the brush page also follows changes made in the viewport.
            if (dirty || header || tab() == "sketch") Tell();
        }

        void Tell()
        {
            dirty = false;
            sinceLayers = 0;
            var state = new JsonMap { ["active"] = controller.Active, ["tab"] = tab(), ["dark"] = dark() };
            if (header)
            {
                // History and New chat sit in the header on the Agent tab; its loop runs while the agent works.
                state["agentReady"] = Agent.ProviderChosen;
                state["agentBusy"] = Agent.ProviderChosen && Agent.Session.Status != "idle";
                state["historyOpen"] = AgentView.HistoryOpen;
            }
            if (!header)
            {
                Brush brush = controller.Brush;
                state["tool"] = (int)controller.Tool;
                state["method"] = (int)controller.Method;
                state["erase"] = (int)controller.Erase;
                state["color"] = "#" + (controller.StrokeColor.ToArgb() & 0xffffff).ToString("X6");
                state["size"] = brush.Size;
                state["opacity"] = brush.Opacity * 100;
                state["hardness"] = brush.Hardness * 100;
                state["pressure"] = brush.Pressure * 100;
                state["sizePressure"] = brush.SizeByPressure;
                state["opacityPressure"] = brush.OpacityByPressure;
                state["hardnessPressure"] = brush.HardnessByPressure;
                state["preset"] = brush.Preset;
                state["snap"] = controller.SnapShapes;
                state["cursor"] = new List<object> { controller.Cursor.X, controller.Cursor.Y, controller.Cursor.Z };
                state["views"] = new List<object>();
                foreach (string view in controller.NamedViewNames) ((List<object>)state["views"]).Add(view);
                state["view"] = controller.CurrentViewName ?? "";
                if (tab() == "layers") AddLayers(state);
            }
            string json = Json.Write(state);
            if (json == told) return;
            told = json;
            web.ExecuteScriptAsync("crayonSidebar.state(" + json + ");");
        }

        void AddLayers(JsonMap state)
        {
            var sketches = new List<object>();
            var comments = new List<object>();
            state["sketches"] = sketches;
            state["comments"] = comments;
            RhinoDoc doc = RhinoDoc.ActiveDoc;
            state["document"] = doc?.Name ?? "";
            state["documentId"] = doc?.RuntimeSerialNumber ?? 0;
            if (doc == null) return;
            // The groups are the sublayers of Rhino's "Sketch" and "Comments" layers: read from the document each time.
            var groups = AnnotationGroups.Read(doc);
            state["sketchGroups"] = AnnotationGroups.AsJson(groups.Sketches, groups.ActiveSketch);
            state["commentGroups"] = AnnotationGroups.AsJson(groups.Comments, groups.ActiveComment);
            state["activeOnly"] = groups.ActiveOnly;
            state["newGroup"] = groups.NewGroup;
            state["hideUsed"] = groups.HideUsed;
            // The saved views are Rhino's Named Views, read from the document each time too:
            // which of them are ticked for the agent, and which one the active viewport is in.
            var savedViews = new List<object>();
            string current = SketchController.ViewKeyFor(doc, doc.Views.ActiveView?.ActiveViewport);
            for (int i = 0; i < doc.NamedViews.Count; i++)
            {
                string key = SketchController.NamedViewKey(doc.NamedViews[i]);
                savedViews.Add(new JsonMap { ["key"] = key, ["name"] = doc.NamedViews[i].Name ?? "",
                    ["context"] = groups.Views.Contains(key), ["current"] = key == current });
            }
            state["savedViews"] = savedViews;
            int number = 0;
            foreach (RhinoObject obj in SketchController.StrokeObjects(doc))
            {
                number++;
                sketches.Add(new JsonMap { ["id"] = obj.Id.ToString(), ["name"] = AnnotationGroups.SketchName(obj, number),
                    ["group"] = AnnotationGroups.GroupOf(groups, obj.Attributes), ["ownVisible"] = obj.Attributes.GetUserString(AnnotationGroups.HiddenKey) != "1",
                    ["visible"] = SketchController.OnVisibleLayer(doc, obj),
                    ["overlay"] = !string.IsNullOrEmpty(obj.Attributes.GetUserString(SketchController.ViewStrokeKey)),
                    ["view"] = SketchController.ViewNameOf(doc, obj.Attributes) ?? "",
                    ["color"] = "#" + (obj.Attributes.ObjectColor.ToArgb() & 0xffffff).ToString("X6") });
            }
            foreach (Comment comment in controller.Comments(doc))
            {
                var attributes = doc.Objects.FindId(comment.Id)?.Attributes;
                if (attributes == null) continue;
                comments.Add(new JsonMap { ["id"] = comment.Id.ToString(), ["number"] = comment.Number, ["text"] = comment.Text, ["visible"] = comment.Visible,
                    ["group"] = AnnotationGroups.GroupOf(groups, attributes), ["ownVisible"] = attributes.GetUserString(AnnotationGroups.HiddenKey) != "1" });
            }
        }

        async void Take()
        {
            if (taking) return;
            taking = true;
            try
            {
                string answer = (await web.ExecuteScriptAsync("return crayonSidebar.take();") ?? "").Trim().Trim('"');
                if (answer.Length == 0 || answer == "null") return;
                foreach (object item in Json.List(Json.Parse(Uri.UnescapeDataString(answer))))
                {
#if MAC
                    if (!SketchPanel.IsCurrent(this)) return;
#endif
                    Act(Json.Map(item));
                }
                dirty = true;
            }
            catch (Exception ex) { RhinoApp.WriteLine("Crayon sidebar: " + ex.Message); }
            finally { taking = false; }
        }

        void Act(JsonMap action)
        {
            string type = Json.Text(action.At("type")), value = Json.Text(action.At("value"));
            if (type == "tab" || type == "chatHistory" || type == "chatNew") { shellAction(type, value); return; }
            if (type == "power") { controller.Active = !controller.Active; return; }
            if (type == "theme") { Theme.Dark = value == "dark"; return; }
            if (type == "groupNew") { AnnotationGroups.Create(RhinoDoc.ActiveDoc, value == "comment"); return; }
            if (type == "activeOnly" || type == "newGroup") { AnnotationGroups.ToggleOption(RhinoDoc.ActiveDoc, type == "activeOnly"); return; }
            if (type == "hideUsed") { AnnotationGroups.ToggleHideUsed(RhinoDoc.ActiveDoc); return; }
            if (type == "height")
            {
                // The header page says how tall it needs to be, so its tabs are never cropped.
                if (header && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double css))
                {
                    double dpr = Number(action.At("dpr"), out double ratio) && ratio > 0 ? ratio : 1;
                    double scale = ParentWindow?.LogicalPixelSize ?? Eto.Forms.Screen.PrimaryScreen.LogicalPixelSize;
                    int wanted = (int)Math.Ceiling(css * dpr / (scale > 0 ? scale : 1));
                    if (wanted >= 60 && wanted <= 200 && Math.Abs(wanted - Height) > 1) Height = wanted;
                }
                return;
            }
            if (type == "groupActive" || type == "groupVisible" || type == "groupRename" || type == "groupDelete" || type == "groupContext")
            {
                string[] parts = value.Split(':');
                if (parts.Length == 2 && (parts[0] == "sketch" || parts[0] == "comment") && int.TryParse(parts[1], out int group))
                {
                    bool comment = parts[0] == "comment";
                    if (type == "groupActive") AnnotationGroups.SetActive(RhinoDoc.ActiveDoc, comment, group);
                    else if (type == "groupVisible") AnnotationGroups.ToggleGroup(RhinoDoc.ActiveDoc, comment, group);
                    else if (type == "groupDelete") AnnotationGroups.Delete(RhinoDoc.ActiveDoc, comment, group);
                    else if (type == "groupContext") AnnotationGroups.ToggleContext(RhinoDoc.ActiveDoc, comment, group);
                    else AnnotationGroups.Rename(RhinoDoc.ActiveDoc, comment, group, Json.Text(action.At("name")));
                }
                return;
            }
            // A saved view in Layers, by its key: go to it, tick it for the agent, rename or delete it.
            if (type == "viewNew") { controller.CaptureView(); return; }
            if (type == "viewGo" || type == "viewContext" || type == "viewRename" || type == "viewDelete")
            {
                RhinoDoc doc = RhinoDoc.ActiveDoc;
                string name = SketchController.NamedViewName(doc, value);
                if (name == null) return; // gone since the page was told of it
                if (type == "viewGo") controller.RestoreView(name);
                else if (type == "viewContext") AnnotationGroups.ToggleView(doc, value);
                else if (type == "viewRename") controller.RenameView(value, Json.Text(action.At("name")));
                else controller.DeleteView(name);
                return;
            }
            if (type == "tool" && int.TryParse(value, out int tool) && Enum.IsDefined(typeof(SketchTool), tool)) controller.Tool = (SketchTool)tool;
            else if (type == "method" && int.TryParse(value, out int method) && Enum.IsDefined(typeof(DrawMethod), method)) controller.Method = (DrawMethod)method;
            else if (type == "erase" && int.TryParse(value, out int erase) && Enum.IsDefined(typeof(EraseMode), erase)) controller.Erase = (EraseMode)erase;
            else if (type == "snap") controller.SnapShapes = !controller.SnapShapes;
            else if (type == "sizePressure") controller.Brush.SizeByPressure = !controller.Brush.SizeByPressure;
            else if (type == "opacityPressure") controller.Brush.OpacityByPressure = !controller.Brush.OpacityByPressure;
            else if (type == "hardnessPressure") controller.Brush.HardnessByPressure = !controller.Brush.HardnessByPressure;
            else if (type == "color" && value.Length == 7 && value[0] == '#' && int.TryParse(value.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
                controller.StrokeColor = System.Drawing.Color.FromArgb(255, rgb >> 16, (rgb >> 8) & 255, rgb & 255);
            else if (type == "view") controller.RestoreView(value);
            else if (type == "capture") controller.CaptureView();
            else if (type == "look" && int.TryParse(value, out int look) && look >= 0 && look <= 3) controller.SetView(look);
            else if (type == "cursor")
            {
                var xyz = Json.List(action.At("xyz"));
                if (xyz.Count == 3 && Number(xyz[0], out double x) && Number(xyz[1], out double y) && Number(xyz[2], out double z)) controller.SetCursor(new Point3d(x, y, z));
            }
            else if (type == "brush" && Number(action.At("number"), out double number))
            {
                switch (value)
                {
                    case "size": controller.Brush.Size = number; break;
                    case "opacity": controller.Brush.Opacity = number / 100; break;
                    case "pressure": controller.Brush.Pressure = number / 100; break;
                    case "hardness": controller.Brush.Hardness = number / 100; break;
                }
            }
            else if (type == "preset") ApplyPreset(value);
            else if (type == "visible" || type == "delete" || type == "rename" || type == "select") EditModel(type, value, Json.Text(action.At("name")));
        }

        static bool Number(object value, out double number)
        {
            bool valid = double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
            return valid && !double.IsInfinity(number) && !double.IsNaN(number);
        }

        void ApplyPreset(string value)
        {
            if (value != "crayon" && value != "pencil" && value != "marker" && value != "soft") return;
            Brush brush = controller.Brush;
            brush.Preset = value;
            brush.HardnessByPressure = false;
            if (value == "crayon")
            {
                brush.Size = 6; brush.Opacity = 0.8; brush.Hardness = 0.6; brush.Pressure = 0.7;
                brush.SizeByPressure = brush.OpacityByPressure = true;
                controller.StrokeColor = System.Drawing.Color.FromArgb(151, 49, 176);
            }
            else if (value == "pencil") { brush.Size = 3; brush.Opacity = 0.8; brush.Hardness = 0.8; brush.Pressure = 0.7; brush.SizeByPressure = brush.OpacityByPressure = true; }
            else if (value == "marker") { brush.Size = 12; brush.Opacity = 0.55; brush.Hardness = 0.9; brush.Pressure = 0.2; brush.SizeByPressure = brush.OpacityByPressure = false; }
            else if (value == "soft") { brush.Size = 24; brush.Opacity = 0.45; brush.Hardness = 0.15; brush.Pressure = 0.8; brush.SizeByPressure = brush.OpacityByPressure = true; }
            controller.Tool = SketchTool.Draw;
        }

        void EditModel(string type, string value, string name)
        {
            RhinoDoc doc = RhinoDoc.ActiveDoc;
            if (doc == null || !Guid.TryParse(value, out Guid id)) return;
            {
                RhinoObject obj = doc.Objects.FindId(id);
                if (obj == null || obj.IsDeleted || (obj.Attributes.GetUserString(SketchController.StrokeKey) == null && obj.Attributes.GetUserString(SketchController.CommentKey) == null)) return;
                if (type == "visible")
                {
                    uint record = doc.BeginUndoRecord("Crayon visibility");
                    try
                    {
                        var attributes = obj.Attributes.Duplicate();
                        attributes.SetUserString(AnnotationGroups.HiddenKey, attributes.GetUserString(AnnotationGroups.HiddenKey) == "1" ? null : "1");
                        doc.Objects.ModifyAttributes(id, attributes, true);
                    }
                    finally { if (record != 0) doc.EndUndoRecord(record); }
                    doc.Views.Redraw();
                    return;
                }
                if (type == "select")
                {
                    controller.Tool = SketchTool.Select;
                    doc.Objects.UnselectAll();
                    doc.Objects.Select(id);
                }
                else
                {
                    uint record = doc.BeginUndoRecord(type == "delete" ? "Delete Crayon sketch or comment" : "Rename Crayon sketch");
                    try
                    {
                        if (type == "delete") doc.Objects.Delete(obj, true, true);
                        else if (!string.IsNullOrWhiteSpace(name))
                        {
                            ObjectAttributes attributes = obj.Attributes.Duplicate();
                            attributes.Name = name.Trim();
                            doc.Objects.ModifyAttributes(id, attributes, true);
                        }
                    }
                    finally { if (record != 0) doc.EndUndoRecord(record); }
                }
            }
            doc.Views.Redraw();
        }
    }
}
