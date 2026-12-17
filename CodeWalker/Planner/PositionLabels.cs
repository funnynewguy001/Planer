using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using CodeWalker.Rendering;
using SharpDX;
using SharpDX.Direct3D11;
using Color = System.Drawing.Color;
using Device = SharpDX.Direct3D11.Device;
using Rectangle = System.Drawing.Rectangle;

namespace CodeWalker.Planner
{
    /// <summary>A named position on a capt map, drawn as floating text over the 3D view.</summary>
    [DataContract]
    public class PositionLabel
    {
        [DataMember(Name = "name", Order = 0)] public string Name = "";
        [DataMember(Name = "x", Order = 1)] public float X;
        [DataMember(Name = "y", Order = 2)] public float Y;
        [DataMember(Name = "z", Order = 3)] public float Z;          // ground height at (x,y)
        [DataMember(Name = "size", Order = 4)] public float Size = 20;   // text height, screen pixels
        [DataMember(Name = "height", Order = 5)] public float Height = 6; // metres above the ground

        public PositionLabel Clone() => (PositionLabel)MemberwiseClone();
    }

    [DataContract]
    public class PositionLabelFile
    {
        [DataMember(Name = "version", Order = 0)] public int Version = 1;
        [DataMember(Name = "maps", Order = 1)] public Dictionary<string, List<PositionLabel>> Maps = new Dictionary<string, List<PositionLabel>>();

        private static DataContractJsonSerializer Serializer() =>
            new DataContractJsonSerializer(typeof(PositionLabelFile), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });

        public static PositionLabelFile Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return new PositionLabelFile();
                using (var fs = File.OpenRead(path))
                {
                    var f = (PositionLabelFile)Serializer().ReadObject(fs) ?? new PositionLabelFile();
                    if (f.Maps == null) f.Maps = new Dictionary<string, List<PositionLabel>>();
                    return f;
                }
            }
            catch { return new PositionLabelFile(); }
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = path + ".tmp";
            using (var fs = File.Create(tmp))
            using (var w = JsonReaderWriterFactory.CreateJsonWriter(fs, System.Text.Encoding.UTF8, true, true, "  "))
                Serializer().WriteObject(w, this);
            if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
        }
    }

    /// <summary>
    /// Label sets per capt map. Defaults come from Data\labels.json (never written);
    /// user edits are saved per map to %APPDATA%\WaveCaptPlanner2\labels.user.json and override the defaults.
    /// Edited on the UI thread, read every frame on the render thread: guarded by its own lock.
    /// </summary>
    public class PositionLabelStore
    {
        public readonly object Sync = new object();
        public static string DefaultPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "labels.json");
        public static string UserPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WaveCaptPlanner2", "labels.user.json");

        private readonly Dictionary<string, List<PositionLabel>> defaults = new Dictionary<string, List<PositionLabel>>();
        private readonly Dictionary<string, List<PositionLabel>> maps = new Dictionary<string, List<PositionLabel>>();
        private readonly HashSet<string> userMaps = new HashSet<string>(); // maps whose labels go to the user file

        public bool Dirty { get; private set; }
        /// <summary>Editor panel "Позиции" is open: all labels drawn on top, map clicks move the selected label.</summary>
        public bool PanelOpen;
        /// <summary>Map being edited in the panel (shown instead of the active capt map while the panel is open).</summary>
        public string EditMap;
        public PositionLabel Selected;

        /// <summary>Raised (on any thread) when labels, selection or the saved state change.</summary>
        public event Action Changed;
        public void RaiseChanged() => Changed?.Invoke();

        public PositionLabelStore() { Load(); }

        private static List<PositionLabel> CloneList(List<PositionLabel> l)
        {
            var r = new List<PositionLabel>();
            if (l != null) foreach (var p in l) if (p != null) r.Add(p.Clone());
            return r;
        }

        public void Load()
        {
            var def = PositionLabelFile.Load(DefaultPath);
            var user = PositionLabelFile.Load(UserPath);
            lock (Sync)
            {
                defaults.Clear(); maps.Clear(); userMaps.Clear();
                foreach (var kv in def.Maps) defaults[kv.Key] = CloneList(kv.Value);
                foreach (var kv in defaults) maps[kv.Key] = CloneList(kv.Value);
                foreach (var kv in user.Maps)
                {
                    maps[kv.Key] = CloneList(kv.Value);
                    userMaps.Add(kv.Key);
                }
                Selected = null;
                Dirty = false;
            }
        }

        /// <summary>Live list for a map (created empty when missing). Lock <see cref="Sync"/> while touching it.</summary>
        public List<PositionLabel> Get(string map)
        {
            if (string.IsNullOrEmpty(map)) return null;
            lock (Sync)
            {
                if (!maps.TryGetValue(map, out var l)) { l = new List<PositionLabel>(); maps[map] = l; }
                return l;
            }
        }

        /// <summary>Copy of a map's labels, safe to use outside the lock.</summary>
        public List<PositionLabel> Snapshot(string map)
        {
            if (string.IsNullOrEmpty(map)) return new List<PositionLabel>();
            lock (Sync) return maps.TryGetValue(map, out var l) ? new List<PositionLabel>(l) : new List<PositionLabel>();
        }

        /// <summary>Call after changing anything in a map's list.</summary>
        public void MarkEdited(string map)
        {
            if (string.IsNullOrEmpty(map)) return;
            lock (Sync) { userMaps.Add(map); Dirty = true; }
            RaiseChanged();
        }

        public PositionLabel Add(string map, Vector3 ground)
        {
            var l = Get(map);
            if (l == null) return null;
            var p = new PositionLabel { Name = "НОВАЯ", X = ground.X, Y = ground.Y, Z = ground.Z, Size = 20, Height = 6 };
            lock (Sync) { l.Add(p); Selected = p; }
            MarkEdited(map);
            return p;
        }

        public void Remove(string map, PositionLabel p)
        {
            var l = Get(map);
            if (l == null || p == null) return;
            lock (Sync)
            {
                int i = l.IndexOf(p);
                if (i < 0) return;
                l.RemoveAt(i);
                Selected = l.Count == 0 ? null : l[Math.Min(i, l.Count - 1)];
            }
            MarkEdited(map);
        }

        public void MoveSelected(Vector3 ground)
        {
            string map;
            lock (Sync)
            {
                if (Selected == null) return;
                Selected.X = ground.X; Selected.Y = ground.Y; Selected.Z = ground.Z;
                map = EditMap;
            }
            MarkEdited(map);
        }

        /// <summary>"Вернуть общие": this map goes back to Data\labels.json (and leaves the user file on save).</summary>
        public void RestoreDefaults(string map)
        {
            if (string.IsNullOrEmpty(map)) return;
            lock (Sync)
            {
                maps[map] = defaults.TryGetValue(map, out var d) ? CloneList(d) : new List<PositionLabel>();
                userMaps.Remove(map);
                Selected = null;
                Dirty = true;
            }
            RaiseChanged();
        }

        public void Save()
        {
            var f = new PositionLabelFile();
            lock (Sync)
                foreach (var m in userMaps)
                    if (maps.TryGetValue(m, out var l)) f.Maps[m] = CloneList(l);
            f.Save(UserPath);
            lock (Sync) Dirty = false;
            RaiseChanged();
        }
    }

    public partial class PlanController
    {
        public readonly PositionLabelStore LabelStore = new PositionLabelStore();
        private bool labelAddPending;

        // подписи всей карты с карты Allegri (Data\labels_allegri.json): видны на любой карте, крупные — издалека, мелкие — вблизи
        private List<PositionLabel> allegriLabels;
        private List<PositionLabel> AllegriLabels
        {
            get
            {
                if (allegriLabels == null)
                {
                    allegriLabels = new List<PositionLabel>();
                    try
                    {
                        var f = PositionLabelFile.Load(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "labels_allegri.json"));
                        if (f?.Maps != null) foreach (var l in f.Maps.Values) if (l != null) allegriLabels.AddRange(l);
                    }
                    catch { }
                }
                return allegriLabels;
            }
        }
        private static float AllegriRange(PositionLabel p) => p.Size >= 26 ? 6000f : p.Size >= 20 ? 2500f : 900f;

        /// <summary>Map whose labels are drawn now: the panel's map while editing, else the chosen capt map.</summary>
        public string LabelMap
        {
            get
            {
                if (LabelStore.PanelOpen) return LabelStore.EditMap;
                return ActiveMode == MapLocations.Modes[0] && !string.IsNullOrEmpty(ActiveMap) ? ActiveMap : null;
            }
        }

        /// <summary>"+ Добавить": the label is placed on the next frame at the ground under the camera target.</summary>
        public void AddLabelAtView() { labelAddPending = true; }

        /// <summary>With the panel open and a label selected, a click on the map moves that label there.</summary>
        private bool LabelMouseDown()
        {
            if (!LabelStore.PanelOpen || LabelStore.Selected == null || Tool != PlanTool.Camera || !hoverHit) return false;
            LabelStore.MoveSelected(hoverPos);
            return true;
        }

        // ------------------------------------------------------------------ rendering (render thread)

        private class LabelTex
        {
            public Texture2D Tex;
            public ShaderResourceView View;
            public MapIcon Icon;
            public int Frame;
        }

        private readonly Dictionary<string, LabelTex> labelTex = new Dictionary<string, LabelTex>();
        private readonly List<MapMarker> labelBatch = new List<MapMarker>();
        private readonly List<MapMarker> labelMarkers = new List<MapMarker>();
        private Device labelDevice;
        private int labelFrame;
        private static FontFamily labelFont;

        /// <summary>Draws the position labels as camera-facing textured quads; call after the final pass (like map markers).</summary>
        public void RenderLabels(Renderer renderer)
        {
            var cam = renderer?.camera;
            var device = renderer?.Device;
            if (cam == null || device == null) return;

            if (labelAddPending)
            {
                labelAddPending = false;
                var map = LabelStore.EditMap;
                if (!string.IsNullOrEmpty(map))
                {
                    var target = cam.FollowEntity != null ? cam.FollowEntity.Position : cam.Position + cam.ViewDirection * cam.CurrentDistance;
                    float? gz = null;
                    try { gz = GroundAt?.Invoke(target.X, target.Y); } catch { }
                    if (gz.HasValue) target.Z = gz.Value;
                    LabelStore.Add(map, target);
                }
            }

            if (device != labelDevice) { FreeLabelTextures(); labelDevice = device; }
            labelFrame++;

            RenderNicks(renderer, device); // ники участников над головами — всегда, не зависят от подписей карты

            bool editing = LabelStore.PanelOpen;
            var mapName = LabelMap;
            bool own = !string.IsNullOrEmpty(mapName) && (editing || Layers.PositionLabels);
            bool allegri = !editing && Layers.AllegriLabels;
            if (!own && !allegri) { TrimLabelTextures(); return; }

            PositionLabel selected = null;
            List<PositionLabel> items = new List<PositionLabel>();
            if (own) lock (LabelStore.Sync)
            {
                selected = editing ? LabelStore.Selected : null;
                items = LabelStore.Snapshot(mapName);
                for (int i = 0; i < items.Count; i++) items[i] = items[i].Clone();
                // keep the selected one identifiable after cloning
                if (selected != null)
                {
                    var live = LabelStore.Get(mapName);
                    int si = live.IndexOf(selected);
                    selected = si >= 0 && si < items.Count ? items[si] : null;
                }
            }
            if (allegri)
                foreach (var p in AllegriLabels)
                {
                    float r = AllegriRange(p);
                    float dx = p.X - cam.Position.X, dy = p.Y - cam.Position.Y;
                    if (dx * dx + dy * dy < r * r) items.Add(p);
                }
            if (items.Count == 0) { TrimLabelTextures(); return; }

            float fovf = cam.FieldOfViewFactor > 0 ? cam.FieldOfViewFactor : 1f;
            while (labelMarkers.Count < items.Count) labelMarkers.Add(new MapMarker());
            labelBatch.Clear();
            for (int i = 0; i < items.Count; i++)
            {
                var p = items[i];
                string text = (p.Name ?? "").Trim().ToUpperInvariant();
                if (text.Length == 0) continue;
                var world = new Vector3(p.X, p.Y, p.Z + p.Height);
                var rel = world - cam.Position;
                float depth = Vector3.Dot(rel, cam.ViewDirection);
                if (depth < 0.5f) continue; // behind the camera
                var tex = GetLabelTexture(device, text, p.Size, p == selected);
                if (tex == null) continue;
                var m = labelMarkers[i];
                m.Icon = tex.Icon;
                m.WorldPos = world;
                m.CamRelPos = rel;
                // the marker shader scales the quad by Distance: this makes one texel one screen pixel
                m.Distance = depth / fovf;
                labelBatch.Add(m);
            }
            TrimLabelTextures();
            if (labelBatch.Count == 0) return;
            labelBatch.Sort((a, b) => b.Distance.CompareTo(a.Distance)); // far first, for blending

            bool clip = renderer.markerdepthclip;
            renderer.markerdepthclip = !editing; // panel open: everything on top
            try { renderer.RenderMarkers(labelBatch); }
            finally { renderer.markerdepthclip = clip; }
        }

        private readonly List<MapMarker> nickBatch = new List<MapMarker>();
        private readonly List<MapMarker> nickMarkers = new List<MapMarker>();

        /// <summary>Ники участников над головами меток текущего кадра (поверх всего).</summary>
        private void RenderNicks(Renderer renderer, Device device)
        {
            var cam = renderer?.camera;
            var frame = curFrame;
            if (cam == null || frame == null) return;
            float fovf = cam.FieldOfViewFactor > 0 ? cam.FieldOfViewFactor : 1f;
            nickBatch.Clear();
            int i = 0;
            foreach (var e in frame)
            {
                if (e == null) continue;
                if (e.Kind != PlanElementKind.Player && e.Kind != PlanElementKind.Enemy) continue;
                if (e.CarId != 0) continue; // сидящие в машине — не подписываем
                var nick = (e.Nick ?? "").Trim();
                if (nick.Length == 0 || e.Points.Count == 0) continue;
                var world = e.Anchor + new Vector3(0, 0, 2.05f);
                var rel = world - cam.Position;
                float depth = Vector3.Dot(rel, cam.ViewDirection);
                if (depth < 0.5f) continue;
                var tex = GetLabelTexture(device, nick, 20f, false);
                if (tex == null) continue;
                while (nickMarkers.Count <= i) nickMarkers.Add(new MapMarker());
                var m = nickMarkers[i++];
                m.Icon = tex.Icon; m.WorldPos = world; m.CamRelPos = rel; m.Distance = depth / fovf;
                nickBatch.Add(m);
            }
            if (nickBatch.Count == 0) return;
            nickBatch.Sort((a, b) => b.Distance.CompareTo(a.Distance));
            bool clip = renderer.markerdepthclip;
            renderer.markerdepthclip = false; // ники поверх всего
            try { renderer.RenderMarkers(nickBatch); }
            finally { renderer.markerdepthclip = clip; }
        }

        private LabelTex GetLabelTexture(Device device, string text, float size, bool selected)
        {
            int px = Math.Max(6, Math.Min(96, (int)Math.Round(size)));
            string key = (selected ? "1|" : "0|") + px + "|" + text;
            if (labelTex.TryGetValue(key, out var t)) { t.Frame = labelFrame; return t; }
            try
            {
                t = CreateLabelTexture(device, text, px, selected);
            }
            catch { t = null; }
            if (t == null) return null;
            t.Frame = labelFrame;
            labelTex[key] = t;
            return t;
        }

        private static LabelTex CreateLabelTexture(Device device, string text, int px, bool selected)
        {
            if (labelFont == null)
            {
                try { labelFont = new FontFamily("Segoe UI"); }
                catch { labelFont = FontFamily.GenericSansSerif; }
            }
            using (var path = new GraphicsPath())
            {
                path.AddString(text, labelFont, (int)FontStyle.Bold, px, PointF.Empty, StringFormat.GenericTypographic);
                var b = path.GetBounds();
                if (b.Width <= 0 || b.Height <= 0) return null;
                float outline = Math.Max(3f, px * 0.2f);
                int pad = (int)Math.Ceiling(outline) + 2;
                int w = (int)Math.Ceiling(b.Width) + pad * 2;
                int h = (int)Math.Ceiling(b.Height) + pad * 2;
                using (var m = new System.Drawing.Drawing2D.Matrix()) { m.Translate(pad - b.X, pad - b.Y); path.Transform(m); }

                using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.Transparent);
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        using (var pen = new Pen(Color.FromArgb(235, 12, 13, 16), outline) { LineJoin = LineJoin.Round })
                            g.DrawPath(pen, path);
                        using (var fill = new SolidBrush(selected ? Color.FromArgb(255, 255, 214, 0) : Color.White))
                            g.FillPath(fill, path);
                    }
                    var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        var tex = new Texture2D(device, new Texture2DDescription
                        {
                            Width = w,
                            Height = h,
                            ArraySize = 1,
                            BindFlags = BindFlags.ShaderResource,
                            Usage = ResourceUsage.Immutable,
                            CpuAccessFlags = CpuAccessFlags.None,
                            Format = SharpDX.DXGI.Format.B8G8R8A8_UNorm, // GDI+ ARGB is BGRA in memory, straight alpha
                            MipLevels = 1,
                            OptionFlags = ResourceOptionFlags.None,
                            SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
                        }, new DataRectangle(data.Scan0, data.Stride));
                        var view = new ShaderResourceView(device, tex);
                        return new LabelTex { Tex = tex, View = view, Icon = new MapIcon(text, tex, view, w, h) };
                    }
                    finally { bmp.UnlockBits(data); }
                }
            }
        }

        /// <summary>Frees textures not used this frame (renamed / resized / deselected labels, other maps).</summary>
        private void TrimLabelTextures()
        {
            List<string> drop = null;
            foreach (var kv in labelTex)
                if (kv.Value.Frame != labelFrame) (drop ?? (drop = new List<string>())).Add(kv.Key);
            if (drop == null) return;
            foreach (var k in drop)
            {
                var t = labelTex[k];
                t.View?.Dispose();
                t.Tex?.Dispose();
                labelTex.Remove(k);
            }
        }

        private void FreeLabelTextures()
        {
            foreach (var t in labelTex.Values) { t.View?.Dispose(); t.Tex?.Dispose(); }
            labelTex.Clear();
        }
    }
}
