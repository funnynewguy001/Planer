using System;
using System.Collections.Generic;
using System.Threading;
using CodeWalker.GameFiles;
using CodeWalker.Rendering;
using CodeWalker.Utils;
using CodeWalker.World;
using SharpDX;

namespace CodeWalker.Planner
{
    /// <summary>
    /// Real GTA ped models for plan players. One base ped is loaded in the background;
    /// for every colour a set of drawables with recoloured textures is built, so the whole
    /// model (clothes, skin, mask) takes the player's colour.
    /// </summary>
    public class PlayerModels
    {
        public const string BaseModel = "g_m_y_famca_01";
        public const float FeetToRoot = 1.0f; // ped root sits ~1 m above the feet

        private readonly GameFileCache gfc;
        private Ped basePed;
        private Weapon baseWeapon;
        private Vehicle baseCar;
        private float carLift;
        public const string CarModel = "schafter2";
        private readonly Dictionary<PlanElement, Vehicle> cars = new Dictionary<PlanElement, Vehicle>();
        private ClipMapEntry holdClip;
        public const string WeaponModel = "w_ar_carbinerifle";
        private const ushort WeaponBoneTag = 28422; // PH_R_Hand, the weapon grip point
        private static readonly string[][] HoldClips =
        {
            new[] { "weapons@rifle@hi", "idle" },
            new[] { "weapons@rifle@lo", "idle" },
            new[] { "move_weapon@rifle@generic", "idle" },
            new[] { "weapons@rifle@", "idle" },
        };
        private readonly Dictionary<PlanElement, Weapon> weapons = new Dictionary<PlanElement, Weapon>();
        private volatile bool loading;
        private volatile bool failed;

        private class ColourSet
        {
            public Drawable[] Drawables = new Drawable[12];
            public Texture[] Textures = new Texture[12];
        }

        private readonly Dictionary<uint, ColourSet> sets = new Dictionary<uint, ColourSet>();
        private readonly Dictionary<PlanElement, Ped> peds = new Dictionary<PlanElement, Ped>();
        private readonly HashSet<PlanElement> seen = new HashSet<PlanElement>();
        private readonly List<PlanElement> stale = new List<PlanElement>();

        public PlayerModels(GameFileCache gfc)
        {
            this.gfc = gfc;
        }

        public bool Ready => basePed != null;

        /// <summary>Called every frame from the render thread, after the game files are ready.</summary>
        public void EnsureLoading()
        {
            if (basePed != null || loading || failed || gfc == null || !gfc.IsInited) return;
            loading = true;
            var t = new Thread(() =>
            {
                try
                {
                    var p = new Ped();
                    p.Init(BaseModel, gfc);
                    if (p.Ymt == null) { failed = true; return; }
                    p.LoadDefaultComponents(gfc);
                    try
                    {
                        var w = new Weapon();
                        w.Init(WeaponModel, gfc);
                        if (w.Drawable != null) baseWeapon = w;
                    }
                    catch { }
                    try
                    {
                        var v = new Vehicle();
                        v.Init(CarModel, gfc);
                        var d = v.Yft?.Fragment?.Drawable;
                        if (d != null)
                        {
                            carLift = -d.BoundingBoxMin.Z;
                            baseCar = v;
                        }
                    }
                    catch { }
                    holdClip = FindHoldClip();
                    if (holdClip != null) p.AnimClip = holdClip;
                    basePed = p;
                }
                catch { failed = true; }
                finally { loading = false; }
            });
            t.IsBackground = true;
            t.Name = "Planner ped loader";
            t.Start();
        }

        /// <summary>Queue a ped for this player element. Returns false if models are not ready yet.</summary>
        public bool Render(Renderer renderer, PlanElement e)
        {
            var bp = basePed;
            if (bp == null) return false;

            var set = GetSet(e.Color);
            if (!peds.TryGetValue(e, out var ped))
            {
                ped = new Ped
                {
                    Name = bp.Name,
                    NameHash = bp.NameHash,
                    InitData = bp.InitData,
                    Ydd = bp.Ydd,
                    Ytd = bp.Ytd,
                    Yft = bp.Yft,
                    Ycd = bp.Ycd,
                    Yed = bp.Yed,
                    Ymt = bp.Ymt,
                    Skeleton = bp.Skeleton,
                    AnimClip = bp.AnimClip,
                    Expression = bp.Expression,
                };
                peds[e] = ped;
            }
            for (int i = 0; i < 12; i++)
            {
                ped.Drawables[i] = set.Drawables[i];
                ped.Textures[i] = set.Textures[i];
                ped.Clothes[i] = null;
                ped.Expressions[i] = bp.Expressions[i];
            }
            ped.Position = e.Anchor + new Vector3(0, 0, FeetToRoot);
            ped.Rotation = Quaternion.RotationAxis(Vector3.UnitZ, e.Yaw + (float)Math.PI); // model faces -Y
            ped.UpdateEntity();
            renderer.RenderPed(ped);
            RenderWeapon(renderer, e, ped);
            seen.Add(e);
            return true;
        }

        public bool RenderCar(Renderer renderer, PlanElement e)
        {
            var bc = baseCar;
            if (bc == null) return false;
            if (!cars.TryGetValue(e, out var v))
            {
                v = new Vehicle { Name = bc.Name, NameHash = bc.NameHash, ModelHash = bc.ModelHash, InitData = bc.InitData, Yft = bc.Yft };
                cars[e] = v;
            }
            v.Position = e.Anchor + new Vector3(0, 0, carLift);
            v.Rotation = Quaternion.RotationAxis(Vector3.UnitZ, e.Yaw);
            v.UpdateEntity();
            renderer.RenderVehicle(v);
            seen.Add(e);
            return true;
        }

        private void RenderWeapon(Renderer renderer, PlanElement e, Ped ped)
        {
            var bw = baseWeapon;
            var skel = ped.Skeleton;
            if (bw == null || skel?.BonesMap == null) return;
            if (!skel.BonesMap.TryGetValue(WeaponBoneTag, out var bone)) return;
            var m = bone.AnimTransform; // model space, animated (from the last frame)
            if (m.M44 == 0) return;     // not animated yet
            // same composition the skeleton uses (child * parent), then the ped's world placement
            var world = m * Matrix.AffineTransformation(1.0f, ped.Rotation, ped.Position);
            if (!world.Decompose(out _, out Quaternion wRot, out Vector3 wPos)) return;

            if (!weapons.TryGetValue(e, out var w))
            {
                w = new Weapon { Name = bw.Name, NameHash = bw.NameHash, ModelHash = bw.ModelHash, Ydr = bw.Ydr, Drawable = bw.Drawable };
                weapons[e] = w;
            }
            w.Position = wPos;
            w.Rotation = wRot;
            w.UpdateEntity();
            renderer.RenderWeapon(w);
        }

        private ClipMapEntry FindHoldClip()
        {
            // collect rifle animation dictionaries the game actually has
            var names = new List<string>();
            try
            {
                foreach (var rpf in gfc.AllRpfs)
                {
                    if (rpf?.AllEntries == null) continue;
                    foreach (var en in rpf.AllEntries)
                    {
                        var n = en.NameLower;
                        if (n != null && n.EndsWith(".ycd") && n.Contains("rifle")) names.Add(n.Substring(0, n.Length - 4));
                    }
                }
            }
            catch { }
            try { System.IO.File.WriteAllLines(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "planner_rifle_anims.txt"), names); } catch { }

            var order = new List<string>();
            foreach (var c in HoldClips) order.Add(c[0]);
            foreach (var pref in new[] { "weapons@rifle@lo@carbine", "weapons@rifle@hi@carbine", "weapons@rifle@lo", "weapons@rifle@hi", "move_weapon@rifle", "weapons@rifle" })
                foreach (var n in names) if (n.StartsWith(pref) && !order.Contains(n)) order.Add(n);

            var log = new List<string>();
            foreach (var dict in order)
            {
                try
                {
                    var hash = JenkHash.GenHash(dict);
                    var ycd = gfc.GetYcd(hash);
                    int waited = 0;
                    while (ycd != null && !ycd.Loaded && waited < 3000)
                    {
                        Thread.Sleep(5); waited += 5;
                        ycd = gfc.GetYcd(hash);
                    }
                    if (ycd?.ClipMap == null) continue;
                    if (ycd.ClipMap.TryGetValue(JenkHash.GenHash("idle"), out var cme) && cme != null)
                    {
                        log.Add("USED " + dict + " idle");
                        WriteLog(log);
                        return cme;
                    }
                    log.Add(dict + ": no idle clip");
                }
                catch { }
            }
            WriteLog(log);
            return null;
        }

        private static void WriteLog(List<string> log)
        {
            try { System.IO.File.WriteAllLines(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "planner_rifle_pick.txt"), log); } catch { }
        }

        /// <summary>Forget peds of elements that were not drawn this frame.</summary>
        public void EndFrame()
        {
            stale.Clear();
            foreach (var k in peds.Keys) if (!seen.Contains(k)) stale.Add(k);
            foreach (var k in cars.Keys) if (!seen.Contains(k)) stale.Add(k);
            foreach (var k in stale) { peds.Remove(k); weapons.Remove(k); cars.Remove(k); }
            seen.Clear();
        }

        private ColourSet GetSet(uint colour)
        {
            if (sets.TryGetValue(colour, out var s)) return s;
            s = new ColourSet();
            var bp = basePed;
            for (int i = 0; i < 12; i++)
            {
                var d = bp.Drawables[i];
                if (d == null) continue;
                s.Drawables[i] = d.ShallowCopy() as Drawable; // own renderable per colour
                s.Textures[i] = Recolour(bp.Textures[i], colour);
            }
            sets[colour] = s;
            return s;
        }

        private static Texture Recolour(Texture src, uint abgr)
        {
            if (src == null) return null;
            try
            {
                int mip = (src.Width > 512 || src.Height > 512) ? 1 : 0;
                if (mip >= src.Levels) mip = 0;
                int w = Math.Max(1, src.Width >> mip);
                int h = Math.Max(1, src.Height >> mip);
                byte[] px = DDSIO.GetPixels(src, mip);
                if (px == null || px.Length < w * h * 4) return src;

                float cr = (abgr & 0xFF) / 255f;
                float cg = ((abgr >> 8) & 0xFF) / 255f;
                float cb = ((abgr >> 16) & 0xFF) / 255f;
                var outPx = new byte[w * h * 4];
                for (int i = 0; i < w * h * 4; i += 4)
                {
                    float lum = (0.299f * px[i] + 0.587f * px[i + 1] + 0.114f * px[i + 2]) / 255f;
                    float k = 0.30f + 1.05f * lum; // keep folds and shading visible
                    outPx[i] = Clamp(cr * k);
                    outPx[i + 1] = Clamp(cg * k);
                    outPx[i + 2] = Clamp(cb * k);
                    outPx[i + 3] = px[i + 3];
                }

                var t = new Texture
                {
                    Name = src.Name + "_plan_" + abgr.ToString("X8"),
                    Width = (ushort)w,
                    Height = (ushort)h,
                    Depth = 1,
                    Levels = 1,
                    Format = TextureFormat.D3DFMT_A8B8G8R8,
                    Stride = (ushort)(w * 4),
                    Data = new TextureData { FullData = outPx },
                };
                t.NameHash = JenkHash.GenHash(t.Name.ToLowerInvariant());
                return t;
            }
            catch
            {
                return src;
            }
        }

        private static byte Clamp(float v)
        {
            int i = (int)(v * 255f + 0.5f);
            return (byte)(i < 0 ? 0 : i > 255 ? 255 : i);
        }
    }
}
