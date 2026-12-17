using System;
using System.Collections.Generic;
using System.IO;
using CodeWalker.GameFiles;
using CodeWalker.Rendering;
using SharpDX;

namespace CodeWalker.Planner
{
    /// <summary>
    /// Player-made capt marks from the Gucci Redux (circle, "1 POV", "3 POV", arrow, wheel).
    /// The original decal models and their placement ymap are shipped in Data\redux and
    /// drawn with the normal model renderer, so they look exactly as in the game.
    /// </summary>
    public class ReduxMarks
    {
        public static string Folder => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "redux");
        public const float DrawRange = 450f;

        // те же метки из других наборов: Data\miami\prostrel (прострелы), bans (запретки МСЛ), climbs (залазы)
        private readonly string folder;
        private readonly Func<bool> layer;
        private readonly float range;

        public ReduxMarks() : this(Folder, () => Layers.ReduxMarks, DrawRange) { }
        public ReduxMarks(string folder, Func<bool> layer, float range)
        {
            this.folder = folder; this.layer = layer; this.range = range;
        }
        public static ReduxMarks Miami(string sub, Func<bool> layer, float range) =>
            new ReduxMarks(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "miami", sub), layer, range);

        private readonly Dictionary<uint, Drawable> models = new Dictionary<uint, Drawable>();
        private readonly List<KeyValuePair<YmapEntityDef, Drawable>> marks = new List<KeyValuePair<YmapEntityDef, Drawable>>();
        private bool loaded;

        public bool Visible = true;
        public int Count => marks.Count;

        private static RpfResourceFileEntry Open(string path, out byte[] data)
        {
            data = File.ReadAllBytes(path);
            var entry = RpfFile.CreateResourceFileEntry(ref data, 0);
            entry.Name = Path.GetFileName(path);
            entry.NameLower = entry.Name.ToLowerInvariant();
            data = ResourceBuilder.Decompress(data);
            return entry;
        }

        private void Load()
        {
            loaded = true;
            try
            {
                if (!Directory.Exists(folder)) return;
                foreach (var f in Directory.GetFiles(folder, "*.ydr"))
                {
                    try
                    {
                        var entry = Open(f, out var data);
                        var ydr = new YdrFile();
                        ydr.Load(data, entry);
                        if (ydr.Drawable != null)
                            models[JenkHash.GenHash(Path.GetFileNameWithoutExtension(f).ToLowerInvariant())] = ydr.Drawable;
                    }
                    catch { }
                }
                foreach (var f in Directory.GetFiles(folder, "*.ymap"))
                {
                    try
                    {
                        var entry = Open(f, out var data);
                        var ymap = new YmapFile();
                        ymap.Load(data, entry);
                        if (ymap.AllEntities == null) continue;
                        foreach (var ent in ymap.AllEntities)
                        {
                            if (models.TryGetValue(ent._CEntityDef.archetypeName.Hash, out var d))
                                marks.Add(new KeyValuePair<YmapEntityDef, Drawable>(ent, d));
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        // запретки: сама форма модели, но своим цветом (полупрозрачный красный), а не шейдером игры
        private List<KeyValuePair<Vector3, Vector3[]>> meshes;
        private void BuildMeshes()
        {
            meshes = new List<KeyValuePair<Vector3, Vector3[]>>();
            foreach (var m in marks)
            {
                var ent = m.Key; var dr = m.Value as DrawableBase;
                var models = dr?.DrawableModels?.High;
                if (models == null) continue;
                var pts = new List<Vector3>();
                foreach (var mdl in models)
                {
                    if (mdl?.Geometries == null) continue;
                    foreach (var g in mdl.Geometries)
                    {
                        var vd = g?.VertexData; var ib = g?.IndexBuffer?.Indices;
                        if (vd == null || ib == null) continue;
                        for (int i = 0; i + 2 < ib.Length; i++)
                        {
                            if (i % 3 != 0) continue;
                            for (int k = 0; k < 3; k++)
                            {
                                var v = vd.GetVector3(ib[i + k], 0) * ent.Scale;
                                pts.Add(ent.Position + Vector3.Transform(v, ent.Orientation));
                            }
                        }
                    }
                }
                if (pts.Count > 0) meshes.Add(new KeyValuePair<Vector3, Vector3[]>(ent.Position, pts.ToArray()));
            }
        }

        /// <summary>Add the marks near the camera as flat-coloured triangles (no game shader).</summary>
        public void CollectTris(List<VertexTypePC> tris, Vector3 cam, uint col, float maxRange = 0f)
        {
            if (!Visible || !layer()) return;
            if (!loaded) Load();
            if (meshes == null) BuildMeshes();
            float rr = maxRange > 0f ? Math.Min(range, maxRange) : range;
            float r2 = rr * rr;
            foreach (var m in meshes)
            {
                if (Vector3.DistanceSquared(m.Key, cam) > r2) continue;
                var p = m.Value;
                for (int i = 0; i + 2 < p.Length; i += 3)
                {
                    tris.Add(new VertexTypePC { Position = p[i], Colour = col });
                    tris.Add(new VertexTypePC { Position = p[i + 1], Colour = col });
                    tris.Add(new VertexTypePC { Position = p[i + 2], Colour = col });
                }
            }
        }

        /// <summary>Точка внутри запретки: вертикаль через p пересекает модель (ставить сюда метки нельзя).</summary>
        public bool Hit(Vector3 p)
        {
            if (!loaded) Load();
            if (meshes == null) BuildMeshes();
            if (meshes == null) return false;
            foreach (var m in meshes)
            {
                float dx = m.Key.X - p.X, dy = m.Key.Y - p.Y;
                if (dx * dx + dy * dy > 250f * 250f) continue; // быстрый отбор по центру модели
                var a = m.Value;
                for (int i = 0; i + 2 < a.Length; i += 3)
                {
                    if (PointInTriXY(p.X, p.Y, a[i], a[i + 1], a[i + 2], out float z)
                        && z > p.Z - 5f && z < p.Z + 120f) // вертикаль через точку задевает пол/крышу запретки
                        return true;
                }
            }
            return false;
        }

        private static bool PointInTriXY(float px, float py, Vector3 a, Vector3 b, Vector3 c, out float z)
        {
            z = 0f;
            float d = (b.Y - c.Y) * (a.X - c.X) + (c.X - b.X) * (a.Y - c.Y);
            if (Math.Abs(d) < 1e-6f) return false;
            float u = ((b.Y - c.Y) * (px - c.X) + (c.X - b.X) * (py - c.Y)) / d;
            float v = ((c.Y - a.Y) * (px - c.X) + (a.X - c.X) * (py - c.Y)) / d;
            float w = 1f - u - v;
            if (u < 0f || v < 0f || w < 0f) return false;
            z = u * a.Z + v * b.Z + w * c.Z;
            return true;
        }

        /// <summary>Queue the marks near the camera. Called from the render thread.</summary>
        public void Render(Renderer renderer, Vector3 cam)
        {
            if (!Visible || !layer() || renderer == null) return;
            if (!loaded) Load();
            float r2 = range * range;
            foreach (var m in marks)
            {
                var ent = m.Key;
                float d2 = Vector3.DistanceSquared(ent.Position, cam);
                if (d2 > r2) continue;
                ent.Distance = (float)Math.Sqrt(d2);
                renderer.RenderDrawable(m.Value, null, ent);
            }
        }
    }
}
