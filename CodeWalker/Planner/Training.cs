using System;
using System.Collections.Generic;
using System.Diagnostics;
using CodeWalker.Rendering;
using SharpDX;

namespace CodeWalker.Planner
{
    /// <summary>
    /// Тренировка: бег по карте человечком (физика CodeWalker) и стрельба —
    /// трассеры, отметки попаданий, прицел в центре экрана. Управление — в WorldForm.
    /// </summary>
    public partial class PlanController
    {
        public bool Training { get; private set; }
        public bool TrainingThirdPerson;
        public float LastHitDistance { get; private set; } = -1;
        public int ShotsFired { get; private set; }
        public int ShotsHit { get; private set; }

        private readonly PlanElement trainee = new PlanElement { Kind = PlanElementKind.Player, ShowSector = false, Id = -1 };
        private readonly Stopwatch trainClock = Stopwatch.StartNew();

        private struct Shot { public Vector3 From, To; public bool Hit; public double At; }
        private readonly List<Shot> shots = new List<Shot>();
        private const double TracerSeconds = 0.35, ImpactSeconds = 6;
        private const int MaxImpacts = 200;

        public void BeginTraining()
        {
            lock (SyncRoot)
            {
                if (Playing) StopPlayLocked();
                draft = null; grabbed = null; erasing = false; boxing = false;
                Training = true;
                shots.Clear(); ShotsFired = ShotsHit = 0; LastHitDistance = -1;
                trainee.Color = CurrentColor;
            }
            RaiseChanged();
        }

        public void EndTraining()
        {
            lock (SyncRoot) { Training = false; shots.Clear(); }
            RaiseChanged();
        }

        /// <summary>Где сейчас человечек тренировки (ноги) и куда он смотрит.</summary>
        public void SetTraineePose(Vector3 feet, float yaw)
        {
            lock (SyncRoot)
            {
                if (trainee.Points.Count == 0) trainee.Points.Add(new PlanPoint(feet)); else trainee.Points[0] = new PlanPoint(feet);
                trainee.Yaw = yaw;
            }
        }

        public void AddShot(Vector3 from, Vector3 to, bool hit)
        {
            lock (SyncRoot)
            {
                shots.Add(new Shot { From = from, To = to, Hit = hit, At = trainClock.Elapsed.TotalSeconds });
                ShotsFired++;
                if (hit) { ShotsHit++; LastHitDistance = (to - from).Length(); }
                if (shots.Count > MaxImpacts) shots.RemoveAt(0);
            }
        }

        private void RenderTraining(List<VertexTypePC> lines, List<VertexTypePC> tris)
        {
            if (!Training) return;
            double now = trainClock.Elapsed.TotalSeconds;
            shots.RemoveAll(s => now - s.At > ImpactSeconds);
            foreach (var s in shots)
            {
                double age = now - s.At;
                if (age < TracerSeconds)
                {
                    uint a = (uint)(255 * (1 - age / TracerSeconds));
                    Line(lines, s.From, s.To, (a << 24) | 0x0050E6FF); // жёлто-оранжевый трассер, гаснет
                }
                if (s.Hit)
                {
                    uint a = (uint)(255 * Math.Max(0.25, 1 - age / ImpactSeconds));
                    uint col = (a << 24) | 0x003030FF; // красная отметка попадания
                    float r = Math.Max(0.06f, 4f * PixelToWorld(s.To));
                    Ring(lines, s.To, r, col, 12);
                    Line(lines, s.To - new Vector3(r, 0, 0), s.To + new Vector3(r, 0, 0), col);
                    Line(lines, s.To - new Vector3(0, r, 0), s.To + new Vector3(0, r, 0), col);
                    Line(lines, s.To - new Vector3(0, 0, r), s.To + new Vector3(0, 0, r), col);
                }
            }

            // человечек виден только при виде из-за плеча
            if (TrainingThirdPerson && trainee.Points.Count > 0) RenderPlayer(trainee, lines, tris);

            // прицел: маленький крест в центре экрана
            var c = camPos + camDir * 2f;
            var right = Vector3.Cross(camDir, Vector3.UnitZ);
            if (right.LengthSquared() < 1e-6f) right = Vector3.UnitX; else right.Normalize();
            var up = Vector3.Normalize(Vector3.Cross(right, camDir));
            float k = Math.Max(30, Prefs.CrosshairSize) / 100f;
            float g = 0.012f * k, l = 0.03f * k;
            uint w = Prefs.Crosshair;
            Line(lines, c + right * g, c + right * (g + l), w); Line(lines, c - right * g, c - right * (g + l), w);
            Line(lines, c + up * g, c + up * (g + l), w); Line(lines, c - up * g, c - up * (g + l), w);
        }
    }
}
