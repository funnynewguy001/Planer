using System;
using System.Collections.Generic;
using System.Diagnostics;
using CodeWalker.Rendering;
using SharpDX;

namespace CodeWalker.Planner
{
    /// <summary>
    /// Проигрывание этапов (▶ / пробел): метки и машины плавно переезжают из этапа в этап.
    /// Один и тот же игрок в разных этапах узнаётся по Id (новый этап — копия текущего, Id сохраняется).
    /// </summary>
    public partial class PlanController
    {
        public static readonly float[] PlaySpeeds = { 0.5f, 1f, 2f };
        private const float MoveSeconds = 6f / 0.7f; // переход между этапами при скорости ×1: 3 с → 6 с (2.0.3) → ещё на 30% медленнее (2.0.5)
        private const float HoldSeconds = 0.6f; // пауза на каждом этапе
        internal const float CarSpeed = 1.8f;   // машина едет в 1,8 раза быстрее людей: доезжает раньше и стоит

        /// <summary>Доля перехода для элемента: машины проходят свой путь быстрее.</summary>
        internal static float KindPhase(PlanElementKind k, float f) => k == PlanElementKind.Car ? Math.Min(1f, f * CarSpeed) : f;

        internal const float KmhToMs = 1f / 3.6f;   // км/ч → м/с

        /// <summary>Длина пути машины (от неё по точкам Path), метры.</summary>
        internal static float CarPathLength(PlanElement car)
        {
            if (car == null || car.Path == null || car.Path.Count == 0) return 0f;
            float len = 0f; var prev = car.Anchor;
            foreach (var p in car.Path) { var v = p.ToVector3(); len += (v - prev).Length(); prev = v; }
            return len;
        }

        /// <summary>Длительность перехода этапа: обычная, но не меньше, чем нужно самой медленной машине с заданной км/ч.</summary>
        private float TransitionSeconds(PlanStage from)
        {
            float dur = MoveSeconds;
            if (from?.Elements == null) return dur;
            foreach (var a in from.Elements)
            {
                if ((a.Kind != PlanElementKind.Car && a.Kind != PlanElementKind.Player) || a.Speed <= 0f) continue;
                float len = CarPathLength(a);
                if (len <= 0f) continue;
                float t = len / (a.Speed * KmhToMs);
                if (t > dur) dur = t;
            }
            return dur;
        }

        public bool Playing { get; private set; }
        public float PlaySpeed { get; private set; } = 1f;
        /// <summary>Положение проигрывания в этапах: 1.5 — середина перехода от этапа 2 к этапу 3.</summary>
        public float PlayPosition { get; private set; }

        private readonly Stopwatch playClock = new Stopwatch();
        // Промежуточные копии меток живут всё проигрывание: модели людей и машин
        // привязаны к объекту, и новая копия каждый кадр сбрасывала бы им анимацию.
        private readonly Dictionary<PlanElement, PlanElement> playClones = new Dictionary<PlanElement, PlanElement>();

        private PlanElement PlayClone(PlanElement a)
        {
            if (!playClones.TryGetValue(a, out var m)) { m = a.Clone(); playClones[a] = m; }
            else m.CopyFrom(a); // всегда свежие данные метки; объект тот же, чтобы не терять модель
            return m;
        }
        private float holdLeft;

        public void TogglePlay()
        {
            lock (SyncRoot)
            {
                if (Playing) { StopPlayLocked(); }
                else
                {
                    if (Plan.Stages.Count < 2) return;
                    draft = null; grabbed = null; erasing = false;
                    ClearMulti();
                    // с последнего этапа начинаем сначала, иначе — с текущего
                    PlayPosition = StageIndex >= Plan.Stages.Count - 1 ? 0 : StageIndex;
                    StageIndex = (int)PlayPosition;
                    holdLeft = HoldSeconds;
                    Playing = true;
                    playClock.Restart();
                }
            }
            RaiseChanged();
        }

        /// <summary>
        /// Кнопка «Запуск»: проиграть маршруты текущего этапа сразу. Если этап последний — сам добавляет следующий
        /// (игроки в нём стоят в конце своих маршрутов), рисование маршрута завершается.
        /// </summary>
        public void PlayRoutes()
        {
            bool add;
            lock (SyncRoot)
            {
                if (Playing) StopPlayLocked();
                FinishRoute(); // маршрут, который ещё рисуется, считаем готовым (и раздаём группе)
                // у последнего этапа есть маршруты — нужен этап, куда они добегут
                add = false;
                foreach (var e in Plan.Stages[Plan.Stages.Count - 1].Elements) if (e.Path.Count > 0) { add = true; break; }
                if (add && Plan.Stages.Count >= MaxStages) add = false;
                if (add) StageIndex = Plan.Stages.Count - 1;
            }
            if (add) AddStage();
            lock (SyncRoot)
            {
                draft = null; grabbed = null; erasing = false;
                ClearMulti();
                StageIndex = 0;
                PlayPosition = 0; // весь план с начала: доехали, высадились, побежали
                holdLeft = 0; // сразу бежим, без паузы
                Playing = true;
                playClock.Restart();
            }
            RaiseChanged();
        }

        public void CyclePlaySpeed()
        {
            lock (SyncRoot)
            {
                int i = Array.IndexOf(PlaySpeeds, PlaySpeed);
                PlaySpeed = PlaySpeeds[(i + 1) % PlaySpeeds.Length];
            }
            RaiseChanged();
        }

        private void StopPlayLocked()
        {
            Playing = false;
            playClock.Stop();
            playClones.Clear();
            StageIndex = Math.Max(0, Math.Min((int)Math.Round(PlayPosition), Plan.Stages.Count - 1));
        }

        /// <summary>Двигает время проигрывания; вызывается из Render (поток рендера, под SyncRoot).
        /// Возвращает true, если сменился этап и интерфейс нужно обновить.</summary>
        private bool AdvancePlayback()
        {
            if (!Playing) return false;
            float dt = (float)playClock.Elapsed.TotalSeconds;
            playClock.Restart();
            dt = Math.Min(dt, 0.25f) * PlaySpeed;

            if (holdLeft > 0) { holdLeft -= dt; return false; }
            float before = PlayPosition;
            int ti = Math.Min((int)PlayPosition, Plan.Stages.Count - 1);
            float dur = ti + 1 < Plan.Stages.Count ? TransitionSeconds(Plan.Stages[ti]) : MoveSeconds;
            PlayPosition += dt / dur;
            int last = Plan.Stages.Count - 1;
            if (PlayPosition >= last)
            {
                PlayPosition = last;
                StopPlayLocked();
                return true;
            }
            if ((int)PlayPosition != (int)before)
            {
                PlayPosition = (int)PlayPosition; // доехали до этапа — постоять на нём
                holdLeft = HoldSeconds;
                StageIndex = (int)PlayPosition;
                return true;
            }
            return false;
        }

        private static bool Moves(PlanElementKind k) =>
            k == PlanElementKind.Player || k == PlanElementKind.Car || k == PlanElementKind.Number || k == PlanElementKind.Enemy;

        /// <summary>Что рисовать в этом кадре: текущий этап или промежуточные положения при проигрывании.</summary>
        private List<PlanElement> FrameElements()
        {
            frameFromStage = -1;
            if (!Playing) return Stage.Elements;

            var res = new List<PlanElement>();
            int i = Math.Min((int)PlayPosition, Plan.Stages.Count - 1);
            float f = PlayPosition - i;
            var from = Plan.Stages[i];
            if (f <= 0 || i + 1 >= Plan.Stages.Count) { res.AddRange(from.Elements); return res; }
            var to = Plan.Stages[i + 1];
            frameFromStage = i; frameF = f;

            var next = new Dictionary<int, PlanElement>();
            foreach (var e in to.Elements) if (e.Id != 0) next[e.Id] = e;
            float s = f * f * (3 - 2 * f); // плавный разгон и торможение

            foreach (var a in from.Elements)
            {
                if (Moves(a.Kind) && a.Id != 0 && next.TryGetValue(a.Id, out var b) && a.Points.Count > 0 && b.Points.Count > 0)
                {
                    float f0 = f, s0 = s;
                    f = KindPhase(a.Kind, f0); s = f * f * (3 - 2 * f);
                    var m = PlayClone(a);
                    var pa = a.Anchor; var pb = b.Anchor;
                    var d = Vector3.Lerp(pa, pb, s) - pa;
                    for (int k = 0; k < m.Points.Count; k++) m.Points[k] = new PlanPoint(m.Points[k].ToVector3() + d);
                    // пока идёт — смотрит туда, куда идёт; в конце поворачивается как в следующем этапе
                    var move = pb - pa; move.Z = 0;
                    float walkYaw = move.Length() > 1f ? YawFromTo(pa, pb) : a.Yaw;
                    if (a.Kind == PlanElementKind.Number) walkYaw = a.Yaw;
                    m.Yaw = f < 0.15f ? LerpAngle(a.Yaw, walkYaw, f / 0.15f)
                          : f > 0.85f ? LerpAngle(walkYaw, b.Yaw, (f - 0.85f) / 0.15f)
                          : walkYaw;
                    m.Color = f < 0.5f ? a.Color : b.Color;
                    res.Add(m);
                    f = f0; s = s0;
                }
                else if (f < 0.5f) res.Add(PlayClone(a)); // то, чего нет в следующем этапе, пропадает к середине перехода
                // (в кадр идут только копии: проигрывание не должно сдвигать настоящие метки)
            }
            // то, что есть только в следующем этапе, появляется со второй половины перехода
            if (f >= 0.5f)
            {
                var had = new HashSet<int>();
                foreach (var a in from.Elements) if (a.Id != 0 && Moves(a.Kind)) had.Add(a.Id);
                foreach (var b in to.Elements)
                    if (!Moves(b.Kind) || b.Id == 0 || !had.Contains(b.Id)) res.Add(PlayClone(b));
            }
            ApplyCarPaths(res, from, to, f);
            ApplyTargets(res, f);
            return res;
        }

        private static float LerpAngle(float a, float b, float t)
        {
            t = Math.Max(0, Math.Min(1, t));
            float d = (b - a) % MathUtil.TwoPi;
            if (d > MathUtil.Pi) d -= MathUtil.TwoPi;
            if (d < -MathUtil.Pi) d += MathUtil.TwoPi;
            return a + d * t;
        }

        /// <summary>
        /// У старых файлов нет Id. Одинаковые по порядку метки/машины/номера в разных этапах — один и тот же объект
        /// (новый этап делается копией), поэтому даём им Id по виду и порядковому номеру.
        /// </summary>
        internal static void EnsureIds(Plan p)
        {
            int max = p.NextId;
            foreach (var s in p.Stages) foreach (var e in s.Elements) max = Math.Max(max, e.Id);
            foreach (var s in p.Stages)
            {
                var ord = new Dictionary<PlanElementKind, int>();
                foreach (var e in s.Elements)
                {
                    ord.TryGetValue(e.Kind, out int n); ord[e.Kind] = n + 1;
                    if (e.Id == 0) { e.Id = 1_000_000 + (int)e.Kind * 10_000 + n + 1; max = Math.Max(max, e.Id); }
                }
            }
            p.NextId = max;
        }
    }
}
