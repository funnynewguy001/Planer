using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows.Forms;
using CodeWalker.Rendering;
using SharpDX;

namespace CodeWalker.Planner
{
    /// <summary>What a built-in zone shape means and how it is drawn.</summary>
    public enum ZoneKind
    {
        Area = 0,      // MSL sub-zone / capt zone: coloured outline + light fill
        Border = 1,    // neighbouring territory: black outline
        Forbidden = 2, // запретка: red translucent volume
        Shoot = 3,     // прострел: blue translucent volume
        Climb = 4,     // залаз: arrow along the points
        CaptCircle = 5, // capt zone: light-blue ring on the ground + fading wall; points[0] = centre
        Spawn = 6,      // спавн машины: points[0] — место, points[1] (если есть) — куда смотрит капот
    }

    [DataContract]
    public class Zone
    {
        [DataMember(Name = "name")] public string Name = "";
        [DataMember(Name = "kind")] public ZoneKind Kind;
        [DataMember(Name = "color")] public uint Color = 0xFF1ED2FF; // ABGR
        [DataMember(Name = "height")] public float Height = 6f;     // volumes only, metres
        [DataMember(Name = "points")] public List<PlanPoint> Points = new List<PlanPoint>();
        [DataMember(Name = "radius", EmitDefaultValue = false)] public float Radius;

        // ring ground heights, filled lazily from the collision mesh (not saved)
        [IgnoreDataMember] internal float[] RingZ;
        [IgnoreDataMember] internal bool[] RingOk;
    }

    [DataContract]
    public class ZoneMap
    {
        [DataMember(Name = "mode")] public string Mode = "";
        [DataMember(Name = "map")] public string Map = "";
        [DataMember(Name = "zones")] public List<Zone> Zones = new List<Zone>();
    }

    /// <summary>Built-in zone file shipped next to the program: Data\zones.json.</summary>
    [DataContract]
    public class ZoneFile
    {
        [DataMember(Name = "format")] public int Format = 1;
        [DataMember(Name = "maps")] public List<ZoneMap> Maps = new List<ZoneMap>();

        public static string DefaultPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "zones.json");

        public ZoneMap Get(string mode, string map, bool create)
        {
            foreach (var m in Maps) if (m.Mode == mode && m.Map == map) return m;
            if (!create) return null;
            var n = new ZoneMap { Mode = mode, Map = map };
            Maps.Add(n);
            return n;
        }

        public static ZoneFile Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return new ZoneFile();
                using (var fs = File.OpenRead(path))
                    return (ZoneFile)new DataContractJsonSerializer(typeof(ZoneFile)).ReadObject(fs) ?? new ZoneFile();
            }
            catch { return new ZoneFile(); }
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = path + ".tmp";
            using (var fs = File.Create(tmp))
            using (var w = JsonReaderWriterFactory.CreateJsonWriter(fs, System.Text.Encoding.UTF8, true, true, "  "))
                new DataContractJsonSerializer(typeof(ZoneFile)).WriteObject(w, this);
            if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
        }
    }

    public partial class PlanController
    {
        /// <summary>Ground height at (x,y), or null where the collision is not loaded yet. Set by the world view; render thread only.</summary>
        public Func<float, float, float?> GroundAt;
        private const int CaptSegs = 180;

        public ZoneFile Zones = ZoneFile.Load(ZoneFile.DefaultPath);
        public string ActiveMode = "";
        public string ActiveMap = "";
        public bool ZoneEdit;                        // hidden editor, Ctrl+Shift+E
        public ZoneKind ZoneDraftKind = ZoneKind.Area;
        private Zone zoneDraft;

        public ZoneMap ActiveZones => string.IsNullOrEmpty(ActiveMap) ? null : Zones.Get(ActiveMode, ActiveMap, false);

        public void SetActiveMap(string mode, string map)
        {
            lock (SyncRoot) { ActiveMode = mode ?? ""; ActiveMap = map ?? ""; zoneDraft = null; }
            RaiseChanged();
        }

        public void ToggleZoneEdit()
        {
            lock (SyncRoot)
            {
                ZoneEdit = !ZoneEdit;
                zoneDraft = null;
                Tool = ZoneEdit ? PlanTool.ZoneDraw : PlanTool.Camera;
            }
            RaiseChanged();
        }

        /// <summary>Zone tool: each click adds a corner. Returns true when it handled the click.</summary>
        private bool ZoneMouseDown()
        {
            if (Tool != PlanTool.ZoneDraw) return false;
            if (!hoverHit) return true;
            if (string.IsNullOrEmpty(ActiveMap)) return true;
            if (zoneDraft == null)
                zoneDraft = new Zone { Kind = ZoneDraftKind, Color = ZoneDraftKind == ZoneKind.Border ? 0xFF000000 : CurrentColor };
            zoneDraft.Points.Add(new PlanPoint(hoverPos));
            if (zoneDraft.Kind == ZoneKind.Spawn && zoneDraft.Points.Count >= 2) CommitZone(); // второй щелчок — направление, спавн готов
            return true;
        }

        /// <summary>Ctrl+Shift+E toggles the editor; Enter closes a zone, Backspace drops the last corner, Esc drops the zone.</summary>
        private bool ZoneKeyDown(Keys key, bool ctrl)
        {
            bool shift = (Control.ModifierKeys & Keys.Shift) != 0;
            if (ctrl && shift && key == Keys.E) { ToggleZoneEdit(); return true; }
            if (Tool != PlanTool.ZoneDraw) return false;
            if (!ctrl && key >= Keys.F1 && key <= Keys.F5) { ZoneDraftKind = (ZoneKind)(key - Keys.F1); RaiseChanged(); return true; }
            if (!ctrl && key == Keys.F6) { ZoneDraftKind = ZoneKind.Spawn; RaiseChanged(); return true; }
            lock (SyncRoot)
            {
                if (zoneDraft == null) return false;
                if (key == Keys.Back)
                {
                    zoneDraft.Points.RemoveAt(zoneDraft.Points.Count - 1);
                    if (zoneDraft.Points.Count == 0) zoneDraft = null;
                    return true;
                }
                if (key == Keys.Escape) { zoneDraft = null; return true; }
                if (key != Keys.Enter) return false;
            }
            CommitZone();
            return true;
        }

        public void CommitZone()
        {
            lock (SyncRoot)
            {
                var z = zoneDraft;
                zoneDraft = null;
                if (z == null || string.IsNullOrEmpty(ActiveMap)) return;
                int need = z.Kind == ZoneKind.Spawn ? 1 : z.Kind == ZoneKind.Climb ? 2 : 3;
                if (z.Points.Count < need) return;
                Zones.Get(ActiveMode, ActiveMap, true).Zones.Add(z);
                SaveZones();
            }
            RaiseChanged();
        }

        /// <summary>In the zone editor the eraser removes built-in zones too.</summary>
        private void EraseZonesAt(Vector3 p)
        {
            var zm = ActiveZones;
            if (zm == null) return;
            var p2 = new Vector2(p.X, p.Y);
            int removed = zm.Zones.RemoveAll(z =>
            {
                int n = z.Points.Count;
                if (z.Kind == ZoneKind.Spawn)
                    return n > 0 && Vector2.Distance(new Vector2(z.Points[0].X, z.Points[0].Y), p2) < EraserRadius + 1.5f;
                int segs = z.Kind == ZoneKind.Climb ? n - 1 : n;
                for (int i = 0; i < segs; i++)
                    if (DistToSegment(p2, z.Points[i], z.Points[(i + 1) % n]) < EraserRadius) return true;
                return false;
            });
            if (removed > 0) SaveZones();
        }

        public void SaveZones()
        {
            try { Zones.Save(ZoneFile.DefaultPath); } catch { }
        }

        private void RenderZones(List<VertexTypePC> lines, List<VertexTypePC> tris)
        {
            var zm = ActiveZones;
            if (zm != null) foreach (var z in zm.Zones) RenderZone(z, lines, tris, false);
            // marks shared by every map (redux climb spots): shown whenever any map is chosen
            var shared = string.IsNullOrEmpty(ActiveMap) ? null : Zones.Get("*", "*", false);
            if (shared != null && shared != zm) foreach (var z in shared.Zones) RenderZone(z, lines, tris, false);
            if (zoneDraft != null)
            {
                RenderZone(zoneDraft, lines, tris, true);
                if (hoverHit && zoneDraft.Points.Count > 0)
                    Ribbon(tris, lines, zoneDraft.Points[zoneDraft.Points.Count - 1].ToVector3() + new Vector3(0, 0, Lift),
                        hoverPos + new Vector3(0, 0, Lift), 2f, 0xFFFFFFFF);
            }
        }

        private static Vector3 Centroid(List<PlanPoint> pts)
        {
            var c = Vector3.Zero;
            foreach (var p in pts) c += p.ToVector3();
            return c / Math.Max(1, pts.Count);
        }

        private void RenderZone(Zone z, List<VertexTypePC> lines, List<VertexTypePC> tris, bool open)
        {
            int n = z.Points.Count;
            if (n == 0) return;
            if (!open && !Layers.ShowZone(z.Kind, ActiveMode)) return; // Настройки → Слои
            var lift = new Vector3(0, 0, Lift + 0.05f);
            int segs = open ? n - 1 : n;
            switch (z.Kind)
            {
                case ZoneKind.Area:
                case ZoneKind.Border:
                {
                    float w = z.Kind == ZoneKind.Border ? 3f : 4f;
                    for (int i = 0; i < segs; i++)
                        Ribbon(tris, lines, z.Points[i].ToVector3() + lift, z.Points[(i + 1) % n].ToVector3() + lift, w, z.Color);
                    // outline only: the inside of a zone stays clear
                    break;
                }
                case ZoneKind.Forbidden:
                case ZoneKind.Shoot:
                {
                    uint col = z.Kind == ZoneKind.Forbidden ? 0xFF3A3AE8u : 0xFFF09040u;
                    uint fill = (col & 0x00FFFFFF) | 0x55000000;
                    var up = new Vector3(0, 0, Math.Max(0.5f, z.Height));
                    for (int i = 0; i < segs; i++)
                    {
                        var a = z.Points[i].ToVector3();
                        var b = z.Points[(i + 1) % n].ToVector3();
                        Tri(tris, a, b, b + up, fill);
                        Tri(tris, a, b + up, a + up, fill);
                        Line(lines, a + up, b + up, col);
                    }
                    if (!open && n >= 3)
                    {
                        var c = Centroid(z.Points) + up;
                        for (int i = 0; i < n; i++)
                            Tri(tris, c, z.Points[i].ToVector3() + up, z.Points[(i + 1) % n].ToVector3() + up, fill);
                    }
                    break;
                }
                case ZoneKind.CaptCircle:
                    RenderCaptCircle(z, lines, tris);
                    break;
                case ZoneKind.Spawn:
                {
                    // зелёный прямоугольник машины и стрелка капота
                    uint col = 0xFF50D25Au;
                    var c = z.Points[0].ToVector3() + lift;
                    float yaw = SpawnYaw(z);
                    var f = CarForward(yaw); var r = CarRight(yaw);
                    var p0 = c + f * 2.4f + r; var p1 = c + f * 2.4f - r; var p2 = c - f * 2.4f - r; var p3 = c - f * 2.4f + r;
                    Ribbon(tris, lines, p0, p1, 3f, col); Ribbon(tris, lines, p1, p2, 3f, col);
                    Ribbon(tris, lines, p2, p3, 3f, col); Ribbon(tris, lines, p3, p0, 3f, col);
                    Ribbon(tris, lines, c, c + f * 3.6f, 3f, col);
                    Ribbon(tris, lines, c + f * 3.6f, c + f * 2.8f + r * 0.6f, 3f, col);
                    Ribbon(tris, lines, c + f * 3.6f, c + f * 2.8f - r * 0.6f, 3f, col);
                    break;
                }
                case ZoneKind.Climb:
                {
                    uint col = 0xFF00E5FFu; // yellow
                    if (n == 1 && !open)
                    {
                        // single climb spot: vertical arrow from the base up to the top of the climb
                        var a = z.Points[0].ToVector3();
                        var t = a + new Vector3(0, 0, Math.Max(1.5f, z.Height));
                        Ribbon(tris, lines, a, t, 5f, col);
                        float h = Math.Max(0.6f, 14f * PixelToWorld(t));
                        Ribbon(tris, lines, t, t + new Vector3(h * 0.6f, 0, -h), 5f, col);
                        Ribbon(tris, lines, t, t + new Vector3(-h * 0.6f, 0, -h), 5f, col);
                        Ribbon(tris, lines, t, t + new Vector3(0, h * 0.6f, -h), 5f, col);
                        Ribbon(tris, lines, t, t + new Vector3(0, -h * 0.6f, -h), 5f, col);
                        break;
                    }
                    for (int i = 0; i + 1 < n; i++)
                        Ribbon(tris, lines, z.Points[i].ToVector3() + lift, z.Points[i + 1].ToVector3() + lift, 5f, col);
                    if (n >= 2 && !open)
                    {
                        var b = z.Points[n - 1].ToVector3() + lift;
                        var d = b - (z.Points[n - 2].ToVector3() + lift); d.Z = 0;
                        if (d.LengthSquared() > 1e-4f)
                        {
                            d.Normalize();
                            var side = new Vector3(-d.Y, d.X, 0);
                            float head = Math.Max(0.8f, 18f * PixelToWorld(b));
                            Ribbon(tris, lines, b, b - d * head + side * head * 0.6f, 5f, col);
                            Ribbon(tris, lines, b, b - d * head - side * head * 0.6f, 5f, col);
                        }
                    }
                    break;
                }
            }
        }

        private static float SpawnYaw(Zone z) =>
            z.Points.Count >= 2 ? YawFromTo(z.Points[0].ToVector3(), z.Points[1].ToVector3()) : 0f;

        /// <summary>Ближайший свободный спавн карты (на нём нет машины этого этапа), или null.</summary>
        private Zone FreeSpawnNear(Vector3 p)
        {
            var zm = ActiveZones;
            if (zm == null) return null;
            Zone best = null; float bestD = float.MaxValue;
            foreach (var z in zm.Zones)
            {
                if (z.Kind != ZoneKind.Spawn || z.Points.Count == 0) continue;
                var s = z.Points[0].ToVector3();
                bool taken = false;
                foreach (var e in Stage.Elements)
                    if (e.Kind == PlanElementKind.Car && Vector2.Distance(new Vector2(e.Anchor.X, e.Anchor.Y), new Vector2(s.X, s.Y)) < 3f) { taken = true; break; }
                if (taken) continue;
                float d = Vector2.Distance(new Vector2(s.X, s.Y), new Vector2(p.X, p.Y));
                if (d < bestD) { bestD = d; best = z; }
            }
            return best;
        }

        /// <summary>Точка внутри запретки этой карты: туда нельзя ставить метки.</summary>
        private bool InForbidden(Vector3 p)
        {
            if (MiamiBans != null && MiamiBans.Hit(p)) return true; // красные модели Miami (их в zones.json нет)
            var zm = ActiveZones;
            if (zm == null) return false;
            foreach (var z in zm.Zones)
            {
                if (z.Kind != ZoneKind.Forbidden || z.Points.Count < 3) continue;
                float zmin = float.MaxValue;
                foreach (var q in z.Points) zmin = Math.Min(zmin, q.Z);
                if (p.Z < zmin - 1f || p.Z > zmin + Math.Max(0.5f, z.Height) + 1f) continue;
                bool inside = false;
                for (int i = 0, j = z.Points.Count - 1; i < z.Points.Count; j = i++)
                {
                    var a = z.Points[i]; var b = z.Points[j];
                    if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
                }
                if (inside) return true;
            }
            return false;
        }

        private int ringProbeBudget;

        /// <summary>Capt zone like the original: a light-blue line lying on the terrain and a light wall fading upwards.</summary>
        private void RenderCaptCircle(Zone z, List<VertexTypePC> lines, List<VertexTypePC> tris)
        {
            if (z.Points.Count == 0 || z.Radius <= 0) return;
            var c = z.Points[0].ToVector3();
            int n = CaptSegs;
            if (z.RingZ == null || z.RingZ.Length != n)
            {
                z.RingZ = new float[n]; z.RingOk = new bool[n];
                for (int i = 0; i < n; i++) z.RingZ[i] = c.Z;
            }
            var pts = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                double a = i * 2 * Math.PI / n;
                float x = c.X + z.Radius * (float)Math.Cos(a), y = c.Y + z.Radius * (float)Math.Sin(a);
                if (!z.RingOk[i] && GroundAt != null && ringProbeBudget > 0)
                {
                    ringProbeBudget--;
                    var g = GroundAt(x, y);
                    if (g.HasValue) { z.RingZ[i] = g.Value; z.RingOk[i] = true; }
                }
                pts[i] = new Vector3(x, y, z.RingZ[i] + 0.3f);
            }
            uint col = z.Color;
            uint baseA = (col & 0x00FFFFFF) | 0x70000000;
            uint topA = col & 0x00FFFFFF;
            float h = z.Height > 0 ? z.Height : 40f;
            var up = new Vector3(0, 0, h);
            for (int i = 0; i < n; i++)
            {
                var a = pts[i]; var b = pts[(i + 1) % n];
                Ribbon(tris, lines, a, b, 4f, col);
                GradTri(tris, a, b, b + up, baseA, baseA, topA);
                GradTri(tris, a, b + up, a + up, baseA, topA, topA);
            }
        }

        private static void GradTri(List<VertexTypePC> tris, Vector3 a, Vector3 b, Vector3 c, uint ca, uint cb, uint cc)
        {
            tris.Add(new VertexTypePC { Position = a, Colour = ca });
            tris.Add(new VertexTypePC { Position = b, Colour = cb });
            tris.Add(new VertexTypePC { Position = c, Colour = cc });
            tris.Add(new VertexTypePC { Position = a, Colour = ca });
            tris.Add(new VertexTypePC { Position = c, Colour = cc });
            tris.Add(new VertexTypePC { Position = b, Colour = cb });
        }
    }
}
