using System;
using System.Collections.Generic;
using CodeWalker.Rendering;
using SharpDX;

namespace CodeWalker.Planner
{
    /// <summary>
    /// Противники: красные фигуры на карте. Игроку можно назначить цель — в конце маршрута
    /// (при проигрывании перехода к следующему этапу) он разворачивается к противнику, стреляет, тот падает
    /// и во всех следующих этапах лежит.
    /// </summary>
    public partial class PlanController
    {
        public const uint EnemyColor = 0xFF2828E0; // ABGR: красный
        private const float EnemyPickRadius = 1.5f;

        // фаза перехода, когда цель уже убита / когда идёт стрельба
        private const float ShootFrom = 0.80f, KillAt = 0.93f;

        // текущий переход при проигрывании (пишется в FrameElements)
        private int frameFromStage = -1;
        private float frameF;

        /// <summary>Противник убит до этапа stage: кто-то целился в него в одном из предыдущих этапов.</summary>
        private bool EnemyDeadBefore(int stage, int enemyId)
        {
            for (int s = 0; s < stage && s < Plan.Stages.Count; s++)
                foreach (var e in Plan.Stages[s].Elements)
                    if (e.Kind == PlanElementKind.Player && e.TargetId == enemyId) return true;
            return false;
        }

        /// <summary>Лежит ли противник в том, что рисуется сейчас.</summary>
        private bool EnemyDeadNow(PlanElement enemy)
        {
            if (Playing && frameFromStage >= 0)
            {
                if (EnemyDeadBefore(frameFromStage, enemy.Id)) return true;
                if (frameF >= KillAt)
                    foreach (var e in Plan.Stages[frameFromStage].Elements)
                        if (e.Kind == PlanElementKind.Player && e.TargetId == enemy.Id) return true;
                return false;
            }
            int cur = Playing ? (int)PlayPosition : StageIndex;
            return EnemyDeadBefore(cur, enemy.Id);
        }

        /// <summary>При рисовании маршрута щелчок по противнику — назначить его целью, маршрут готов.</summary>
        private bool RouteTargetMouseDown()
        {
            if (pathCar == null || pathCar.Kind != PlanElementKind.Player || !hoverHit) return false;
            var enemy = FindNearest(hoverPos, EnemyPickRadius, false, PlanElementKind.Enemy);
            if (enemy == null) return false;
            pathCar.TargetId = enemy.Id;
            FinishRoute(); // группа получает маршрут и ту же цель
            return true;
        }

        private PlanElement EnemyById(IList<PlanElement> els, int id)
        {
            if (id == 0) return null;
            foreach (var e in els) if (e.Kind == PlanElementKind.Enemy && e.Id == id) return e;
            return null;
        }

        /// <summary>При проигрывании: игрок с целью в конце перехода поворачивается к ней.</summary>
        private void ApplyTargets(List<PlanElement> frame, float f)
        {
            if (f < ShootFrom - 0.08f) return;
            foreach (var m in frame)
            {
                if (m.Kind != PlanElementKind.Player || m.TargetId == 0) continue;
                var en = EnemyById(frame, m.TargetId);
                if (en == null || en.Points.Count == 0) continue;
                float want = YawFromTo(m.Anchor, en.Anchor);
                m.Yaw = LerpAngle(m.Yaw, want, Math.Min(1f, (f - (ShootFrom - 0.08f)) / 0.08f));
            }
        }

        private void RenderEnemy(PlanElement e, List<VertexTypePC> lines, List<VertexTypePC> tris)
        {
            var feet = e.Anchor;
            if (EnemyDeadNow(e))
            {
                // лежит: красный крест на земле и серое кольцо
                var c = feet + new Vector3(0, 0, Lift);
                float r = 0.8f;
                Ribbon(tris, lines, c + new Vector3(-r, -r, 0), c + new Vector3(r, r, 0), 4f, EnemyColor);
                Ribbon(tris, lines, c + new Vector3(-r, r, 0), c + new Vector3(r, -r, 0), 4f, EnemyColor);
                Ring(lines, c, 0.9f, 0xFF808080, 24, tris, 2f);
                return;
            }
            bool modelDrawn = Models != null && frameRenderer != null && Models.Render(frameRenderer, e);
            Ring(lines, feet + new Vector3(0, 0, 0.05f), 0.6f, EnemyColor, 24, tris, 2.5f);
            if (!modelDrawn)
            {
                Ring(lines, feet + new Vector3(0, 0, 1.8f), 0.15f, EnemyColor, 12);
                Line(lines, feet + new Vector3(0, 0, 0.05f), feet + new Vector3(0, 0, 1.65f), EnemyColor);
            }
            // красный ромб над головой — видно издалека
            var top = feet + new Vector3(0, 0, 2.3f);
            float s = Math.Max(0.25f, 8f * PixelToWorld(top));
            Ribbon(tris, lines, top + new Vector3(0, 0, s), top + new Vector3(s, 0, 0), 4f, EnemyColor);
            Ribbon(tris, lines, top + new Vector3(s, 0, 0), top + new Vector3(0, 0, -s), 4f, EnemyColor);
            Ribbon(tris, lines, top + new Vector3(0, 0, -s), top + new Vector3(-s, 0, 0), 4f, EnemyColor);
            Ribbon(tris, lines, top + new Vector3(-s, 0, 0), top + new Vector3(0, 0, s), 4f, EnemyColor);
        }

        /// <summary>Не при проигрывании: красный пунктир от конца маршрута игрока до его цели.</summary>
        private void RenderTargetLine(PlanElement p, IList<PlanElement> els, List<VertexTypePC> lines, List<VertexTypePC> tris)
        {
            if (p.TargetId == 0) return;
            var en = EnemyById(els, p.TargetId);
            if (en == null || en.Points.Count == 0) return;
            var a = (p.Path.Count > 0 ? p.Path[p.Path.Count - 1].ToVector3() : p.Anchor) + new Vector3(0, 0, 1.3f);
            var b = en.Anchor + new Vector3(0, 0, 1.3f);
            float len = (b - a).Length();
            if (len < 0.1f) return;
            var d = (b - a) / len;
            for (float t = 0; t < len; t += 1.2f) Line(lines, a + d * t, a + d * Math.Min(len, t + 0.6f), EnemyColor);
            Ring(lines, en.Anchor + new Vector3(0, 0, 0.1f), 0.95f, EnemyColor, 24, tris, 2f); // «в прицеле»
        }

        /// <summary>При проигрывании: очереди трассеров от стрелка к цели.</summary>
        private void RenderShots(IList<PlanElement> frame, List<VertexTypePC> lines)
        {
            if (!Playing || frameF < ShootFrom || frameF >= KillAt + 0.02f) return;
            bool on = ((int)(frameF * 200)) % 2 == 0; // мигает — очередь
            if (!on) return;
            foreach (var m in frame)
            {
                if (m.Kind != PlanElementKind.Player || m.TargetId == 0) continue;
                var en = EnemyById(frame, m.TargetId);
                if (en == null) continue;
                var a = m.Anchor + new Vector3(0, 0, 1.35f);
                var b = en.Anchor + new Vector3(0, 0, 1.2f);
                Line(lines, a, b, 0xFF50E6FF);
            }
        }
    }
}
