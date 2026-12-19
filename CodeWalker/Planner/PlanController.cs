using System;
using System.Collections.Generic;
using System.Windows.Forms;
using CodeWalker.Rendering;
using CodeWalker.World;
using SharpDX;

namespace CodeWalker.Planner
{
    /// <summary>
    /// Holds the open plan, the active tool and everything in progress.
    /// Mouse/keyboard calls come from the UI thread, Render/UpdateHover from the render thread,
    /// so all state is guarded by SyncRoot.
    /// </summary>
    public partial class PlanController
    {
        public readonly object SyncRoot = new object();
        public PlayerModels Models; // real ped models, set by the host
        public readonly ReduxMarks Marks = new ReduxMarks(); // Gucci Redux capt marks (decals)
        // метки из Miami Graphics: прострелы, запретки МСЛ, залазы — их же модели, как в игре
        public readonly ReduxMarks MiamiShoot = ReduxMarks.Miami("prostrel", () => Layers.Shoot, 450f);
        public readonly ReduxMarks MiamiBans = ReduxMarks.Miami("bans", () => Layers.Forbidden, 1500f); // рисуется треугольниками, своим цветом
        public readonly ReduxMarks MiamiClimbs = ReduxMarks.Miami("climbs", () => Layers.Climb, 450f);
        private Renderer frameRenderer;

        public Plan Plan { get; private set; } = new Plan();
        public string FilePath { get; private set; }
        public bool Dirty { get; private set; }
        public int StageIndex { get; private set; }
        public PlanStage Stage => Plan.Stages[Math.Min(StageIndex, Plan.Stages.Count - 1)];

        public PlanTool Tool { get; private set; } = PlanTool.Camera;
        public uint CurrentColor = Palette[0];
        public float LineWidth = 3f;
        public bool PlayerSector = true;
        public float PlayerSectorAngle = 10f;
        public float PlayerSectorRange = 120f;
        public bool SectorAsLine = true; // true — пунктирная линия «куда стрелять», false — сектор-веер
        // луч на преграду: (откуда, направление, макс.дальность) → расстояние до стены или null. Ставит WorldForm.
        public Func<Vector3, Vector3, float, float?> RayHit;
        public const float MaxSectorRange = 120f; // game units are metres
        public int FlySpeedPercent = 55;
        public int MouseSensPercent = 100; // camera turn speed; 100 % = 0.0017 rad per pixel of mouse drag
        public const float EventCircleRadius = 100f; // MSL / VZZ event circle          // camera fly speed, Shift still boosts x5
        public float NumberSize = 32f;
        public int NextNumber = 1;
        public float EraserRadius = 3f;

        /// <summary>Raised (on any thread) when the plan, stage or tool changes.</summary>
        public event Action Changed;

        public static readonly uint[] Palette =
        {
            0xFFFF7A1E, // blue
            0xFF5A9E1F, // green
            0xFF1ED2FF, // yellow
            0xFF3A3AE8, // red
            0xFFF0559B, // purple
            0xFFC8C83C, // teal
            0xFF9A1EF0, // pink
            0xFFFFFFFF, // white
        };

        // hover (set by render thread)
        private bool hoverHit;
        /// <summary>Точка под курсором на земле (для линейки), или null.</summary>
        public Vector3? HoverPoint { get { lock (SyncRoot) return hoverHit ? hoverPos : (Vector3?)null; } }
        private Vector3 hoverNormal = Vector3.UnitZ;
        /// <summary>True when the surface under the mouse is flat enough to stand on.</summary>
        private bool HoverStandable => hoverNormal.Z >= 0.7f && !InForbidden(hoverPos);
        private Vector3 hoverPos;
        private Vector3 camPos;
        private Vector3 camDir = Vector3.UnitY;
        private float camHeight = 1080f;

        // in progress
        private PlanElement draft;
        private bool pencilDown;
        private bool playerDragging;
        private bool erasing;
        private PlanElement grabbed;
        private PlanElement grabGhost;
        private Vector3 grabOffset;

        private readonly List<Plan> undo = new List<Plan>();
        private readonly List<Plan> redo = new List<Plan>();
        private const int MaxUndo = 100;

        public bool IsDrawingTool => Tool != PlanTool.Camera;
        public bool IsBusy { get { lock (SyncRoot) return draft != null || grabbed != null || erasing; } }

        private void RaiseChanged() => Changed?.Invoke();

        // ------------------------------------------------------------------ state

        public void SetTool(PlanTool tool)
        {
            lock (SyncRoot)
            {
                Tool = tool;
                draft = null; pencilDown = false; playerDragging = false; erasing = false; grabbed = null; pathCar = null;
            }
            RaiseChanged();
        }

        public void NewPlan()
        {
            lock (SyncRoot)
            {
                if (Playing) StopPlayLocked();
                ClearMulti();
                Plan = new Plan();
                FilePath = null;
                StageIndex = 0;
                NextNumber = 1;
                undo.Clear(); redo.Clear();
                Dirty = false;
                draft = null; grabbed = null;
            }
            RaiseChanged();
        }

        public void Load(string path)
        {
            var p = Plan.Load(path);
            lock (SyncRoot)
            {
                if (Playing) StopPlayLocked();
                ClearMulti();
                Plan = p;
                FilePath = path;
                StageIndex = 0;
                NextNumber = 1;
                foreach (var s in p.Stages)
                    foreach (var e in s.Elements)
                        if (e.Kind == PlanElementKind.Number && e.Number >= NextNumber) NextNumber = e.Number + 1;
                undo.Clear(); redo.Clear();
                Dirty = false;
                draft = null; grabbed = null;
            }
            RaiseChanged();
        }

        public void Save(string path, Vector3 cameraPos)
        {
            Plan copy;
            lock (SyncRoot)
            {
                Plan.CameraPosition = new PlanPoint(cameraPos);
                copy = Plan.Clone();
            }
            Backup(path);
            copy.Save(path);
            lock (SyncRoot)
            {
                FilePath = path;
                Dirty = false;
            }
            RaiseChanged();
        }

        /// <summary>true пока применяем чужой план из лобби — чтобы не отправить его обратно (защита от эха).</summary>
        public volatile bool RemoteApplying;

        /// <summary>false — гость в чужом лобби: сохранять план нельзя (защита от слива другим командам).</summary>
        public bool SaveAllowed { get; set; } = true;

        /// <summary>Текущий план в строку (для отправки в лобби).</summary>
        public string Snapshot()
        {
            lock (SyncRoot) { return Plan.ToJson(); }
        }

        /// <summary>Применить план, пришедший из лобби от другого участника.</summary>
        public void ApplyRemoteSnapshot(string json)
        {
            Plan p;
            try { p = Plan.FromJson(json); } catch { return; }
            RemoteApplying = true;
            try
            {
                lock (SyncRoot)
                {
                    if (Playing) StopPlayLocked();
                    ClearMulti();
                    Plan = p;
                    if (Plan.Stages.Count == 0) Plan.Stages.Add(new PlanStage());
                    if (StageIndex >= Plan.Stages.Count) StageIndex = Plan.Stages.Count - 1;
                    if (StageIndex < 0) StageIndex = 0;
                    undo.Clear(); redo.Clear();
                    draft = null; grabbed = null;
                    Selected = null;
                }
                RaiseChanged();
            }
            finally { RemoteApplying = false; }
        }

        /// <summary>Сохранить копию плана в путь, не меняя текущий файл/несохранённость (для слотов Атака/Защита).</summary>
        public void SaveCopy(string path, Vector3 cameraPos)
        {
            Plan copy;
            lock (SyncRoot) { Plan.CameraPosition = new PlanPoint(cameraPos); copy = Plan.Clone(); }
            copy.Save(path);
        }

        public static readonly string BackupFolder = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Планировщик каптов", "Резервные копии");
        private const int BackupsPerPlan = 20;

        /// <summary>Перед перезаписью кладёт прошлую версию файла в «Резервные копии» (последние 20 на стратегию).</summary>
        private static void Backup(string path)
        {
            try
            {
                if (!System.IO.File.Exists(path)) return;
                System.IO.Directory.CreateDirectory(BackupFolder);
                string stem = System.IO.Path.GetFileNameWithoutExtension(path);
                // миллисекунды в имени — иначе две копии в одну секунду затирают друг друга (автоповтор Ctrl+S съедал все 20)
                string dst = System.IO.Path.Combine(BackupFolder, $"{stem} {DateTime.Now:yyyy-MM-dd HH-mm-ss-fff}{Plan.FileExtension}");
                System.IO.File.Copy(path, dst, false);
                var old = new System.IO.DirectoryInfo(BackupFolder).GetFiles(stem + " ????-??-?? ??-??-??*" + Plan.FileExtension);
                // дата в имени файла: сортируем по имени, новые первыми (дата изменения у копии — от исходника)
                Array.Sort(old, (a, b) => string.CompareOrdinal(b.Name, a.Name));
                for (int i = BackupsPerPlan; i < old.Length; i++) old[i].Delete();
            }
            catch { } // резервная копия не должна мешать сохранению
        }

        public void Rename(string name)
        {
            lock (SyncRoot) { PushUndo(); Plan.Name = name; }
            RaiseChanged();
        }

        /// <summary>Карточка стратегии: название, сторона (атака/защита), описание.</summary>
        public void SetCard(string name, string side, string note)
        {
            lock (SyncRoot)
            {
                if (Plan.Name == name && Plan.Side == side && Plan.Note == note) return;
                PushUndo();
                Plan.Name = name; Plan.Side = side ?? ""; Plan.Note = note ?? "";
            }
            RaiseChanged();
        }

        public void SelectStage(int index)
        {
            lock (SyncRoot)
            {
                if (Playing) StopPlayLocked();
                ClearMulti();
                StageIndex = Math.Max(0, Math.Min(index, Plan.Stages.Count - 1));
                draft = null; grabbed = null;
            }
            RaiseChanged();
        }

        /// <summary>New stage starts as a copy of the current one, so players keep their places.</summary>
        /// <summary>Больше этапов не добавить (как в оригинале — число этапов ограничено).</summary>
        public const int MaxStages = 20;

        public void AddStage()
        {
            lock (SyncRoot)
            {
                if (Plan.Stages.Count >= MaxStages) return;
                if (Playing) StopPlayLocked();
                ClearMulti();
                PushUndo();
                var s = Stage.Clone();
                s.Name = "Этап " + (Plan.Stages.Count + 1);
                foreach (var e in s.Elements)
                {
                    // игрок с маршрутом в новом этапе стоит там, куда добежал
                    if ((e.Kind == PlanElementKind.Car || (e.Kind == PlanElementKind.Player && e.CarId == 0)) && e.Path.Count > 0 && e.Points.Count > 0)
                    {
                        var last = e.Path[e.Path.Count - 1].ToVector3();
                        var prev = e.Path.Count > 1 ? e.Path[e.Path.Count - 2].ToVector3() : e.Anchor;
                        var d = last - prev; d.Z = 0;
                        if (d.Length() > 0.5f) e.Yaw = YawFromTo(prev, last); // смотрит/капот туда, куда ехал
                        e.Points[0] = new PlanPoint(last);
                    }
                    e.Path.Clear(); // путь/маршрут относится к переходу из этапа, где его нарисовали
                }
                foreach (var car in s.Elements) if (car.Kind == PlanElementKind.Car) SyncSeated(s.Elements, car); // сидящие — в своей машине
                Plan.Stages.Insert(StageIndex + 1, s);
                StageIndex++;
            }
            RaiseChanged();
        }

        public void RemoveStage()
        {
            lock (SyncRoot)
            {
                if (Playing) StopPlayLocked();
                ClearMulti();
                if (Plan.Stages.Count <= 1) return;
                PushUndo();
                Plan.Stages.RemoveAt(StageIndex);
                if (StageIndex >= Plan.Stages.Count) StageIndex = Plan.Stages.Count - 1;
            }
            RaiseChanged();
        }

        public void RenameStage(string name)
        {
            lock (SyncRoot) { PushUndo(); Stage.Name = name; }
            RaiseChanged();
        }

        public void ClearStage()
        {
            lock (SyncRoot)
            {
                if (Playing) StopPlayLocked();
                ClearMulti();
                if (Stage.Elements.Count == 0) return;
                PushUndo();
                Stage.Elements.Clear();
            }
            RaiseChanged();
        }

        // ------------------------------------------------------------------ undo

        private void PushUndo()
        {
            undo.Add(Plan.Clone());
            if (undo.Count > MaxUndo) undo.RemoveAt(0);
            redo.Clear();
            Dirty = true;
        }

        public void Undo()
        {
            lock (SyncRoot)
            {
                if (Playing) StopPlayLocked();
                ClearMulti();
                if (draft != null) { draft = null; return; }
                if (undo.Count == 0) return;
                redo.Add(Plan);
                Plan = undo[undo.Count - 1];
                undo.RemoveAt(undo.Count - 1);
                StageIndex = Math.Min(StageIndex, Plan.Stages.Count - 1);
                Dirty = true;
            }
            RaiseChanged();
        }

        public void Redo()
        {
            lock (SyncRoot)
            {
                if (Playing) StopPlayLocked();
                ClearMulti();
                if (redo.Count == 0) return;
                undo.Add(Plan);
                Plan = redo[redo.Count - 1];
                redo.RemoveAt(redo.Count - 1);
                StageIndex = Math.Min(StageIndex, Plan.Stages.Count - 1);
                Dirty = true;
            }
            RaiseChanged();
        }

        // ------------------------------------------------------------------ input (UI thread)

        /// <summary>Called every frame from the render thread with the ground point under the mouse.</summary>
        public void UpdateHover(bool hit, Vector3 pos, Camera camera, Vector3 normal)
        {
            lock (SyncRoot)
            {
                hoverHit = hit;
                if (hit) { hoverPos = pos; hoverNormal = normal; }
                camPos = camera.Position;
                camDir = camera.ViewDirection;
                camHeight = camera.Height > 0 ? camera.Height : 1080f;
                UpdateDraftFromHover();
            }
        }

        private float CameraYaw()
        {
            // yaw measured from +Y, counter-clockwise (same as the player's facing)
            return (float)Math.Atan2(-camDir.X, camDir.Y);
        }

        private static float YawFromTo(Vector3 a, Vector3 b)
        {
            var d = b - a;
            return (float)Math.Atan2(-d.X, d.Y);
        }

        private void UpdateDraftFromHover()
        {
            if (!hoverHit) return;
            BoxHover();

            if (grabbed != null)
            {
                var np = hoverPos + grabOffset;
                var d = np - grabbed.Anchor;
                for (int i = 0; i < grabbed.Points.Count; i++)
                    grabbed.Points[i] = new PlanPoint(grabbed.Points[i].ToVector3() + d);
                MoveGroup(grabbed, d);
                if (grabbed.Kind == PlanElementKind.Car) SyncSeated(Stage.Elements, grabbed); // сидящие едут с машиной
                return;
            }
            if (erasing)
            {
                EraseAt(hoverPos);
                return;
            }
            if (draft == null) return;

            switch (draft.Kind)
            {
                case PlanElementKind.Arrow:
                    if (draft.Points.Count == 2) draft.Points[1] = new PlanPoint(hoverPos);
                    break;
                case PlanElementKind.Circle:
                    draft.Radius = Vector2.Distance(new Vector2(draft.Anchor.X, draft.Anchor.Y), new Vector2(hoverPos.X, hoverPos.Y));
                    break;
                case PlanElementKind.Line:
                    if (pencilDown)
                    {
                        var last = draft.Points[draft.Points.Count - 1].ToVector3();
                        if ((hoverPos - last).Length() > 0.4f) draft.Points.Add(new PlanPoint(hoverPos));
                    }
                    break;
                case PlanElementKind.Player:
                case PlanElementKind.Car:
                    if (playerDragging)
                    {
                        var a = draft.Anchor;
                        if (Vector2.Distance(new Vector2(a.X, a.Y), new Vector2(hoverPos.X, hoverPos.Y)) > 0.5f)
                            draft.Yaw = YawFromTo(a, hoverPos);
                    }
                    break;
            }
        }

        public bool MouseDown(MouseButtons button)
        {
            if (button != MouseButtons.Left) return false;
            bool changed = false;
            lock (SyncRoot)
            {
                if (Playing) return false; // во время проигрывания карту не правим, только смотрим
                if (RouteTargetMouseDown() || RouteMouseDown()) { changed = true; goto Done; } // маршрут человечка / цель
                if (ZoneMouseDown()) return true;
                if (LabelMouseDown()) return true; // Позиции panel: click moves the selected label
                if (Tool == PlanTool.Camera)
                {
                    if (BoxMouseDown()) return true; // Ctrl + рамка — выделить несколько
                    var hit = hoverHit ? FindNearest(hoverPos, 2.0f, true) : null;
                    if (hit == null) { multi.Clear(); return false; } // let CodeWalker rotate the camera
                    if (!multi.Contains(hit)) multi.Clear();
                    PushUndo();
                    grabbed = hit;
                    grabGhost = hit.Clone(); // «призрак» — где метка стояла до перетаскивания
                    Selected = hit;
                    grabOffset = hit.Anchor - hoverPos;
                    return true;
                }

                if (!hoverHit) return true; // clicked the sky: swallow, nothing to place

                if (CarPathMouseDown() || PlayerOntoCarMouseDown()) changed = true;
                else
                switch (Tool)
                {
                    case PlanTool.Arrow:
                        if (draft == null)
                        {
                            draft = NewElement(PlanElementKind.Arrow);
                            draft.Points.Add(new PlanPoint(hoverPos));
                            draft.Points.Add(new PlanPoint(hoverPos));
                        }
                        else
                        {
                            draft.Points[1] = new PlanPoint(hoverPos);
                            Commit();
                            changed = true;
                        }
                        break;
                    case PlanTool.Circle:
                        if (draft == null)
                        {
                            draft = NewElement(PlanElementKind.Circle);
                            draft.Points.Add(new PlanPoint(hoverPos));
                        }
                        else
                        {
                            Commit();
                            changed = true;
                        }
                        break;
                    case PlanTool.Pencil:
                        draft = NewElement(PlanElementKind.Line);
                        draft.Points.Add(new PlanPoint(hoverPos));
                        pencilDown = true;
                        break;
                    case PlanTool.EventCircle:
                        draft = NewElement(PlanElementKind.Circle);
                        draft.Points.Add(new PlanPoint(hoverPos));
                        draft.Radius = EventCircleRadius;
                        draft.Width = Math.Max(4f, LineWidth);
                        Commit();
                        changed = true;
                        break;
                    case PlanTool.Car:
                        if (Plan.Side == PlanSide.Attack && FreeSpawnNear(hoverPos) is Zone sp
                            && Vector2.Distance(new Vector2(sp.Points[0].X, sp.Points[0].Y), new Vector2(hoverPos.X, hoverPos.Y)) < 25f)
                        {
                            // в атаке машина встаёт на свободный спавн
                            draft = NewElement(PlanElementKind.Car);
                            draft.Points.Add(sp.Points[0]);
                            draft.Yaw = SpawnYaw(sp);
                            Commit();
                            changed = true;
                            break;
                        }
                        if (!HoverStandable) break;
                        draft = NewElement(PlanElementKind.Car);
                        draft.Points.Add(new PlanPoint(hoverPos));
                        draft.Yaw = CameraYaw();
                        draft.Speed = CarSpeedKmh; // скорость из панели
                        playerDragging = true;
                        break;
                    case PlanTool.Player:
                        if (!HoverStandable) break; // wall or steep edge: a player can't stand there
                        draft = NewElement(PlanElementKind.Player);
                        draft.Points.Add(new PlanPoint(hoverPos));
                        draft.Yaw = CameraYaw();
                        draft.ShowSector = PlayerSector;
                        draft.SectorAngle = PlayerSectorAngle;
                        draft.SectorRange = PlayerSectorRange;
                        draft.Speed = PlayerSpeedKmh; // скорость бега из панели
                        playerDragging = true;
                        break;
                    case PlanTool.Enemy:
                        if (!HoverStandable) break;
                        draft = NewElement(PlanElementKind.Enemy);
                        draft.Color = EnemyColor;
                        draft.ShowSector = false;
                        draft.Points.Add(new PlanPoint(hoverPos));
                        draft.Yaw = CameraYaw() + (float)Math.PI; // лицом к камере
                        Commit();
                        changed = true;
                        break;
                    case PlanTool.Number:
                        draft = NewElement(PlanElementKind.Number);
                        draft.Points.Add(new PlanPoint(hoverPos));
                        draft.Number = NextNumber++;
                        draft.Size = NumberSize;
                        Commit();
                        changed = true;
                        break;
                    case PlanTool.Eraser:
                        PushUndo();
                        erasing = true;
                        EraseAt(hoverPos);
                        changed = true;
                        break;
                }
            }
            Done:
            if (changed) RaiseChanged();
            return true;
        }

        public bool MouseUp(MouseButtons button)
        {
            if (button != MouseButtons.Left) return false;
            bool handled = false, changed = false;
            lock (SyncRoot)
            {
                if (BoxMouseUp()) handled = changed = true;
                if (grabbed != null) { AfterGrabRelease(grabbed); AfterGroupRelease(grabbed); grabbed = null; handled = changed = true; }
                if (erasing) { erasing = false; handled = true; }
                if (draft != null && draft.Kind == PlanElementKind.Line && pencilDown)
                {
                    pencilDown = false;
                    if (draft.Points.Count >= 2) Commit(); else draft = null;
                    handled = changed = true;
                }
                if (draft != null && (draft.Kind == PlanElementKind.Player || draft.Kind == PlanElementKind.Car) && playerDragging)
                {
                    playerDragging = false;
                    Commit();
                    handled = changed = true;
                }
                if (IsDrawingTool) handled = true;
            }
            if (changed) RaiseChanged();
            return handled;
        }

        /// <summary>Shift + wheel over a player turns it.</summary>
        public bool MouseWheel(int delta, bool shift, bool ctrl = false)
        {
            if (!shift && !ctrl) return false;
            lock (SyncRoot)
            {
                // метка под курсором, иначе — выбранная (после щелчка крути/наклоняй выбранную)
                PlanElement p = null;
                if (hoverHit)
                    p = FindNearest(hoverPos, 2.0f, false, PlanElementKind.Player)
                     ?? FindNearest(hoverPos, 2.0f, false, PlanElementKind.Enemy)
                     ?? FindNearest(hoverPos, 3.0f, false, PlanElementKind.Car);
                if (p == null && Selected != null && Stage.Elements.Contains(Selected)
                    && (Selected.Kind == PlanElementKind.Player || Selected.Kind == PlanElementKind.Enemy || Selected.Kind == PlanElementKind.Car))
                    p = Selected;
                if (p == null) return false;
                PushUndo();
                if (ctrl) // наклон взгляда вверх/вниз
                {
                    p.Pitch += (delta > 0 ? 1 : -1) * (float)(Math.PI / 36); // 5°
                    p.Pitch = Math.Max(-1.3f, Math.Min(1.3f, p.Pitch));       // ±~75°
                }
                else // поворот вокруг оси
                {
                    p.Yaw += (delta > 0 ? 1 : -1) * (float)(Math.PI / 18); // 10°
                    if (p.Kind == PlanElementKind.Car) SyncSeated(Stage.Elements, p);
                }
            }
            RaiseChanged();
            return true;
        }

        public bool KeyDown(Keys key, bool ctrl)
        {
            if (ZoneKeyDown(key, ctrl)) return true;
            if (ctrl && key == Keys.Z) { Undo(); return true; }
            if (ctrl && key == Keys.Y) { Redo(); return true; }
            if (!ctrl && key == Keys.Space) { TogglePlay(); return true; }
            if (!ctrl && key == Keys.Delete)
            {
                bool del;
                lock (SyncRoot) del = !Playing && DeleteSelected();
                if (del) { RaiseChanged(); return true; }
            }
            bool pathKey;
            lock (SyncRoot) pathKey = CarPathKeyDown(key);
            if (pathKey) { RaiseChanged(); return true; }
            if (key == Keys.Escape)
            {
                lock (SyncRoot)
                {
                    if (draft == null) return false;
                    draft = null; pencilDown = false; playerDragging = false;
                }
                return true;
            }
            if (!ctrl && key >= Keys.D1 && key <= Keys.D8)
            {
                SetTool((PlanTool)(key - Keys.D0));
                return true;
            }
            return false;
        }

        private PlanElement NewElement(PlanElementKind kind)
        {
            return new PlanElement { Kind = kind, Color = CurrentColor, Width = LineWidth, Id = ++Plan.NextId };
        }

        private void Commit()
        {
            if (draft == null) return;
            PushUndo();
            Stage.Elements.Add(draft);
            Selected = draft;
            draft = null;
        }

        /// <summary>Last placed or grabbed element; colour swatches recolour it.</summary>
        public PlanElement Selected { get; private set; }

        /// <summary>Sets the colour for new elements and recolours the selected one (player, car, number...).</summary>
        public void PickColor(uint color)
        {
            bool changed = false;
            lock (SyncRoot)
            {
                CurrentColor = color;
                var sel = Selected;
                if (multi.Count > 0) { PushUndo(); RecolorGroup(color); changed = true; }
                else if (sel != null && Stage.Elements.Contains(sel) && sel.Color != color)
                {
                    PushUndo();
                    sel.Color = color;
                    changed = true;
                }
            }
            RaiseChanged();
        }

        /// <summary>Переключить вид сектора: пунктирная линия ↔ веер (сразу у всех).</summary>
        public void ToggleSectorStyle() { SectorAsLine = !SectorAsLine; RaiseChanged(); }

        /// <summary>Угол сектора для новых И всех уже поставленных меток.</summary>
        public void SetSectorAngleAll(float angle)
        {
            PlayerSectorAngle = angle;
            lock (SyncRoot)
            {
                PushUndo();
                foreach (var st in Plan.Stages) foreach (var e in st.Elements)
                    if (e.Kind == PlanElementKind.Player) e.SectorAngle = angle;
            }
            RaiseChanged();
        }

        /// <summary>Дальность сектора для новых И всех уже поставленных меток.</summary>
        public void SetSectorRangeAll(float range)
        {
            PlayerSectorRange = range;
            lock (SyncRoot)
            {
                PushUndo();
                foreach (var st in Plan.Stages) foreach (var e in st.Elements)
                    if (e.Kind == PlanElementKind.Player) e.SectorRange = range;
            }
            RaiseChanged();
        }

        /// <summary>Показывать сектор у новых И всех уже поставленных меток.</summary>
        public void SetSectorOnAll(bool on)
        {
            PlayerSector = on;
            lock (SyncRoot)
            {
                PushUndo();
                foreach (var st in Plan.Stages) foreach (var e in st.Elements)
                    if (e.Kind == PlanElementKind.Player) e.ShowSector = on;
            }
            RaiseChanged();
        }

        /// <summary>Скорость бега новых человечков, км/ч. 0 — авто.</summary>
        public float PlayerSpeedKmh = 0f;

        /// <summary>Скорость выбранного человечка, км/ч (или значение для новых).</summary>
        public float SelectedPlayerSpeed => (Selected != null && Selected.Kind == PlanElementKind.Player) ? Selected.Speed : PlayerSpeedKmh;

        /// <summary>Задать скорость бега (км/ч) выбранному человечку и новым. 0 — авто.</summary>
        public void SetPlayerSpeed(float kmh)
        {
            kmh = kmh < 0f ? 0f : (kmh > 60f ? 60f : kmh);
            PlayerSpeedKmh = kmh;
            lock (SyncRoot)
            {
                var sel = Selected;
                if (sel != null && sel.Kind == PlanElementKind.Player && Stage.Elements.Contains(sel)) { PushUndo(); sel.Speed = kmh; }
            }
            RaiseChanged();
        }

        /// <summary>Скорость для новых машин, км/ч. 0 — авто.</summary>
        public float CarSpeedKmh = 0f;

        /// <summary>Скорость выбранной машины, км/ч (или значение для новых).</summary>
        public float SelectedCarSpeed => (Selected != null && Selected.Kind == PlanElementKind.Car) ? Selected.Speed : CarSpeedKmh;

        /// <summary>Задать скорость (км/ч) выбранной машине и новым машинам. 0 — авто.</summary>
        public void SetCarSpeed(float kmh)
        {
            kmh = kmh < 0f ? 0f : (kmh > 500f ? 500f : kmh);
            CarSpeedKmh = kmh;
            lock (SyncRoot)
            {
                var sel = Selected;
                if (sel != null && sel.Kind == PlanElementKind.Car && Stage.Elements.Contains(sel)) { PushUndo(); sel.Speed = kmh; }
            }
            RaiseChanged();
        }

        /// <summary>Сколько меток игроков на текущем этапе (для подсказки при раздаче имён).</summary>
        public int PlayerCount()
        {
            lock (SyncRoot)
            {
                int n = 0;
                foreach (var e in Stage.Elements) if (e.Kind == PlanElementKind.Player) n++;
                return n;
            }
        }

        /// <summary>Раздать имена из списка меткам игроков по порядку их появления. Вернёт, скольким раздали.</summary>
        public int AssignNicks(System.Collections.Generic.List<string> names)
        {
            if (names == null || names.Count == 0) return 0;
            int done = 0;
            lock (SyncRoot)
            {
                var players = new System.Collections.Generic.List<PlanElement>();
                foreach (var e in Stage.Elements) if (e.Kind == PlanElementKind.Player) players.Add(e);
                players.Sort((a, b) => a.Id.CompareTo(b.Id));
                if (players.Count == 0) return 0;
                PushUndo();
                for (int i = 0; i < players.Count && i < names.Count; i++)
                {
                    var nm = (names[i] ?? "").Trim();
                    players[i].Nick = string.IsNullOrEmpty(nm) ? null : nm;
                    if (!string.IsNullOrEmpty(nm)) done++;
                }
            }
            RaiseChanged();
            return done;
        }

        /// <summary>Ник выбранной метки (для окна переименования).</summary>
        public string SelectedNick => Selected?.Nick ?? "";

        /// <summary>Задать ник выбранной метке (игрок/противник). Пусто — убрать ник.</summary>
        public void RenameSelected(string nick)
        {
            lock (SyncRoot)
            {
                var sel = Selected;
                if (sel == null || !Stage.Elements.Contains(sel)) return;
                PushUndo();
                sel.Nick = string.IsNullOrWhiteSpace(nick) ? null : nick.Trim();
            }
            RaiseChanged();
        }

        public int CountKind(PlanElementKind kind)
        {
            lock (SyncRoot)
            {
                int n = 0;
                foreach (var e in Stage.Elements) if (e.Kind == kind) n++;
                return n;
            }
        }

        /// <summary>Recolours the player/number under the mouse; returns true if one was found.</summary>
        public bool RecolorHovered(uint color)
        {
            lock (SyncRoot)
            {
                if (!hoverHit) return false;
                var e = FindNearest(hoverPos, 2.0f, true);
                if (e == null) return false;
                PushUndo();
                e.Color = color;
            }
            RaiseChanged();
            return true;
        }

        private PlanElement FindNearest(Vector3 p, float maxDist, bool movableOnly, PlanElementKind? kind = null)
        {
            PlanElement best = null;
            float bestD = maxDist;
            var els = Stage.Elements;
            for (int i = els.Count - 1; i >= 0; i--)
            {
                var e = els[i];
                if (kind.HasValue && e.Kind != kind.Value) continue;
                if (movableOnly && e.Kind != PlanElementKind.Player && e.Kind != PlanElementKind.Number && e.Kind != PlanElementKind.Car && e.Kind != PlanElementKind.Enemy) continue;
                if (!Layers.ShowElement(e.Kind)) continue; // hidden layer: can't be grabbed or turned
                var a = e.Anchor;
                if (e.Kind == PlanElementKind.Player && e.CarId != 0 && CarById(els, e.CarId) != null)
                {
                    // сидит в машине: берётся только щелчком по своему кружку над сиденьем, иначе щелчок — по машине
                    var c = a + new Vector3(0, 0, SeatHeight);
                    var ray = p - camPos; float len = ray.Length();
                    float dc = len > 1e-3f ? Vector3.Cross(c - camPos, ray / len).Length() : Vector3.Distance(c, p);
                    float r = Math.Max(0.4f, 12f * PixelToWorld(c));
                    if (dc <= r && dc < bestD) { bestD = dc; best = e; }
                    continue;
                }
                float d = Vector2.Distance(new Vector2(a.X, a.Y), new Vector2(p.X, p.Y));
                if (Math.Abs(a.Z - p.Z) > 4f) continue;
                if (e.Kind == PlanElementKind.Car && InCarBody(e, p)) d = Math.Min(d, 1.0f); // щелчок по кузову — машина
                if (d < bestD) { bestD = d; best = e; }
            }
            return best;
        }

        private void EraseAt(Vector3 p)
        {
            if (ZoneEdit) EraseZonesAt(p);
            var r = EraserRadius;
            var p2 = new Vector2(p.X, p.Y);
            Stage.Elements.RemoveAll(e =>
            {
                if (!Layers.ShowElement(e.Kind)) return false; // hidden layer: the eraser leaves it alone
                switch (e.Kind)
                {
                    case PlanElementKind.Circle:
                        var c = new Vector2(e.Anchor.X, e.Anchor.Y);
                        return Math.Abs(Vector2.Distance(c, p2) - e.Radius) < r || Vector2.Distance(c, p2) < r;
                    case PlanElementKind.Arrow:
                    case PlanElementKind.Line:
                        for (int i = 0; i + 1 < e.Points.Count; i++)
                        {
                            if (DistToSegment(p2, e.Points[i], e.Points[i + 1]) < r) return true;
                        }
                        return e.Points.Count == 1 && Vector2.Distance(new Vector2(e.Points[0].X, e.Points[0].Y), p2) < r;
                    default:
                        return Vector2.Distance(new Vector2(e.Anchor.X, e.Anchor.Y), p2) < r;
                }
            });
            DropOrphanSeats();
        }

        private static float DistToSegment(Vector2 p, PlanPoint a3, PlanPoint b3)
        {
            var a = new Vector2(a3.X, a3.Y);
            var b = new Vector2(b3.X, b3.Y);
            var ab = b - a;
            float len2 = ab.LengthSquared();
            if (len2 < 1e-6f) return Vector2.Distance(p, a);
            float t = Math.Max(0, Math.Min(1, Vector2.Dot(p - a, ab) / len2));
            return Vector2.Distance(p, a + ab * t);
        }

        // ------------------------------------------------------------------ rendering (render thread)

        private const float Lift = 0.15f;
        private List<PlanElement> curFrame; // что рисуется в этом кадре (этап или кадр проигрывания)

        public void Render(Renderer renderer)
        {
            bool stageChanged;
            lock (SyncRoot)
            {
                stageChanged = AdvancePlayback();
                var lines = renderer.SelectionLineVerts;
                var tris = renderer.SelectionTriVerts;
                frameRenderer = renderer;
                if (renderer.camera != null) { camPos = renderer.camera.Position; camDir = renderer.camera.ViewDirection; }
                Models?.EnsureLoading();
                if (renderer.camera != null)
                {
                    var cp = renderer.camera.Position;
                    Marks.Render(renderer, cp);
                    MiamiShoot.Render(renderer, cp);
                    MiamiClimbs.Render(renderer, cp);
                }

                ringProbeBudget = 64;
                RenderZones(lines, tris);
                MiamiBans.CollectTris(tris, camPos, 0x553A3AE8u);
                MiamiBans.CollectTris(renderer.XrayTriVerts, camPos, 0x1E3A3AE8u, 600f); // сквозь здания — бледнее
                curFrame = FrameElements();
                foreach (var e in curFrame) RenderElement(e, lines, tris, false);
                if (grabbed != null && grabGhost != null && !Playing) RenderGhost(grabGhost, grabbed, lines, tris);
                RenderShots(curFrame, lines);
                if (draft != null) RenderElement(draft, lines, tris, true);
                if (!Playing) RenderSelection(lines, tris);
                RenderTraining(lines, tris);
                Models?.EndFrame();

                if (hoverHit && IsDrawingTool && !Training && (Prefs.CursorShow || Tool == PlanTool.Eraser))
                {
                    float r = Tool == PlanTool.Eraser ? EraserRadius : 0.35f * Math.Max(20, Prefs.CursorSize) / 100f;
                    uint col = Tool == PlanTool.Eraser ? 0xFFFFFFFF : CurrentColor;
                    if ((Tool == PlanTool.Player || Tool == PlanTool.Enemy || Tool == PlanTool.Car) && !HoverStandable) { col = 0xFF0000FF; r = Math.Max(r, 0.6f); } // red: can't stand here
                    Ring(lines, hoverPos + new Vector3(0, 0, Lift), r, col, 24);
                }
            }
            if (stageChanged) RaiseChanged();
        }

        private float PixelToWorld(Vector3 at)
        {
            // same approximation CodeWalker uses for its gizmos: size grows with distance
            return (at - camPos).Length() / camHeight;
        }

        private void RenderElement(PlanElement e, List<VertexTypePC> lines, List<VertexTypePC> tris, bool isDraft)
        {
            if (!isDraft && !Layers.ShowElement(e.Kind)) return; // Настройки → Слои
            uint col = e.Color;
            switch (e.Kind)
            {
                case PlanElementKind.Player:
                    if (e.CarId != 0 && curFrame != null && CarById(curFrame, e.CarId) != null) RenderSeated(e, lines, tris);
                    else { RenderPlayer(e, lines, tris); if (!Playing) { RenderCarPath(e, lines, tris); RenderTargetLine(e, curFrame ?? Stage.Elements, lines, tris); } }
                    break;
                case PlanElementKind.Enemy:
                    RenderEnemy(e, lines, tris);
                    break;
                case PlanElementKind.Car:
                    RenderCar(e, lines, tris);
                    if (!Playing) RenderCarPath(e, lines, tris);
                    break;
                case PlanElementKind.Arrow:
                    if (e.Points.Count == 2)
                    {
                        var a = e.Points[0].ToVector3() + new Vector3(0, 0, Lift);
                        var b = e.Points[1].ToVector3() + new Vector3(0, 0, Lift);
                        Ribbon(tris, lines, a, b, e.Width, col);
                        var d = b - a; d.Z = 0;
                        if (d.Length() > 0.01f)
                        {
                            d.Normalize();
                            var side = new Vector3(-d.Y, d.X, 0);
                            float head = Math.Max(1.2f, Math.Min(8f, e.Width * 14f * PixelToWorld(b)));
                            Ribbon(tris, lines, b, b - d * head + side * head * 0.6f, e.Width, col);
                            Ribbon(tris, lines, b, b - d * head - side * head * 0.6f, e.Width, col);
                        }
                    }
                    break;
                case PlanElementKind.Line:
                    for (int i = 0; i + 1 < e.Points.Count; i++)
                    {
                        Ribbon(tris, lines, e.Points[i].ToVector3() + new Vector3(0, 0, Lift),
                            e.Points[i + 1].ToVector3() + new Vector3(0, 0, Lift), e.Width, col);
                    }
                    break;
                case PlanElementKind.Circle:
                    if (e.Radius > 0.05f) Ring(lines, e.Anchor + new Vector3(0, 0, Lift), e.Radius, col, 72, tris, e.Width);
                    if (e.Radius >= EventCircleRadius - 0.5f)
                    {
                        // event circle: light translucent fill so the area reads from above
                        var c = e.Anchor + new Vector3(0, 0, Lift);
                        uint fill = (col & 0x00FFFFFF) | 0x28000000;
                        const int segs = 96;
                        for (int i = 0; i < segs; i++)
                        {
                            float a0 = i * MathUtil.TwoPi / segs, a1 = (i + 1) * MathUtil.TwoPi / segs;
                            Tri(tris, c, c + new Vector3((float)Math.Cos(a0), (float)Math.Sin(a0), 0) * e.Radius,
                                c + new Vector3((float)Math.Cos(a1), (float)Math.Sin(a1), 0) * e.Radius, fill);
                        }
                    }
                    break;
                case PlanElementKind.Number:
                    RenderNumber(e, lines, tris);
                    break;
            }
        }

        /// <summary>Полупрозрачный контур на старом месте перетаскиваемой метки и пунктир до нового.</summary>
        private void RenderGhost(PlanElement g, PlanElement now, List<VertexTypePC> lines, List<VertexTypePC> tris)
        {
            if (g.Points.Count == 0 || now.Points.Count == 0) return;
            var from = g.Anchor; var to = now.Anchor;
            if (Vector2.Distance(new Vector2(from.X, from.Y), new Vector2(to.X, to.Y)) < 0.3f) return;
            uint col = (g.Color & 0x00FFFFFF) | 0x70000000;
            var lift = new Vector3(0, 0, Lift);
            switch (g.Kind)
            {
                case PlanElementKind.Player:
                    Ring(lines, from + new Vector3(0, 0, 0.05f), 0.55f, col, 24, tris, 2f);
                    Ring(lines, from + new Vector3(0, 0, 1.8f), 0.15f, col, 12);
                    for (int i = 0; i < 4; i++)
                    {
                        float a = i * (float)Math.PI / 2;
                        var o = new Vector3((float)Math.Cos(a), (float)Math.Sin(a), 0) * 0.3f;
                        Line(lines, from + o + new Vector3(0, 0, 0.05f), from + o * 0.9f + new Vector3(0, 0, 1.35f), col);
                    }
                    break;
                case PlanElementKind.Car:
                {
                    var c = from + lift; var f = CarForward(g.Yaw); var r = CarRight(g.Yaw);
                    var p0 = c + f * 2.4f + r; var p1 = c + f * 2.4f - r; var p2 = c - f * 2.4f - r; var p3 = c - f * 2.4f + r;
                    Ribbon(tris, lines, p0, p1, 2f, col); Ribbon(tris, lines, p1, p2, 2f, col);
                    Ribbon(tris, lines, p2, p3, 2f, col); Ribbon(tris, lines, p3, p0, 2f, col);
                    break;
                }
                default:
                    Ring(lines, from + lift, 0.8f, col, 24, tris, 2f);
                    break;
            }
            // пунктир «откуда — куда»
            var a3 = from + lift; var b3 = to + lift;
            float len = (b3 - a3).Length();
            var d = (b3 - a3) / len;
            for (float t = 0; t < len; t += 1.5f) Line(lines, a3 + d * t, a3 + d * Math.Min(len, t + 0.8f), col);
        }

        private void RenderCar(PlanElement e, List<VertexTypePC> lines, List<VertexTypePC> tris)
        {
            bool drawn = Models != null && frameRenderer != null && Models.RenderCar(frameRenderer, e);
            var c = e.Anchor + new Vector3(0, 0, Lift);
            var fwd = new Vector3(-(float)Math.Sin(e.Yaw), (float)Math.Cos(e.Yaw), 0);
            var side = new Vector3(fwd.Y, -fwd.X, 0);
            uint col = e.Color;
            // footprint outline in the chosen colour (about 2 x 4.8 m), nose marked
            var p0 = c + fwd * 2.4f + side; var p1 = c + fwd * 2.4f - side;
            var p2 = c - fwd * 2.4f - side; var p3 = c - fwd * 2.4f + side;
            if (drawn) return; // the real car model is enough, no outline around it
            // placeholder until the model has loaded
            Line(lines, p0, p1, col); Line(lines, p1, p2, col); Line(lines, p2, p3, col); Line(lines, p3, p0, col);
            Line(lines, c + fwd * 2.4f, c + fwd * 3.4f, col);
        }

        private void RenderPlayer(PlanElement e, List<VertexTypePC> lines, List<VertexTypePC> tris)
        {
            var feet = e.Anchor;
            uint col = e.Color;
            const float height = 1.8f;
            const float bodyR = 0.3f;

            bool modelDrawn = Models != null && frameRenderer != null && Models.Render(frameRenderer, e);
            // ring under the feet in the player's colour
            Ring(lines, feet + new Vector3(0, 0, 0.05f), 0.55f, col, 24, tris, 2f);
            if (!modelDrawn)
            {
            // fallback body until the model is loaded: foot ring, head ring, four uprights
            Ring(lines, feet + new Vector3(0, 0, 0.05f), bodyR, col, 16);
            Ring(lines, feet + new Vector3(0, 0, height), 0.15f, col, 12);
            Ring(lines, feet + new Vector3(0, 0, height * 0.75f), bodyR * 0.9f, col, 16);
            for (int i = 0; i < 4; i++)
            {
                float a = i * (float)Math.PI / 2;
                var o = new Vector3((float)Math.Cos(a), (float)Math.Sin(a), 0) * bodyR;
                Line(lines, feet + o + new Vector3(0, 0, 0.05f), feet + o * 0.9f + new Vector3(0, 0, height * 0.75f), col);
            }
            }

            // facing (с наклоном Pitch вверх/вниз — Ctrl+колесо)
            float cosP = (float)Math.Cos(e.Pitch), sinP = (float)Math.Sin(e.Pitch);
            var fwd = new Vector3(-(float)Math.Sin(e.Yaw) * cosP, (float)Math.Cos(e.Yaw) * cosP, sinP);
            var eye = feet + new Vector3(0, 0, 1.6f);
            Line(lines, eye, eye + fwd * 1.2f, col);

            if (!e.ShowSector || !Layers.Sectors || e.SectorRange <= 0) return;
            if (e.SectorRange > MaxSectorRange) e.SectorRange = MaxSectorRange; // hit registration ends at 120 m

            var origin = feet + new Vector3(0, 0, 1.65f); // от головы, а не от середины туловища
            float range = e.SectorRange;
            if (RayHit != null) // упереть в стену/забор: не светить сквозь преграду
            {
                try { var h = RayHit(origin, fwd, range); if (h.HasValue && h.Value < range) range = Math.Max(0.5f, h.Value - 0.2f); }
                catch { }
            }
            if (SectorAsLine)
            {
                // пунктирная линия, куда стрелять
                DashLine(lines, origin, origin + fwd * range, col, 2.5f, 1.5f);
                // линейка: засечки каждые 10 м (крупные каждые 50 м)
                var sideV = new Vector3(-fwd.Y, fwd.X, 0);
                for (float m = 10f; m <= range + 0.01f; m += 10f)
                {
                    float halfLen = (m % 50f < 0.1f || 50f - (m % 50f) < 0.1f) ? 1.6f : 0.8f;
                    var cc = origin + fwd * m;
                    Line(lines, cc - sideV * halfLen, cc + sideV * halfLen, col);
                }
            }
            else
            {
                // сектор-веер: контур + полупрозрачная заливка
                float half = MathUtil.DegreesToRadians(Math.Max(1f, e.SectorAngle) * 0.5f);
                int steps = Math.Max(4, (int)(e.SectorAngle / 2f));
                uint fill = (col & 0x00FFFFFF) | 0x40000000;
                Vector3 prev = Vector3.Zero;
                for (int i = 0; i <= steps; i++)
                {
                    float a = e.Yaw - half + (2 * half) * i / steps;
                    var p = origin + new Vector3(-(float)Math.Sin(a), (float)Math.Cos(a), 0) * range;
                    if (i > 0) { Line(lines, prev, p, col); Tri(tris, origin, prev, p, fill); }
                    prev = p;
                }
                float a0 = e.Yaw - half, a1 = e.Yaw + half;
                Line(lines, origin, origin + new Vector3(-(float)Math.Sin(a0), (float)Math.Cos(a0), 0) * range, col);
                Line(lines, origin, origin + new Vector3(-(float)Math.Sin(a1), (float)Math.Cos(a1), 0) * range, col);
            }
        }

        /// <summary>Пунктирная линия от a до b: штрихи dash, промежутки gap (метры).</summary>
        private static void DashLine(List<VertexTypePC> lines, Vector3 a, Vector3 b, uint col, float dash, float gap)
        {
            var d = b - a; float len = d.Length();
            if (len < 1e-3f || dash <= 0f) return;
            var dir = d / len; float t = 0f; bool on = true;
            while (t < len)
            {
                float seg = on ? dash : gap;
                float t2 = Math.Min(len, t + seg);
                if (on) Line(lines, a + dir * t, a + dir * t2, col);
                t = t2; on = !on;
            }
        }

        // Seven-segment digits, drawn as lines facing the camera.
        //  _a_
        // f| |b
        //  -g-
        // e| |c
        //  -d-
        private static readonly int[] Segs = { 0x3F, 0x06, 0x5B, 0x4F, 0x66, 0x6D, 0x7D, 0x07, 0x7F, 0x6F };

        private void RenderNumber(PlanElement e, List<VertexTypePC> lines, List<VertexTypePC> tris)
        {
            var baseP = e.Anchor + new Vector3(0, 0, 2.2f);
            float h = Math.Max(0.6f, e.Size * PixelToWorld(baseP));
            float w = h * 0.55f;
            float stroke = h * 0.14f;
            var right = Vector3.Cross(camDir, Vector3.UnitZ);
            if (right.LengthSquared() < 1e-6f) right = Vector3.UnitX; else right.Normalize();
            var up = Vector3.UnitZ;
            if (Math.Abs(camDir.Z) > 0.9f) up = -Vector3.Normalize(Vector3.Cross(right, camDir));

            string s = e.Number.ToString();
            float total = s.Length * w * 1.45f;
            var start = baseP - right * (total * 0.5f);
            for (int i = 0; i < s.Length; i++)
            {
                int dgt = s[i] - '0';
                if (dgt < 0 || dgt > 9) continue;
                var o = start + right * (i * w * 1.45f);
                Vector3 P(float x, float y) => o + right * (x * w) + up * (y * h);
                int m = Segs[dgt];
                if ((m & 0x01) != 0) Stroke(tris, P(0, 1), P(1, 1), stroke, e.Color);
                if ((m & 0x02) != 0) Stroke(tris, P(1, 1), P(1, 0.5f), stroke, e.Color);
                if ((m & 0x04) != 0) Stroke(tris, P(1, 0.5f), P(1, 0), stroke, e.Color);
                if ((m & 0x08) != 0) Stroke(tris, P(0, 0), P(1, 0), stroke, e.Color);
                if ((m & 0x10) != 0) Stroke(tris, P(0, 0.5f), P(0, 0), stroke, e.Color);
                if ((m & 0x20) != 0) Stroke(tris, P(0, 1), P(0, 0.5f), stroke, e.Color);
                if ((m & 0x40) != 0) Stroke(tris, P(0, 0.5f), P(1, 0.5f), stroke, e.Color);
            }
            Line(lines, e.Anchor + new Vector3(0, 0, 0.1f), baseP - up * 0.1f, e.Color);
        }

        /// <summary>A thick segment facing the camera, with square caps.</summary>
        private void Stroke(List<VertexTypePC> tris, Vector3 a, Vector3 b, float thickness, uint col)
        {
            var d = b - a;
            if (d.LengthSquared() < 1e-8f) return;
            d.Normalize();
            var side = Vector3.Cross(d, camDir);
            if (side.LengthSquared() < 1e-8f) return;
            side.Normalize();
            float t = thickness * 0.5f;
            a -= d * t; b += d * t;
            Tri(tris, a + side * t, b + side * t, b - side * t, col);
            Tri(tris, a + side * t, b - side * t, a - side * t, col);
        }

        // ------------------------------------------------------------------ primitives

        private static void Line(List<VertexTypePC> lines, Vector3 a, Vector3 b, uint col)
        {
            lines.Add(new VertexTypePC { Position = a, Colour = col });
            lines.Add(new VertexTypePC { Position = b, Colour = col });
        }

        private static void Tri(List<VertexTypePC> tris, Vector3 a, Vector3 b, Vector3 c, uint col)
        {
            tris.Add(new VertexTypePC { Position = a, Colour = col });
            tris.Add(new VertexTypePC { Position = b, Colour = col });
            tris.Add(new VertexTypePC { Position = c, Colour = col });
            // both faces, so it shows from below too
            tris.Add(new VertexTypePC { Position = a, Colour = col });
            tris.Add(new VertexTypePC { Position = c, Colour = col });
            tris.Add(new VertexTypePC { Position = b, Colour = col });
        }

        /// <summary>A flat thick line: width is in screen pixels, so it stays readable from far away.</summary>
        private void Ribbon(List<VertexTypePC> tris, List<VertexTypePC> lines, Vector3 a, Vector3 b, float widthPx, uint col)
        {
            Line(lines, a, b, col);
            var d = b - a; d.Z = 0;
            if (d.LengthSquared() < 1e-6f)
            {
                // vertical segment: two crossed quads so it reads from any side
                float va = Math.Max(0.08f, widthPx * PixelToWorld(a)) * 0.5f;
                float vb = Math.Max(0.08f, widthPx * PixelToWorld(b)) * 0.5f;
                foreach (var s in new[] { Vector3.UnitX, Vector3.UnitY })
                {
                    Tri(tris, a + s * va, b + s * vb, b - s * vb, col);
                    Tri(tris, a + s * va, b - s * vb, a - s * va, col);
                }
                return;
            }
            d.Normalize();
            var side = new Vector3(-d.Y, d.X, 0);
            float wa = Math.Max(0.08f, widthPx * PixelToWorld(a)) * 0.5f;
            float wb = Math.Max(0.08f, widthPx * PixelToWorld(b)) * 0.5f;
            var a0 = a + side * wa; var a1 = a - side * wa;
            var b0 = b + side * wb; var b1 = b - side * wb;
            Tri(tris, a0, b0, b1, col);
            Tri(tris, a0, b1, a1, col);
        }

        private void Ring(List<VertexTypePC> lines, Vector3 c, float r, uint col, int segs,
            List<VertexTypePC> tris = null, float widthPx = 0)
        {
            Vector3 prev = c + new Vector3(r, 0, 0);
            for (int i = 1; i <= segs; i++)
            {
                float a = i * MathUtil.TwoPi / segs;
                var p = c + new Vector3((float)Math.Cos(a) * r, (float)Math.Sin(a) * r, 0);
                if (tris != null) Ribbon(tris, lines, prev, p, widthPx, col);
                else Line(lines, prev, p, col);
                prev = p;
            }
        }
    }
}
