using System;
using System.Collections.Generic;
using System.Windows.Forms;
using CodeWalker.Rendering;
using SharpDX;

namespace CodeWalker.Planner
{
    /// <summary>
    /// Машины: путь точками (щелчок по машине инструментом «Машина», Enter — готово)
    /// и посадка меток (метку на машину — сесть, с машины — выйти; инструментом «Игрок» щелчок по машине — посадить).
    /// </summary>
    public partial class PlanController
    {
        public const int CarSeats = 4;
        private const float CarPickRadius = 3f;

        // машина, которой сейчас рисуют путь
        private PlanElement pathCar;
        public bool EditingCarPath { get { lock (SyncRoot) return pathCar != null; } }

        // Сиденья в осях машины: x — вправо, y — вперёд (водитель слева спереди).
        private static readonly Vector2[] SeatOffsets =
        {
            new Vector2(-0.45f, 0.25f), new Vector2(0.45f, 0.25f),
            new Vector2(-0.45f, -0.75f), new Vector2(0.45f, -0.75f),
        };
        private const float SeatHeight = 1.55f; // метка над крышей

        private static Vector3 CarForward(float yaw) => new Vector3(-(float)Math.Sin(yaw), (float)Math.Cos(yaw), 0);
        private static Vector3 CarRight(float yaw) { var f = CarForward(yaw); return new Vector3(f.Y, -f.X, 0); }

        private static Vector3 SeatPosition(PlanElement car, int seat)
        {
            var o = SeatOffsets[Math.Max(0, Math.Min(CarSeats - 1, seat))];
            return car.Anchor + CarRight(car.Yaw) * o.X + CarForward(car.Yaw) * o.Y;
        }

        private PlanElement CarById(IList<PlanElement> els, int id)
        {
            if (id == 0) return null;
            foreach (var e in els) if (e.Kind == PlanElementKind.Car && e.Id == id) return e;
            return null;
        }

        private int FreeSeat(PlanElement car, PlanElement except = null)
        {
            var used = new bool[CarSeats];
            foreach (var e in Stage.Elements)
                if (e != except && e.Kind == PlanElementKind.Player && e.CarId == car.Id && e.Seat >= 0 && e.Seat < CarSeats) used[e.Seat] = true;
            for (int i = 0; i < CarSeats; i++) if (!used[i]) return i;
            return -1;
        }

        /// <summary>Сажает метку на свободное место; false — мест нет.</summary>
        private bool SeatPlayer(PlanElement player, PlanElement car)
        {
            int seat = FreeSeat(car, player);
            if (seat < 0) return false;
            player.CarId = car.Id;
            player.Seat = seat;
            player.Yaw = car.Yaw;
            var p = SeatPosition(car, seat);
            if (player.Points.Count == 0) player.Points.Add(new PlanPoint(p)); else player.Points[0] = new PlanPoint(p);
            return true;
        }

        /// <summary>Двигает сидящих вместе с машиной (после перетаскивания или поворота машины).</summary>
        private void SyncSeated(IList<PlanElement> els, PlanElement car)
        {
            foreach (var e in els)
                if (e.Kind == PlanElementKind.Player && e.CarId == car.Id && e.Points.Count > 0)
                {
                    e.Points[0] = new PlanPoint(SeatPosition(car, e.Seat));
                    e.Yaw = car.Yaw;
                }
        }

        // ------------------------------------------------------------------ input hooks (под SyncRoot)

        /// <summary>Инструмент «Машина»: щелчок по машине — начать путь, дальше щелчки ставят точки.</summary>
        private bool CarPathMouseDown()
        {
            if (Tool != PlanTool.Car || !hoverHit) return false;
            if (pathCar != null)
            {
                pathCar.Path.Add(new PlanPoint(hoverPos));
                return true;
            }
            var car = FindNearest(hoverPos, CarPickRadius, false, PlanElementKind.Car);
            if (car == null) return false;
            PushUndo();
            car.Path.Clear();
            pathCar = car;
            Selected = car;
            return true;
        }

        /// <summary>Маршрут человечка: кнопка «Маршрут» при выбранной метке игрока. Дальше щелчки по земле/крышам — точки.</summary>
        public bool StartRoute()
        {
            lock (SyncRoot)
            {
                if (Playing) StopPlayLocked();
                // группа: выделенные Ctrl+рамкой/Ctrl+щелчком игроки (не в машине) и машины
                var group = new List<PlanElement>();
                foreach (var e in multi) if (CanRoute(e) && Stage.Elements.Contains(e)) group.Add(e);
                var p = Selected;
                if (group.Count > 0 && (p == null || !group.Contains(p))) p = group[0];
                if (p == null || !CanRoute(p) || !Stage.Elements.Contains(p)) return false;
                multi.Clear(); boxing = false; draft = null; grabbed = null;
                PushUndo();
                p.Path.Clear();
                routeGroup = group.Count > 1 ? group : null;
                if (routeGroup != null) foreach (var e in routeGroup) { e.Path.Clear(); e.TargetId = 0; }
                pathCar = p;
                Selected = p;
            }
            RaiseChanged();
            return true;
        }

        private static bool CanRoute(PlanElement e) =>
            e.Kind == PlanElementKind.Car || (e.Kind == PlanElementKind.Player && e.CarId == 0);

        // все, кто бежит по рисуемому маршруту (null — один)
        private List<PlanElement> routeGroup;
        public int RouteGroupCount { get { lock (SyncRoot) return routeGroup?.Count ?? (pathCar != null ? 1 : 0); } }

        /// <summary>
        /// Маршрут готов: остальные из группы получают тот же маршрут со своим смещением от ведущего —
        /// бегут строем, как стояли. Высота точки — земля под ней (если найдётся рядом), иначе как у ведущего.
        /// </summary>
        private void FinishRoute()
        {
            var lead = pathCar;
            pathCar = null;
            var group = routeGroup; routeGroup = null;
            if (lead != null) lastRouted = group ?? new List<PlanElement> { lead };
            if (lead == null || group == null) return;
            foreach (var e in group)
            {
                if (e == lead || !Stage.Elements.Contains(e)) continue;
                var off = e.Anchor - lead.Anchor; off.Z = 0;
                e.Path.Clear();
                foreach (var pt in lead.Path)
                {
                    var q = pt.ToVector3() + off;
                    float? z = null;
                    try { z = GroundAt?.Invoke(q.X, q.Y); } catch { }
                    if (z.HasValue && Math.Abs(z.Value - q.Z) < 3f) q.Z = z.Value; // на той же высоте рядом — ставим на землю
                    e.Path.Add(new PlanPoint(q));
                }
                if (e.Kind == PlanElementKind.Player) e.TargetId = lead.TargetId;
            }
        }

        // кому последним рисовали маршрут: «Высадить в конце пути» сразу после маршрута берёт эти машины
        private List<PlanElement> lastRouted;

        private const float DoorOffset = 1.5f; // высаженный встаёт вплотную у своей двери

        /// <summary>Место у двери снаружи машины для сиденья.</summary>
        private static Vector3 DoorPosition(PlanElement car, int seat)
        {
            var o = SeatOffsets[Math.Max(0, Math.Min(CarSeats - 1, seat))];
            return car.Anchor + CarRight(car.Yaw) * (Math.Sign(o.X) * DoorOffset) + CarForward(car.Yaw) * o.Y;
        }

        /// <summary>Внутри кузова (а не рядом с машиной).</summary>
        private static bool InCarBody(PlanElement car, Vector3 p)
        {
            var d = p - car.Anchor;
            float x = Vector3.Dot(d, CarRight(car.Yaw)), y = Vector3.Dot(d, CarForward(car.Yaw));
            return Math.Abs(x) < 1.0f && Math.Abs(y) < 2.3f;
        }

        /// <summary>
        /// План «доехали — высадились»: добавляет следующий этап, где выбранные машины стоят в конце своего пути,
        /// а сидевшие в них — у своих дверей. Высаженные сразу выделены группой: можно жать «Маршрут» и рисовать, куда бегут.
        /// Возвращает число высаженных; -1 — машина не выбрана, -2 — этапов слишком много.
        /// </summary>
        public int UnloadAtEnd()
        {
            var carIds = new HashSet<int>();
            lock (SyncRoot)
            {
                if (Playing) StopPlayLocked();
                if (pathCar != null) FinishRoute();
                foreach (var e in multi) if (e.Kind == PlanElementKind.Car && Stage.Elements.Contains(e)) carIds.Add(e.Id);
                // только что рисовали маршрут группе машин (и выбрана одна из них / ничего) — высаживаем всю группу
                bool useLast = lastRouted != null && (Selected == null || lastRouted.Contains(Selected));
                if (carIds.Count == 0 && useLast)
                    foreach (var e in lastRouted) if (e.Kind == PlanElementKind.Car && Stage.Elements.Contains(e)) carIds.Add(e.Id);
                if (carIds.Count == 0 && Selected != null && Selected.Kind == PlanElementKind.Car && Stage.Elements.Contains(Selected)) carIds.Add(Selected.Id);
                if (carIds.Count == 0) return -1;
                if (Plan.Stages.Count >= MaxStages) return -2;
            }
            AddStage(); // машины — в конце пути, сидящие — в них
            int n;
            lock (SyncRoot)
            {
                var pax = new List<PlanElement>();
                foreach (var car in Stage.Elements)
                {
                    if (car.Kind != PlanElementKind.Car || !carIds.Contains(car.Id)) continue;
                    foreach (var p in Stage.Elements)
                    {
                        if (p.Kind != PlanElementKind.Player || p.CarId != car.Id || p.Points.Count == 0) continue;
                        p.Points[0] = new PlanPoint(DoorPosition(car, p.Seat));
                        p.CarId = 0; p.Seat = 0; p.Yaw = car.Yaw;
                        pax.Add(p);
                    }
                }
                multi.Clear();
                foreach (var p in pax) multi.Add(p);
                if (pax.Count > 0) Selected = pax[0];
                lastRouted = null;
                n = pax.Count;
            }
            RaiseChanged();
            return n;
        }

        public bool EditingRoute { get { lock (SyncRoot) return pathCar != null && pathCar.Kind == PlanElementKind.Player; } }

        /// <summary>Пока рисуется маршрут человечка, любой щелчок по карте ставит точку (любой инструмент).</summary>
        private bool RouteMouseDown()
        {
            if (pathCar == null || (pathCar.Kind != PlanElementKind.Player && Tool == PlanTool.Car)) return false; // инструментом «Машина» путь ставит CarPathMouseDown
            if (hoverHit) pathCar.Path.Add(new PlanPoint(hoverPos));
            return true;
        }

        /// <summary>Enter — путь готов, Esc — убрать путь, Backspace — убрать последнюю точку.</summary>
        private bool CarPathKeyDown(Keys key)
        {
            if (pathCar == null) return false;
            // Enter и Escape — оба ЗАВЕРШАЮТ маршрут и оставляют нарисованное (чтобы рисовать следующему боту).
            // Стереть путь можно ластиком или Backspace по точкам.
            if (key == Keys.Enter || key == Keys.Escape) { FinishRoute(); return true; }
            if (key == Keys.Back) { if (pathCar.Path.Count > 0) pathCar.Path.RemoveAt(pathCar.Path.Count - 1); return true; }
            if (key == Keys.G && pathCar.Path.Count > 0 && hoverHit) // задать взгляд на последней точке — в сторону курсора
            {
                var pt = pathCar.Path[pathCar.Path.Count - 1];
                var dir = hoverPos - pt.ToVector3();
                if (Math.Abs(dir.X) > 0.01f || Math.Abs(dir.Y) > 0.01f)
                {
                    float yaw = (float)Math.Atan2(-dir.X, dir.Y); // 0 = +Y, как у Yaw меток
                    pt.Yaw = yaw != 0f ? yaw : 0.0001f;           // 0 зарезервирован под «нет взгляда»
                    pathCar.Path[pathCar.Path.Count - 1] = pt;
                }
                return true;
            }
            return false;
        }

        /// <summary>Инструмент «Игрок»: щелчок по машине — посадить новую метку в неё.</summary>
        private bool PlayerOntoCarMouseDown()
        {
            if (Tool != PlanTool.Player || !hoverHit) return false;
            var car = FindNearest(hoverPos, CarPickRadius, false, PlanElementKind.Car);
            if (car == null) return false;
            var p = NewElement(PlanElementKind.Player);
            p.ShowSector = PlayerSector; p.SectorAngle = PlayerSectorAngle; p.SectorRange = PlayerSectorRange;
            if (!SeatPlayer(p, car)) return true; // мест нет — просто ничего не ставим
            draft = p;
            Commit();
            return true;
        }

        /// <summary>Отпустили перетаскиваемую метку/машину: посадка, высадка, сидящие едут с машиной.</summary>
        private void AfterGrabRelease(PlanElement g)
        {
            if (g.Kind == PlanElementKind.Car) { SyncSeated(Stage.Elements, g); return; }
            if (g.Kind != PlanElementKind.Player) return;
            var car = FindNearest(g.Anchor, CarPickRadius, false, PlanElementKind.Car);
            if (car != null)
            {
                if (car.Id == g.CarId && InCarBody(car, g.Anchor)) { g.Points[0] = new PlanPoint(SeatPosition(car, g.Seat)); return; } // осталась в своей машине
                if (car.Id == g.CarId) { g.CarId = 0; g.Seat = 0; return; } // вытащили к двери — вышла и стоит рядом
                if (SeatPlayer(g, car)) return;
            }
            g.CarId = 0; g.Seat = 0; // вытащили из машины — стоит на земле
        }

        // ------------------------------------------------------------------ playback

        /// <summary>Точка на пути машины по доле пройденного расстояния.</summary>
        private static Vector3 AlongPath(List<Vector3> pts, float t, out float yaw)
        {
            yaw = float.NaN;
            float total = 0;
            for (int i = 0; i + 1 < pts.Count; i++) total += (pts[i + 1] - pts[i]).Length();
            if (total < 1e-3f) return pts[0];
            float want = t * total;
            for (int i = 0; i + 1 < pts.Count; i++)
            {
                float len = (pts[i + 1] - pts[i]).Length();
                if (len < 1e-3f) continue; // повторная точка: отрезок нулевой длины пропускаем
                var flat = pts[i + 1] - pts[i]; flat.Z = 0;
                if (flat.Length() > 0.05f) yaw = YawFromTo(pts[i], pts[i + 1]); // на отвесном участке (залезание) не поворачиваемся
                if (want <= len || i + 2 == pts.Count)
                {
                    return Vector3.Lerp(pts[i], pts[i + 1], len > 0 ? Math.Min(1, want / len) : 1);
                }
                want -= len;
            }
            return pts[pts.Count - 1];
        }

        /// <summary>При проигрывании: машина с путём едет по нему, сидящие — вместе с машиной.</summary>
        private void ApplyCarPaths(List<PlanElement> frame, PlanStage from, PlanStage to, float f)
        {
            float f0 = f;
            float carDur = TransitionSeconds(from); // длительность перехода (растянута под медленную машину)
            var nextById = new Dictionary<int, PlanElement>();
            foreach (var e in to.Elements) if (e.Id != 0) nextById[e.Id] = e;
            foreach (var m in frame)
            {
                bool isCar = m.Kind == PlanElementKind.Car;
                if (!isCar && (m.Kind != PlanElementKind.Player || m.CarId != 0)) continue;
                f = KindPhase(m.Kind, f0);
                float s = f * f * (3 - 2 * f);
                PlanElement src = null;
                foreach (var a in from.Elements) if (a.Kind == m.Kind && a.Id == m.Id) { src = a; break; }
                if (src == null || src.Path.Count == 0) continue;
                var pts = new List<Vector3> { src.Anchor };
                foreach (var p in src.Path) pts.Add(p.ToVector3());
                if (nextById.TryGetValue(m.Id, out var b))
                {
                    // в следующем этапе игрок не сдвинут (стоит на старте) — значит, просто бежит по маршруту, назад не возвращаемся
                    bool unmoved = Vector3.Distance(b.Anchor, src.Anchor) < 0.05f;
                    if ((b.Kind != PlanElementKind.Player || b.CarId == 0) && !unmoved) pts.Add(b.Anchor);
                    else { var nc = CarById(to.Elements, b.CarId); if (nc != null) pts.Add(SeatPosition(nc, b.Seat)); } // добежал и сел в машину
                }
                if (!isCar) pts = WithClimbs(Walkify(pts));
                if (m.Speed > 0f) // задана км/ч (машина или человек) — движемся по пути с реальной скоростью
                {
                    float plen = 0f; for (int pi = 0; pi + 1 < pts.Count; pi++) plen += (pts[pi + 1] - pts[pi]).Length();
                    float dist = m.Speed * KmhToMs * (f0 * carDur);
                    s = plen > 1e-3f ? Math.Min(1f, dist / plen) : 1f;
                    f = s;
                }
                var pos = AlongPath(pts, s, out float yaw);
                if (float.IsNaN(yaw)) yaw = src.Yaw; // путь нулевой длины — машина не поворачивается
                // взгляд на точке (клавиша G при рисовании): рядом с такой точкой персонаж смотрит в заданную сторону
                {
                    float bestW = 0f, bestYaw = 0f;
                    foreach (var wp in src.Path)
                    {
                        if (wp.Yaw == 0f) continue;
                        float dx = wp.X - pos.X, dy = wp.Y - pos.Y;
                        float d = (float)Math.Sqrt(dx * dx + dy * dy);
                        const float blend = 4f;
                        if (d < blend) { float w = 1f - d / blend; if (w > bestW) { bestW = w; bestYaw = wp.Yaw; } }
                    }
                    if (bestW > 0f) yaw = LerpAngle(yaw, bestYaw, bestW);
                }
                m.Points[0] = new PlanPoint(pos);
                m.Yaw = f > 0.92f && b != null ? LerpAngle(yaw, b.Yaw, (f - 0.92f) / 0.08f)
                      : f < 0.15f ? LerpAngle(src.Yaw, yaw, f / 0.15f) // плавно разворачивается в начале
                      : yaw;
            }
            foreach (var car in frame) if (car.Kind == PlanElementKind.Car) SyncSeated(frame, car);

            // высадка: машина доехала — сидевшие выходят к своим дверям (как в следующем этапе)
            foreach (var m in frame)
            {
                if (m.Kind != PlanElementKind.Player || m.CarId == 0 || m.Points.Count == 0) continue;
                if (!nextById.TryGetValue(m.Id, out var b) || b.CarId != 0 || b.Points.Count == 0) continue;
                PlanElement srcCar = null;
                foreach (var a in from.Elements) if (a.Kind == PlanElementKind.Car && a.Id == m.CarId) { srcCar = a; break; }
                bool carMoves = srcCar != null && (srcCar.Path.Count > 0 ||
                    (nextById.TryGetValue(srcCar.Id, out var nc) && Vector3.Distance(nc.Anchor, srcCar.Anchor) > 0.05f));
                float start = carMoves ? Math.Min(0.9f, 1f / CarSpeed) : 0f;
                if (f0 <= start) continue;
                float t = Math.Min(1f, (f0 - start) / (1f - start));
                t = t * t * (3 - 2 * t);
                m.Points[0] = new PlanPoint(Vector3.Lerp(m.Anchor, b.Anchor, t));
                m.CarId = 0; m.Seat = 0; // в кадре — уже человечек, а не кружок над сиденьем
                m.Yaw = b.Yaw;
            }
        }

        // пеший путь по навмешу между соседними точками маршрута (кэш: считается один раз)
        private readonly Dictionary<(Vector3, Vector3), List<Vector3>> walkCache = new Dictionary<(Vector3, Vector3), List<Vector3>>();
        private readonly Dictionary<(Vector3, Vector3), DateTime> walkRetry = new Dictionary<(Vector3, Vector3), DateTime>();

        /// <summary>
        /// Между точками на одной высоте человечек бежит как в игре — по навигационной сетке (через арки и проходы,
        /// в обход домов). Перепад больше ClimbHeight — это залаз, его оставляем как поставил человек.
        /// </summary>
        private List<Vector3> Walkify(List<Vector3> pts)
        {
            var res = new List<Vector3> { pts[0] };
            for (int i = 1; i < pts.Count; i++)
            {
                var a = pts[i - 1]; var b = pts[i];
                var seg = Math.Abs(b.Z - a.Z) <= ClimbHeight ? WalkSegment(a, b) : null;
                if (seg != null) for (int k = 1; k < seg.Count; k++) res.Add(seg[k]);
                else res.Add(b);
            }
            return res;
        }

        private List<Vector3> WalkSegment(Vector3 a, Vector3 b)
        {
            var flat = b - a; flat.Z = 0;
            if (flat.Length() < 2f) return null;
            var key = (a, b);
            if (walkCache.TryGetValue(key, out var got)) return got;
            if (walkRetry.TryGetValue(key, out var when) && DateTime.UtcNow < when) return null;
            List<Vector3> path; bool pending;
            try { path = NavWalk.Find(a, b, out pending); }
            catch { path = null; pending = false; }
            if (pending) { walkRetry[key] = DateTime.UtcNow.AddSeconds(0.5); return path; } // сетка ещё грузится: не запоминаем, пересчитаем
            if (walkCache.Count > 2000) walkCache.Clear();
            walkCache[key] = path;
            walkRetry.Remove(key);
            return path;
        }

        private const float ClimbHeight = 0.8f; // перепад больше — человечек лезет/спрыгивает, а не идёт по склону

        /// <summary>
        /// Отрезки маршрута с большим перепадом высоты: до цели идём на своей высоте, у края лезем вверх
        /// (или подходим к краю и спрыгиваем вниз), последние полметра — шаг на точку.
        /// </summary>
        internal static List<Vector3> WithClimbs(List<Vector3> pts)
        {
            var res = new List<Vector3> { pts[0] };
            for (int i = 1; i < pts.Count; i++)
            {
                var a = res[res.Count - 1]; var b = pts[i];
                float dz = b.Z - a.Z;
                var d = b - a; d.Z = 0;
                float flat = d.Length();
                if (Math.Abs(dz) > ClimbHeight)
                {
                    var dir = flat > 1e-3f ? d / flat : Vector3.Zero;
                    float step = Math.Min(0.5f, flat * 0.5f);
                    // вверх: подбегает к стене у точки и лезет; вниз: сразу у края спрыгивает и бежит дальше внизу
                    var edge = dz > 0 ? new Vector3(b.X, b.Y, 0) - dir * step : new Vector3(a.X, a.Y, 0) + dir * step;
                    res.Add(new Vector3(edge.X, edge.Y, a.Z));       // подбежал на своей высоте
                    res.Add(new Vector3(edge.X, edge.Y, b.Z));       // залез / спрыгнул
                }
                res.Add(b);
            }
            return res;
        }

        // ------------------------------------------------------------------ rendering

        private void RenderCarPath(PlanElement car, List<VertexTypePC> lines, List<VertexTypePC> tris)
        {
            bool editing = car == pathCar;
            if (car.Path.Count == 0 && !editing) return;
            var pts = new List<Vector3> { car.Anchor };
            foreach (var p in car.Path) pts.Add(p.ToVector3());
            if (car.Kind == PlanElementKind.Player) pts = Walkify(pts); // как реально побежит: через проходы
            if (editing && hoverHit) pts.Add(hoverPos); // куда ляжет следующая точка
            for (int i = 0; i < pts.Count; i++) pts[i] += new Vector3(0, 0, Lift);
            uint col = car.Color;
            for (int i = 0; i + 1 < pts.Count; i++)
            {
                // пунктир: штрих 2.5 м, промежуток 1.5 м
                var a = pts[i]; var b = pts[i + 1];
                float len = (b - a).Length();
                if (len < 0.01f) continue;
                var d = (b - a) / len;
                for (float t = 0; t < len; t += 4f)
                    Ribbon(tris, lines, a + d * t, a + d * Math.Min(len, t + 2.5f), Math.Max(3f, car.Width), col);
                Ring(lines, b, 0.4f, col, 12);
            }
            // отметки взгляда на точках (клавиша G при рисовании): короткая стрелка «куда смотрит»
            foreach (var p in car.Path)
            {
                if (p.Yaw == 0f) continue;
                var o = p.ToVector3() + new Vector3(0, 0, Lift);
                var fv = new Vector3(-(float)Math.Sin(p.Yaw), (float)Math.Cos(p.Yaw), 0);
                var tip = o + fv * 3f;
                var side = new Vector3(-fv.Y, fv.X, 0);
                Ribbon(tris, lines, o, tip, 3f, col);
                Ribbon(tris, lines, tip, tip - fv * 1f + side * 0.7f, 3f, col);
                Ribbon(tris, lines, tip, tip - fv * 1f - side * 0.7f, 3f, col);
            }
            // стрелка в конце пути
            if (pts.Count >= 2)
            {
                var b = pts[pts.Count - 1]; var a = pts[pts.Count - 2];
                var d = b - a; d.Z = 0;
                if (d.Length() > 0.01f)
                {
                    d.Normalize();
                    var side = new Vector3(-d.Y, d.X, 0);
                    float head = Math.Max(1.5f, Math.Min(6f, 16f * PixelToWorld(b)));
                    Ribbon(tris, lines, b, b - d * head + side * head * 0.6f, 4f, col);
                    Ribbon(tris, lines, b, b - d * head - side * head * 0.6f, 4f, col);
                }
            }
        }

        /// <summary>Сидящая в машине метка: цветной кружок над её местом вместо человечка.</summary>
        private void RenderSeated(PlanElement e, List<VertexTypePC> lines, List<VertexTypePC> tris)
        {
            var c = e.Anchor + new Vector3(0, 0, SeatHeight);
            Ring(lines, c, 0.28f, e.Color, 16, tris, 5f);
            Ring(lines, c, 0.14f, e.Color, 12, tris, 5f);
        }
    }
}
