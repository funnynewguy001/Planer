using System;
using System.Collections.Generic;
using System.Windows.Forms;
using CodeWalker.Rendering;
using SharpDX;

namespace CodeWalker.Planner
{
    /// <summary>
    /// Выделение нескольких: Ctrl + рамка (инструмент «Выбор»). Выделенные двигаются вместе,
    /// Delete удаляет, щелчок по цвету перекрашивает все. Щелчок по пустому месту снимает выделение.
    /// </summary>
    public partial class PlanController
    {
        private readonly HashSet<PlanElement> multi = new HashSet<PlanElement>();
        private bool boxing;
        private Vector3 boxA, boxB;

        public int MultiCount { get { lock (SyncRoot) return multi.Count; } }

        private static bool Movable(PlanElement e) =>
            e.Kind == PlanElementKind.Player || e.Kind == PlanElementKind.Number || e.Kind == PlanElementKind.Car || e.Kind == PlanElementKind.Enemy;

        /// <summary>Начало рамки: Ctrl + ЛКМ на карте инструментом «Выбор».</summary>
        private bool BoxMouseDown()
        {
            if (Tool != PlanTool.Camera || !hoverHit || (Control.ModifierKeys & Keys.Control) == 0) return false;
            boxing = true;
            boxA = boxB = hoverPos;
            return true;
        }

        private void BoxHover() { if (boxing && hoverHit) boxB = hoverPos; }

        private bool BoxMouseUp()
        {
            if (!boxing) return false;
            boxing = false;
            float x0 = Math.Min(boxA.X, boxB.X), x1 = Math.Max(boxA.X, boxB.X);
            float y0 = Math.Min(boxA.Y, boxB.Y), y1 = Math.Max(boxA.Y, boxB.Y);
            if (x1 - x0 < 1.5f && y1 - y0 < 1.5f)
            {
                // Ctrl + щелчок (без рамки): добавить метку к выделению или убрать из него
                var hit = FindNearest(boxA, 2.0f, true);
                if (hit != null && Movable(hit)) { if (!multi.Remove(hit)) multi.Add(hit); }
                return true;
            }
            multi.Clear();
            foreach (var e in Stage.Elements)
            {
                if (!Movable(e) || !Layers.ShowElement(e.Kind)) continue;
                var a = e.Anchor;
                if (a.X >= x0 && a.X <= x1 && a.Y >= y0 && a.Y <= y1) multi.Add(e);
            }
            return true;
        }

        /// <summary>Двигает остальных выделенных вслед за перетаскиваемым.</summary>
        private void MoveGroup(PlanElement lead, Vector3 d)
        {
            if (!multi.Contains(lead)) return;
            foreach (var e in multi)
            {
                if (e == lead) continue;
                for (int i = 0; i < e.Points.Count; i++) e.Points[i] = new PlanPoint(e.Points[i].ToVector3() + d);
            }
            foreach (var e in multi) if (e.Kind == PlanElementKind.Car) SyncSeated(Stage.Elements, e);
        }

        /// <summary>После перетаскивания группы: метки, утащенные без своей машины, выходят из неё.</summary>
        private void AfterGroupRelease(PlanElement lead)
        {
            if (!multi.Contains(lead)) return;
            var cars = new HashSet<int>();
            foreach (var e in multi) if (e.Kind == PlanElementKind.Car) cars.Add(e.Id);
            foreach (var e in multi)
                if (e != lead && e.Kind == PlanElementKind.Player && e.CarId != 0 && !cars.Contains(e.CarId)) { e.CarId = 0; e.Seat = 0; }
        }

        /// <summary>Метки, чья машина пропала из этапа, стоят на земле.</summary>
        private void DropOrphanSeats()
        {
            var cars = new HashSet<int>();
            foreach (var e in Stage.Elements) if (e.Kind == PlanElementKind.Car) cars.Add(e.Id);
            foreach (var e in Stage.Elements)
                if (e.CarId != 0 && !cars.Contains(e.CarId)) { e.CarId = 0; e.Seat = 0; }
            if (pathCar != null && !Stage.Elements.Contains(pathCar)) pathCar = null;
        }

        /// <summary>Delete: удалить выделенные (или последнюю выбранную метку).</summary>
        private bool DeleteSelected()
        {
            var victims = new HashSet<PlanElement>(multi);
            victims.RemoveWhere(e => !Stage.Elements.Contains(e)); // стёртые ластиком уже не в этапе
            if (victims.Count == 0 && Selected != null && Stage.Elements.Contains(Selected)) victims.Add(Selected);
            if (victims.Count == 0) return false;
            PushUndo();
            Stage.Elements.RemoveAll(e => victims.Contains(e));
            multi.Clear();
            Selected = null;
            DropOrphanSeats();
            return true;
        }

        private void RecolorGroup(uint color)
        {
            foreach (var e in multi) if (Stage.Elements.Contains(e)) e.Color = color;
        }

        /// <summary>Сброс выделения и всего «начатого» (рамка, путь машины, перетаскивание) — при смене плана/этапа, отмене и т.п.</summary>
        private void ClearMulti() { multi.Clear(); boxing = false; pathCar = null; routeGroup = null; grabbed = null; }

        private void RenderSelection(List<VertexTypePC> lines, List<VertexTypePC> tris)
        {
            foreach (var e in multi)
            {
                if (!Stage.Elements.Contains(e)) continue;
                float r = e.Kind == PlanElementKind.Car ? 3.2f : 0.9f;
                Ring(lines, e.Anchor + new Vector3(0, 0, 0.08f), r, 0xFFFFFFFF, 32, tris, 2.5f);
            }
            if (boxing)
            {
                float z = Math.Max(boxA.Z, boxB.Z) + 0.5f;
                var p0 = new Vector3(boxA.X, boxA.Y, z); var p1 = new Vector3(boxB.X, boxA.Y, z);
                var p2 = new Vector3(boxB.X, boxB.Y, z); var p3 = new Vector3(boxA.X, boxB.Y, z);
                Ribbon(tris, lines, p0, p1, 2f, 0xFFFFFFFF); Ribbon(tris, lines, p1, p2, 2f, 0xFFFFFFFF);
                Ribbon(tris, lines, p2, p3, 2f, 0xFFFFFFFF); Ribbon(tris, lines, p3, p0, 2f, 0xFFFFFFFF);
                uint fill = 0x22FFFFFF;
                Tri(tris, p0, p1, p2, fill); Tri(tris, p0, p2, p3, fill);
            }
        }
    }
}
