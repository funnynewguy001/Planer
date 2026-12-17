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
