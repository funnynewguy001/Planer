using System;
using System.Collections.Generic;
using CodeWalker.GameFiles;
using CodeWalker.World;
using SharpDX;

namespace CodeWalker.Planner
{
    /// <summary>
    /// Поиск пешего пути по навигационной сетке игры (navmesh, файлы .ynv) — той же, по которой ходят NPC.
    /// В ней уже учтены стены, арки, проходы во дворы и лестницы, поэтому человечек обходит дома, а не бежит сквозь них.
    /// </summary>
    public static class NavWalk
    {
        public static Space Space;           // задаёт WorldForm, когда мир загружен
        public static GameFileCache Cache;

        private const int MaxExpanded = 30000;
        private const float MaxStraight = 600f;

        private struct Node { public YnvPoly Poly; public int Parent; public int EdgeIndex; public float G; }

        /// <summary>
        /// Путь от a до b по навмешу (включая a и b). null и pending=true — нужные куски сетки ещё грузятся, спросить позже;
        /// null и pending=false — пути нет (не на сетке, слишком далеко, слишком большой крюк).
        /// </summary>
        public static List<Vector3> Find(Vector3 a, Vector3 b, out bool pending)
        {
            pending = false;
            var space = Space;
            if (space == null || Cache == null || !space.Inited || space.NavGrid == null) return null;
            var flat = b - a; flat.Z = 0;
            if (flat.Length() > MaxStraight) return null;

            var loaded = new Dictionary<int, YnvFile>();
            var pa = FindPoly(space, a, loaded, ref pending);
            var pb = FindPoly(space, b, loaded, ref pending);
            if (pa == null || pb == null) return null;
            if (pa == pb) return new List<Vector3> { a, b };

            // A* по полигонам
            var nodes = new List<Node> { new Node { Poly = pa, Parent = -1, EdgeIndex = -1, G = 0 } };
            var best = new Dictionary<long, int> { { Key(pa), 0 } };
            var closed = new HashSet<long>();
            var open = new SortedSet<(float f, int id)>();
            open.Add((Vector3.Distance(pa.Position, b), 0));
            int found = -1;
            while (open.Count > 0 && closed.Count < MaxExpanded)
            {
                var top = open.Min; open.Remove(top);
                var n = nodes[top.id];
                long k = Key(n.Poly);
                if (!closed.Add(k)) continue;
                if (n.Poly == pb) { found = top.id; break; }
                var edges = n.Poly.Edges; var verts = n.Poly.Vertices;
                if (edges == null || verts == null) continue;
                for (int i = 0; i < edges.Length && i < verts.Length; i++)
                {
                    var e = edges[i];
                    if (e == null || e.PolyID1 == 0x3FFF || e.AreaID1 == 0x3FFF) continue;
                    if (e.Poly1Unk2 != 0) continue; // переход-залаз/спрыгивание (через забор, стену) — пешком так не пройти
                    var ynv = GetYnv(space, (int)e.AreaID1, loaded, ref pending);
                    if (ynv == null || ynv.Polys == null || e.PolyID1 >= ynv.Polys.Count) continue;
                    var np = ynv.Polys[(int)e.PolyID1];
                    if (np == n.Poly || np.B07_IsWater) continue;
                    long nk = Key(np);
                    if (closed.Contains(nk)) continue;
                    var mid = (verts[i] + verts[(i + 1) % verts.Length]) * 0.5f;
                    float g = n.G + Vector3.Distance(n.Poly.Position, mid) + Vector3.Distance(mid, np.Position);
                    if (best.TryGetValue(nk, out int old) && nodes[old].G <= g) continue;
                    nodes.Add(new Node { Poly = np, Parent = top.id, EdgeIndex = i, G = g });
                    best[nk] = nodes.Count - 1;
                    open.Add((g + Vector3.Distance(np.Position, b), nodes.Count - 1));
                }
            }
            if (found < 0) return null; // pending уже выставлен, если упёрлись в незагруженное

            // проходы (порталы) от начала к концу
            var chain = new List<int>();
            for (int id = found; id >= 0; id = nodes[id].Parent) chain.Add(id);
            chain.Reverse();
            var lefts = new List<Vector3> { a }; var rights = new List<Vector3> { a };
            for (int c = 1; c < chain.Count; c++)
            {
                var prev = nodes[chain[c - 1]].Poly; var cur = nodes[chain[c]];
                var v = prev.Vertices;
                var v0 = v[cur.EdgeIndex]; var v1 = v[(cur.EdgeIndex + 1) % v.Length];
                var dir = cur.Poly.Position - prev.Position;
                var mid = (v0 + v1) * 0.5f;
                if (Cross(dir, v0 - mid) > 0) { lefts.Add(v0); rights.Add(v1); } else { lefts.Add(v1); rights.Add(v0); }
            }
            lefts.Add(b); rights.Add(b);
            var path = Funnel(lefts, rights);

            // крюк в разы длиннее прямой — скорее всего человек имел в виду другое (залез/перепрыгнул), не навязываем
            float len = 0; for (int i = 0; i + 1 < path.Count; i++) len += Vector3.Distance(path[i], path[i + 1]);
            float straight = Vector3.Distance(a, b);
            if (len > Math.Max(straight * 3f, straight + 80f)) return null;
            return path;
        }

        private static long Key(YnvPoly p) => ((long)(p.Ynv?.AreaID ?? p.AreaID) << 20) | (uint)p.Index;

        private static float Cross(Vector3 u, Vector3 v) => u.X * v.Y - u.Y * v.X;
        private static float Area(Vector3 a, Vector3 b, Vector3 c) => Cross(b - a, c - a);
        private static bool Same(Vector3 a, Vector3 b) => Math.Abs(a.X - b.X) < 1e-3f && Math.Abs(a.Y - b.Y) < 1e-3f;

        /// <summary>«Воронка»: самый короткий путь через цепочку проходов, срезая углы.</summary>
        internal static List<Vector3> Funnel(List<Vector3> lefts, List<Vector3> rights)
        {
            var path = new List<Vector3> { lefts[0] };
            Vector3 apex = lefts[0], left = lefts[0], right = rights[0];
            int apexI = 0, leftI = 0, rightI = 0;
            for (int i = 1; i < lefts.Count; i++)
            {
                var L = lefts[i]; var R = rights[i];
                if (Area(apex, right, R) >= 0)
                {
                    if (Same(apex, right) || Area(apex, left, R) < 0) { right = R; rightI = i; }
                    else
                    {
                        if (!Same(path[path.Count - 1], left)) path.Add(left);
                        apex = left; apexI = leftI; right = left = apex; rightI = leftI = apexI;
                        i = apexI; continue;
                    }
                }
                if (Area(apex, left, L) <= 0)
                {
                    if (Same(apex, left) || Area(apex, right, L) > 0) { left = L; leftI = i; }
                    else
                    {
                        if (!Same(path[path.Count - 1], right)) path.Add(right);
                        apex = right; apexI = rightI; right = left = apex; rightI = leftI = apexI;
                        i = apexI; continue;
                    }
                }
            }
            var end = lefts[lefts.Count - 1];
            if (!Same(path[path.Count - 1], end) || Math.Abs(path[path.Count - 1].Z - end.Z) > 0.01f) path.Add(end);
            return path;
        }

        private static YnvFile GetYnv(Space space, int area, Dictionary<int, YnvFile> loaded, ref bool pending)
        {
            if (loaded.TryGetValue(area, out var y)) return y;
            y = null;
            var cell = space.NavGrid.GetCell(area);
            var hash = cell?.YnvEntry?.ShortNameHash ?? 0;
            if (hash != 0)
            {
                var f = Cache.GetYnv(hash); // при первом обращении ставит файл в очередь загрузки
                if (f != null && f.Loaded) y = f; else pending = true;
            }
            loaded[area] = y;
            return y;
        }

        /// <summary>Полигон сетки под точкой (по высоте не дальше 2,5 м), иначе ближайший в 3 м.</summary>
        private static YnvPoly FindPoly(Space space, Vector3 p, Dictionary<int, YnvFile> loaded, ref bool pending)
        {
            // своя клетка сетки и соседние, если точка у границы клетки (до 3 м)
            var ids = new List<int>();
            foreach (var off in new[] { Vector3.Zero, new Vector3(3, 0, 0), new Vector3(-3, 0, 0), new Vector3(0, 3, 0), new Vector3(0, -3, 0) })
            {
                var c = space.NavGrid.GetCell(p + off);
                if (c != null && !ids.Contains(c.ID)) ids.Add(c.ID);
            }
            YnvPoly best = null; float bestD = float.MaxValue;
            YnvPoly near = null; float nearD = 3f;
            foreach (var id in ids)
            {
                var ynv = GetYnv(space, id, loaded, ref pending);
                if (ynv?.Polys == null) continue;
                foreach (var poly in ynv.Polys)
                {
                    var v = poly.Vertices;
                    if (v == null || v.Length < 3 || poly.B07_IsWater) continue;
                    float dz = Math.Abs(poly.Position.Z - p.Z);
                    if (dz > 4f) continue; // центр большого наклонного полигона может быть выше/ниже точки
                    if (Inside(v, p)) { if (dz < bestD) { bestD = dz; best = poly; } }
                    else
                    {
                        float d = EdgeDistance(v, p); // до края полигона, а не до центра — дороги бывают огромными
                        if (d < nearD) { nearD = d; near = poly; }
                    }
                }
            }
            return best ?? near;
        }

        private static float EdgeDistance(Vector3[] v, Vector3 p)
        {
            float best = float.MaxValue;
            var q = new Vector2(p.X, p.Y);
            for (int i = 0, j = v.Length - 1; i < v.Length; j = i++)
            {
                var a = new Vector2(v[j].X, v[j].Y); var b = new Vector2(v[i].X, v[i].Y);
                var ab = b - a; float len2 = ab.LengthSquared();
                float t = len2 > 1e-6f ? Math.Max(0, Math.Min(1, Vector2.Dot(q - a, ab) / len2)) : 0;
                best = Math.Min(best, Vector2.Distance(q, a + ab * t));
            }
            return best;
        }

        private static bool Inside(Vector3[] v, Vector3 p)
        {
            bool c = false;
            for (int i = 0, j = v.Length - 1; i < v.Length; j = i++)
                if ((v[i].Y > p.Y) != (v[j].Y > p.Y) &&
                    p.X < (v[j].X - v[i].X) * (p.Y - v[i].Y) / (v[j].Y - v[i].Y) + v[i].X) c = !c;
            return c;
        }
    }
}
