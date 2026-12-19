using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace CodeWalker.Planner
{
    /// <summary>A named place on the map the camera can fly to.</summary>
    public class MapLocation
    {
        public string Name;
        public float X, Y;
        public MapLocation(string name, float x, float y) { Name = name; X = x; Y = y; }
    }

    /// <summary>
    /// Map lists for the three modes. Coordinates are first approximations of the GTA areas
    /// and are meant to be corrected in the zone editor.
    /// </summary>
    public static class MapLocations
    {
        public static readonly string[] Modes = { "Капт", "МСЛ", "ВЗЗ" };

        public static readonly MapLocation[][] Lists =
        {
            new[]
            {
                // centres of the capt circles — the zone models from Miami Graphics (heix.rpf), Data\zones.json
                new MapLocation("Ветряки", 2228, 2059),
                new MapLocation("Завод", 447, -2023),
                new MapLocation("Майкл", -942, 114),
                new MapLocation("Миррор", 1062, -556),
                new MapLocation("Муравейник", 261, -1967),
                new MapLocation("Палето", -6, 6466),
                new MapLocation("Пирс", -1508, -982),
                new MapLocation("Ребл", 1020, 2361),
                new MapLocation("Сэнди", 1861, 3727),
                new MapLocation("Татушка", 1346, -1726),
                new MapLocation("Ферма", 2407, 4903),
                new MapLocation("Церковь", 33, -1521),
                new MapLocation("Яки", -1613, 107),
            },
            new[]
            {
                // centres of the MCL grids as drawn on the redux minimap (Data\zones.json)
                new MapLocation("Гетто", 106, -1694),
                new MapLocation("Миррор", 702, -466),
                new MapLocation("Сити", -977, -585),
                new MapLocation("Вайнвуд", -390, 332),
                new MapLocation("Индастриал", 1315, -1767),
                new MapLocation("Хармони", 593, 2220),
                new MapLocation("Ветряки", 2618, 1672),
                new MapLocation("Сандик", 2231, 3672),
                new MapLocation("Ферма", 2322, 4678),
            },
            new[]
            {
                new MapLocation("Редвуд", 592, 2216),
                new MapLocation("Виноградник", -2289, 1817),
                new MapLocation("Ветряки", 2603, 1676),
            },
        };
    }

    /// <summary>Left side: icon rail with tools plus a settings column, laid out like the original planner.</summary>
    public class PlannerPanel : Panel
    {
        /// <summary>Запуск тренировки — подставляет WorldForm.</summary>
        public static Action StartTraining;

        public static readonly string LibraryFolder =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Планировщик каптов", "Стратегии");

        private readonly PlanController ctl;
        private readonly Func<SharpDX.Vector3> getCameraPos;
        private readonly Action<float, float> flyTo;
        private readonly Action focusMap;
        private readonly Action<int> eyes;

        private static readonly PlanTool[] RailTools =
        {
            PlanTool.Camera, PlanTool.Arrow, PlanTool.Pencil, PlanTool.Player, PlanTool.Number,
            PlanTool.Circle, PlanTool.Eraser, PlanTool.Car, PlanTool.Enemy,
        };
        private static readonly Dictionary<PlanTool, string> ToolNames = new Dictionary<PlanTool, string>
        {
            { PlanTool.Camera, "Выбор (камера)" }, { PlanTool.Arrow, "Стрелка" }, { PlanTool.Pencil, "Карандаш" },
            { PlanTool.Player, "Игрок" }, { PlanTool.Number, "Номер" }, { PlanTool.Circle, "Круг" },
            { PlanTool.Eraser, "Ластик" }, { PlanTool.Car, "Машина" }, { PlanTool.EventCircle, "Круг мероприятия" },
            { PlanTool.ZoneDraw, "Редактор зон" }, { PlanTool.Enemy, "Противник" },
        };
        private static readonly Dictionary<PlanTool, string> ToolHints = new Dictionary<PlanTool, string>
        {
            { PlanTool.Camera, "Зажать ЛКМ на карте — вращать камеру вокруг точки, WASD — лететь, колесо — ближе/дальше. Перетащить метку — передвинуть; метку на машину — посадить, с машины — высадить. Shift + колесо над меткой — повернуть. Ctrl + рамка или Ctrl + щелчок — выделить несколько (группе можно дать общий маршрут), Delete — удалить. Пробел — проиграть этапы." },
            { PlanTool.Arrow, "Щелчок — начало, щелчок — конец. Esc — отменить." },
            { PlanTool.Pencil, "Зажать ЛКМ и вести — линия от руки." },
            { PlanTool.Player, "Щелчок — поставить игрока. Зажать и тянуть — куда он смотрит. Щелчок по машине — посадить в неё. На стену поставить нельзя." },
            { PlanTool.Number, "Щелчок — номер, следующий растёт сам." },
            { PlanTool.Circle, "Щелчок — центр, щелчок — радиус." },
            { PlanTool.Eraser, "Зажать ЛКМ и вести — стереть всё под кружком. Ctrl+Z вернёт." },
            { PlanTool.Car, "Щелчок — поставить машину. Зажать и тянуть — куда смотрит капот. Щелчок по машине — путь точками, Enter — готово, Backspace — убрать точку, Esc — убрать путь." },
            { PlanTool.EventCircle, "Щелчок — центр круга мероприятия, радиус 100 м." },
            { PlanTool.Enemy, "Щелчок — поставить противника (красный). Чтобы игрок его убил: выберите игрока, «Маршрут выбранного игрока», точки, затем щелчок по противнику." },
            { PlanTool.ZoneDraw, "Щелчки — углы зоны, Enter — готово, Backspace — убрать угол. F1 зона, F2 чужая граница, F3 запретка, F4 прострел, F5 залаз, F6 спавн (щелчок — место, щелчок — куда капот). Ластик стирает зоны. Ctrl+Shift+E — выйти." },
        };

        private IconRail rail;
        private Panel column;
        private Label toolName, toolHint;
        private SwatchRow swatches;
        private FlatSlider widthSlider, angleSlider, rangeSlider, speedSlider, sensSlider, playerSpeedSlider;
        private FlatToggle sectorToggle, styleToggle;
        private Segmented eyesSeg, modeSeg;
        private ComboBox mapBox;
        private FlatButton eventButton;
        private int mode;
        private bool updating;

        public PlannerPanel(PlanController controller, Func<SharpDX.Vector3> getCameraPos, Action<float, float> flyTo, Action focusMap, Action<int> eyes)
        {
            ctl = controller;
            this.getCameraPos = getCameraPos;
            this.flyTo = flyTo;
            this.focusMap = focusMap;
            this.eyes = eyes;

            Dock = DockStyle.Left;
            Width = 52 + 256;
            BackColor = Theme.Bg;
            DoubleBuffered = true;

            Build();
            ctl.Changed += OnChanged;
            RefreshAll();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ctl.Changed -= OnChanged;
            base.Dispose(disposing);
        }

        private void OnChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) BeginInvoke(new Action(RefreshAll));
            else RefreshAll();
        }

        // ------------------------------------------------------------------ layout

        private int y;
        private const int Pad = 16;
        private int W => column.ClientSize.Width - Pad * 2;

        private T Add<T>(T c, int height, int gap = 8) where T : Control
        {
            c.Left = Pad; c.Top = y; c.Width = W; c.Height = height;
            c.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
            column.Controls.Add(c);
            y += height + gap;
            return c;
        }

        private void Section(string text)
        {
            if (y > 12)
            {
                var sep = new Panel { BackColor = Theme.Line };
                Add(sep, 1, 14);
            }
            Add(new Label { Text = text, ForeColor = Theme.Dim, Font = Theme.Label, BackColor = Theme.Bg }, 18, 6);
        }

        private FlatSlider Slider(string caption, int min, int max, int value, Func<int, string> fmt, Action<int> set)
        {
            var s = Add(new FlatSlider { Caption = caption, Minimum = min, Maximum = max, Format = fmt }, 44, 4);
            s.Value = value;
            s.ValueChanged += v => { if (!updating) set(v); };
            s.Released += () => focusMap();
            return s;
        }

        private void Build()
        {
            rail = new IconRail { Tools = RailTools };
            var tips = new string[RailTools.Length];
            for (int i = 0; i < RailTools.Length; i++) tips[i] = $"{(int)RailTools[i]} · {ToolNames[RailTools[i]]}";
            rail.Tips = tips;
            rail.Picked += t => { ctl.SetTool(t); focusMap(); };

            column = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, AutoScroll = true };
            Controls.Add(column);
            Controls.Add(rail);
            // a hairline between the column and the 3D view
            Controls.Add(new Panel { Dock = DockStyle.Right, Width = 1, BackColor = Theme.Line });

            y = 14;

            // tool
            Add(new Label { Text = "Инструмент", ForeColor = Theme.Dim, Font = Theme.Label, BackColor = Theme.Bg }, 18, 2);
            toolName = Add(new Label { ForeColor = Theme.Fg, Font = Theme.Title, BackColor = Theme.Bg }, 24, 2);
            toolHint = Add(new Label { ForeColor = Theme.Dim, Font = Theme.Small, BackColor = Theme.Bg }, 46, 6);

            // colour
            Section("Цвет и толщина");
            swatches = Add(new SwatchRow { Colors = PlanController.Palette }, 32, 2);
            swatches.Picked += c => { ctl.PickColor(c); focusMap(); };
            Add(new Label { Text = "Щелчок по цвету — перекрасить выбранную метку", ForeColor = Theme.Faint, Font = Theme.Small, BackColor = Theme.Bg }, 16, 6);
            widthSlider = Slider("Толщина линий", 1, 12, (int)ctl.LineWidth, v => v + " px", v => ctl.LineWidth = v);

            // player
            Section("Игрок");
            sectorToggle = Add(new FlatToggle { Text = "Сектор стрельбы", Checked = ctl.PlayerSector }, 28, 4);
            sectorToggle.Toggled += on => { ctl.SetSectorOnAll(on); focusMap(); };
            styleToggle = Add(new FlatToggle { Text = "Пунктир (вместо веера)", Checked = ctl.SectorAsLine }, 28, 4);
            styleToggle.Toggled += on => { if (ctl.SectorAsLine != on) ctl.ToggleSectorStyle(); focusMap(); };
            angleSlider = Slider("Угол сектора", 2, 120, (int)ctl.PlayerSectorAngle, v => v + "°", v => ctl.SetSectorAngleAll(v));
            rangeSlider = Slider("Дальность", 5, (int)PlanController.MaxSectorRange, (int)ctl.PlayerSectorRange, v => v + " м", v => ctl.SetSectorRangeAll(v));
            playerSpeedSlider = Slider("Скорость бега", 0, 30, (int)ctl.PlayerSpeedKmh, v => v == 0 ? "авто" : v + " км/ч", v => ctl.SetPlayerSpeed(v));
            Add(new Label { Text = "Глаза метки", ForeColor = Theme.Fg, Font = Theme.Body, BackColor = Theme.Bg }, 18, 4);
            eyesSeg = Add(new Segmented { Items = new[] { "1-е лицо", "Близко", "Средне", "Далеко" } }, 30, 4);
            eyesSeg.SelectedIndex = -1;
            eyesSeg.SelectedChanged += i => { eyes(i); };
            Add(new Label { Text = "Камера встаёт на место выбранного игрока", ForeColor = Theme.Faint, Font = Theme.Small, BackColor = Theme.Bg }, 16, 6);

            // flight
            Section("Камера");
            speedSlider = Slider("Скорость полёта", 5, 200, ctl.FlySpeedPercent, v => v + " %", v => ctl.FlySpeedPercent = v);
            sensSlider = Slider("Поворот мышью", 20, 300, ctl.MouseSensPercent, v => v + " %", v => ctl.MouseSensPercent = v);
            Add(new Label { Text = "Зажать ЛКМ — вращать вокруг точки", ForeColor = Theme.Faint, Font = Theme.Small, BackColor = Theme.Bg }, 16, 2);
            Add(new Label { Text = "WASD — лететь, Shift — в 5 раз быстрее, Ctrl — медленнее", ForeColor = Theme.Faint, Font = Theme.Small, BackColor = Theme.Bg }, 30, 6);

            // location
            Section("Локация");
            modeSeg = Add(new Segmented { Items = MapLocations.Modes }, 30, 6);
            modeSeg.SelectedChanged += i => { mode = i; FillMaps(); focusMap(); };
            mapBox = Add(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Raised, ForeColor = Theme.Fg, Font = Theme.Body }, 28, 8);
            mapBox.SelectedIndexChanged += (s, e) =>
            {
                if (updating) return;
                if (mapBox.SelectedIndex <= 0) { ctl.SetActiveMap(null, null); return; }
                var loc = MapLocations.Lists[mode][mapBox.SelectedIndex - 1];
                ctl.SetActiveMap(MapLocations.Modes[mode], loc.Name);
                flyTo(loc.X, loc.Y);
                focusMap();
            };
            eventButton = Add(new FlatButton { Text = "Круг мероприятия (100 м)" }, 30, 8);
            eventButton.Click += (s, e) =>
            {
                ctl.SetTool(ctl.Tool == PlanTool.EventCircle ? PlanTool.Camera : PlanTool.EventCircle);
                focusMap();
            };
            FillMaps();

            // маршрут человечка: точки, по которым он бежит при проигрывании (на крыши — залезает)
            Section("Маршрут");
            var route = Add(new FlatButton { Text = "Маршрут (игрок, машина или группа)" }, 30, 6);
            route.Click += (s, e) =>
            {
                if (!ctl.StartRoute())
                    MessageBox.Show("Сначала выберите игрока или машину: щёлкните по ним стрелкой «Выбор».\nГруппу — Ctrl + рамка или Ctrl + щелчок по каждому.\nИгроку в машине маршрут не нужен — он едет с машиной.", "Маршрут", MessageBoxButtons.OK, MessageBoxIcon.Information);
                focusMap();
            };
            var unload = Add(new FlatButton { Text = "Высадить в конце пути" }, 30, 6);
            unload.Click += (s, e) =>
            {
                int n = ctl.UnloadAtEnd();
                if (n == -1)
                    MessageBox.Show("Сначала выберите машину (или группу машин Ctrl + рамкой) и нарисуйте ей маршрут.", "Высадка", MessageBoxButtons.OK, MessageBoxIcon.Information);
                else if (n == -2)
                    MessageBox.Show("Слишком много этапов.", "Высадка", MessageBoxButtons.OK, MessageBoxIcon.Information);
                else if (n == 0)
                    MessageBox.Show("Машина доедет, но в ней никого нет. Посадите людей: перетащите метку на машину.", "Высадка", MessageBoxButtons.OK, MessageBoxIcon.Information);
                focusMap();
            };
            var runRoutes = Add(new FlatButton { Text = "▶  Запуск" }, 30, 6);
            runRoutes.Click += (s, e) => { ctl.PlayRoutes(); focusMap(); };
            Add(new Label { Text = "План: машины → «Маршрут» → «Высадить в конце пути»\n→ высаженные уже выделены → «Маршрут» → куда бегут\nГруппа: Ctrl + рамка / Ctrl + щелчок, бегут строем\nЩелчки — точки (на крышу — залезет), Enter — готово\nПКМ зажать — повернуть камеру, WASD — лететь\nЩелчок по противнику — убить его в конце\n«Запуск» — весь план с начала\nBackspace — убрать точку, Esc — убрать маршрут", ForeColor = Theme.Faint, Font = Theme.Small, BackColor = Theme.Bg }, 32, 8);

            // тренировка: бег и стрельба от лица игрока
            Section("Тренировка");
            var train = Add(new FlatButton { Text = "Тренировка" }, 30, 6);
            train.Click += (s, e) => { focusMap(); StartTraining?.Invoke(); };
            Add(new Label { Text = "WASD — бег, Shift — спринт, Ctrl — шаг, пробел — прыжок\nЛКМ — стрелять, ПКМ — прицел, V — вид, Esc — выйти", ForeColor = Theme.Faint, Font = Theme.Small, BackColor = Theme.Bg }, 32, 8);

            // stage
            Section("Этап");
            var undoBtn = Add(new FlatButton { Text = "↶ Назад (отменить)" }, 30, 6);
            undoBtn.Click += (s, e) => { ctl.Undo(); focusMap(); };
            var redoBtn = Add(new FlatButton { Text = "↷ Вперёд (вернуть)" }, 30, 8);
            redoBtn.Click += (s, e) => { ctl.Redo(); focusMap(); };
            var clear = Add(new FlatButton { Text = "Очистить этап" }, 30, 8);
            clear.Click += (s, e) =>
            {
                if (MessageBox.Show("Стереть всё на этом этапе?", "Очистить", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    ctl.ClearStage();
                focusMap();
            };
            Add(new Label { Text = "Ctrl+Z — отменить, Ctrl+Y — вернуть, Delete — удалить\nПробел — проиграть этапы, Tab — спрятать панель", ForeColor = Theme.Faint, Font = Theme.Small, BackColor = Theme.Bg }, 32, 12);

            // быстрые слоты тактик: сохранить текущее как Атаку/Защиту и вернуть одной кнопкой (даже после очистки)
            Section("Тактики");
            var loadA = Add(new FlatButton { Text = "⚔  Атака", Primary = true }, 30, 6);
            loadA.Click += (s, e) => { LoadSlot("attack", "Атака"); focusMap(); };
            var loadD = Add(new FlatButton { Text = "🛡  Защита", Primary = true }, 30, 6);
            loadD.Click += (s, e) => { LoadSlot("defense", "Защита"); focusMap(); };
            var saveA = Add(new FlatButton { Text = "💾 Сохранить как Атаку" }, 30, 6);
            saveA.Click += (s, e) => { SaveSlot("attack", "Атака"); focusMap(); };
            var saveD = Add(new FlatButton { Text = "💾 Сохранить как Защиту" }, 30, 6);
            saveD.Click += (s, e) => { SaveSlot("defense", "Защита"); focusMap(); };
            Add(new Label { Text = "Сохрани тактику, а потом кнопкой «Атака»/«Защита» вернёшь\nвсе метки — даже если очистил этап.", ForeColor = Theme.Faint, Font = Theme.Small, BackColor = Theme.Bg }, 32, 12);
        }

        private static string SlotPath(string slot) => Path.Combine(LibraryFolder, "_тактика_" + slot + Plan.FileExtension);

        private void SaveSlot(string slot, string name)
        {
            try
            {
                Directory.CreateDirectory(LibraryFolder);
                ctl.SaveCopy(SlotPath(slot), getCameraPos());
                MessageBox.Show("Тактика «" + name + "» сохранена.\nВернуть её — кнопкой «" + name + "».", "Тактики", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { MessageBox.Show("Не удалось сохранить: " + ex.Message, "Тактики", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private void LoadSlot(string slot, string name)
        {
            var p = SlotPath(slot);
            if (!File.Exists(p)) { MessageBox.Show("Тактика «" + name + "» ещё не сохранена.\nСначала нажми «Сохранить как " + name + "».", "Тактики", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (!ConfirmDiscard()) return;
            try { ctl.Load(p); }
            catch (Exception ex) { MessageBox.Show("Не удалось загрузить: " + ex.Message, "Тактики", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private void FillMaps()
        {
            updating = true;
            try
            {
                mapBox.BeginUpdate();
                mapBox.Items.Clear();
                mapBox.Items.Add("— выберите карту —");
                foreach (var l in MapLocations.Lists[mode]) mapBox.Items.Add(l.Name);
                mapBox.SelectedIndex = 0;
                mapBox.EndUpdate();
                ctl.SetActiveMap(null, null);
                eventButton.Visible = mode != 0; // event circle belongs to MSL / VZZ
            }
            finally { updating = false; }
        }

        // ------------------------------------------------------------------ refresh

        private void RefreshAll()
        {
            updating = true;
            try
            {
                rail.Current = ctl.Tool;
                rail.Invalidate();
                toolName.Text = ToolNames.TryGetValue(ctl.Tool, out var n) ? n : "";
                if (ctl.Tool == PlanTool.ZoneDraw)
                {
                    var kindNames = new[] { "зона", "граница", "запретка", "прострел", "залаз", "круг капта", "спавн" };
                    int ki = (int)ctl.ZoneDraftKind;
                    toolName.Text += " · " + (ki >= 0 && ki < kindNames.Length ? kindNames[ki] : ctl.ZoneDraftKind.ToString());
                }
                toolHint.Text = ToolHints.TryGetValue(ctl.Tool, out var h) ? h : "";
                swatches.Current = ctl.CurrentColor;
                swatches.Invalidate();
                eventButton.Active = ctl.Tool == PlanTool.EventCircle;
                eventButton.Invalidate();
                widthSlider.Value = (int)ctl.LineWidth;
                angleSlider.Value = (int)ctl.PlayerSectorAngle;
                rangeSlider.Value = (int)ctl.PlayerSectorRange;
                if (playerSpeedSlider != null) playerSpeedSlider.Value = (int)ctl.SelectedPlayerSpeed;
                speedSlider.Value = ctl.FlySpeedPercent;
                sensSlider.Value = ctl.MouseSensPercent;
                sectorToggle.Checked = ctl.PlayerSector;
                if (styleToggle != null) styleToggle.Checked = ctl.SectorAsLine;
            }
            finally { updating = false; }
        }

        // ------------------------------------------------------------------ files

        public bool ConfirmDiscard()
        {
            if (!ctl.SaveAllowed) return true; // гость в лобби сохранять не может — не спрашиваем
            if (!ctl.Dirty) return true;
            var r = MessageBox.Show("Сохранить изменения в «" + ctl.Plan.Name + "»?", "Стратегия", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) return false;
            if (r == DialogResult.Yes) return SavePlan(false);
            return true;
        }

        public void NewPlan()
        {
            if (!ConfirmDiscard()) return;
            ctl.NewPlan();
        }

        public void OpenPlan()
        {
            if (!ConfirmDiscard()) return;
            using (var d = new LibraryForm(LibraryFolder))
            {
                if (d.ShowDialog(this) != DialogResult.OK || d.ChosenPath == null)
                {
                    // поменяли карточку у открытой стратегии — перечитать, иначе следующее сохранение её затрёт
                    var cur = ctl.FilePath;
                    if (cur != null && d.Edited.Contains(cur) && System.IO.File.Exists(cur))
                        try { ctl.Load(cur); } catch { }
                    return;
                }
                try
                {
                    ctl.Load(d.ChosenPath);
                    var cam = ctl.Plan.CameraPosition;
                    if (cam.HasValue) flyTo(cam.Value.X, cam.Value.Y);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Не удалось открыть файл:\n" + ex.Message, "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        public bool SavePlan(bool saveAs)
        {
            if (!ctl.SaveAllowed)
            {
                MessageBox.Show("Сохранять план может только создатель лобби.\nТы подключён как участник — правь вместе, но сохранить к себе нельзя.",
                    "Лобби", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            string path = ctl.FilePath;
            if (saveAs || string.IsNullOrEmpty(path))
            {
                Directory.CreateDirectory(LibraryFolder);
                using (var d = new SaveFileDialog { InitialDirectory = LibraryFolder, FileName = SafeName(ctl.Plan.Name) + Plan.FileExtension, Filter = "Стратегии (*.plan)|*.plan" })
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return false;
                    path = d.FileName;
                }
            }
            try
            {
                ctl.Save(path, getCameraPos());
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось сохранить:\n" + ex.Message, "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private static string SafeName(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return string.IsNullOrWhiteSpace(name) ? "Стратегия" : name.Trim();
        }

        public static string Prompt(IWin32Window owner, string title, string value, bool allowEmpty = false)
        {
            using (var f = new Form { Text = title, Width = 380, Height = 150, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, BackColor = Theme.Bg, ForeColor = Theme.Fg, Font = Theme.Body })
            {
                var tb = new TextBox { Left = 16, Top = 16, Width = 332, Text = value, BackColor = Theme.Raised, ForeColor = Theme.Fg, BorderStyle = BorderStyle.FixedSingle };
                var ok = new Button { Text = "Готово", Left = 168, Top = 56, Width = 86, Height = 30, DialogResult = DialogResult.OK, FlatStyle = FlatStyle.Flat, BackColor = Theme.Accent, ForeColor = Color.White };
                var cancel = new Button { Text = "Отмена", Left = 262, Top = 56, Width = 86, Height = 30, DialogResult = DialogResult.Cancel, FlatStyle = FlatStyle.Flat, BackColor = Theme.Raised, ForeColor = Theme.Fg };
                ok.FlatAppearance.BorderSize = 0; cancel.FlatAppearance.BorderSize = 0;
                f.Controls.AddRange(new Control[] { tb, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                if (f.ShowDialog(owner) != DialogResult.OK) return null;
                var t = (tb.Text ?? "").Trim();
                return (allowEmpty || t.Length > 0) ? t : null; // allowEmpty: пустое — тоже результат (чтобы стереть ник)
            }
        }
    }

    /// <summary>Thin bar across the top: strategy name, library, new, save.</summary>
    public class PlannerTopBar : Panel
    {
        private readonly PlanController ctl;
        private readonly Label nameLabel, stateLabel;
        private readonly FlatButton update;
        private Updater.Info updateInfo;
        private bool updating;

        public PlannerTopBar(PlanController ctl, PlannerPanel panel, Action focusMap)
        {
            this.ctl = ctl;
            Dock = DockStyle.Top;
            Height = 44;
            BackColor = Theme.Rail;
            DoubleBuffered = true;

            var brand = new Label { Text = "Планер", Font = Theme.Title, ForeColor = Theme.Fg, AutoSize = true, Left = 16, Top = 12, BackColor = Theme.Rail };
            var lib = new FlatButton { Text = "Библиотека", Left = 150, Top = 7, Width = 104, BackColor = Theme.Rail };
            lib.Click += (s, e) => { panel.OpenPlan(); focusMap(); };
            nameLabel = new Label { Font = Theme.Label, ForeColor = Theme.Fg, AutoSize = true, Left = 270, Top = 14, Cursor = Cursors.Hand, BackColor = Theme.Rail };
            nameLabel.Click += (s, e) =>
            {
                var card = new Plan { Name = ctl.Plan.Name, Side = ctl.Plan.Side, Note = ctl.Plan.Note };
                if (StrategyCardForm.Edit(FindForm(), card)) ctl.SetCard(card.Name, card.Side, card.Note);
                focusMap();
            };
            new ToolTip().SetToolTip(nameLabel, "Щелчок — карточка стратегии: название, сторона, описание");
            stateLabel = new Label { Font = Theme.Small, ForeColor = Theme.Faint, AutoSize = true, Top = 15, BackColor = Theme.Rail };

            var save = new FlatButton { Text = "Сохранить", Primary = true, Width = 110, Top = 7, Anchor = AnchorStyles.Top | AnchorStyles.Right, BackColor = Theme.Rail };
            save.Click += (s, e) => { panel.SavePlan(false); focusMap(); };
            var neu = new FlatButton { Text = "Новая", Width = 84, Top = 7, Anchor = AnchorStyles.Top | AnchorStyles.Right, BackColor = Theme.Rail };
            neu.Click += (s, e) => { panel.NewPlan(); focusMap(); };

            // вышла новая версия — кнопка рядом с названием стратегии
            update = new FlatButton { Primary = true, Width = 170, Top = 7, Visible = false, BackColor = Theme.Rail };
            update.Click += (s, e) => RunUpdate(panel);
            Updater.Offer = info => { if (IsHandleCreated) BeginInvoke(new Action(() => ShowUpdate(info))); };
            Updater.StartNow = info => { if (IsHandleCreated) BeginInvoke(new Action(() => { ShowUpdate(info); RunUpdate(panel); })); };

            Controls.AddRange(new Control[] { brand, lib, nameLabel, stateLabel, save, neu, update });
            Resize += (s, e) => { save.Left = Width - save.Width - 16; neu.Left = save.Left - neu.Width - 8; };
            Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Theme.Line });
            SettingsPanel.AttachButton(this, focusMap); // "Настройки" → Слои

            ctl.Changed += Refresh2;
            Refresh2();
        }

        private void Refresh2()
        {
            if (IsDisposed) return;
            if (IsHandleCreated && InvokeRequired) { BeginInvoke(new Action(Refresh2)); return; }
            nameLabel.Text = ctl.Plan.Name + (string.IsNullOrEmpty(ctl.Plan.Side) ? "" : "  ·  " + PlanSide.Title(ctl.Plan.Side));
            stateLabel.Left = nameLabel.Right + 10;
            stateLabel.Text = ctl.Dirty ? "не сохранено" : "сохранено";
            update.Left = stateLabel.Right + 16;
        }

        private void ShowUpdate(Updater.Info info)
        {
            if (updating) return;
            updateInfo = info;
            update.Text = "Обновить до " + info.VersionText;
            new ToolTip().SetToolTip(update, "Вышла новая версия Планера. Скачается и установится сама, Планер откроется заново.");
            update.Visible = true;
            Refresh2();
        }

        private void RunUpdate(PlannerPanel panel)
        {
            if (updating || updateInfo == null) return;
            if (!panel.ConfirmDiscard()) return; // стратегию — сохранить или нет, как при закрытии
            updating = true;
            var info = updateInfo;
            update.Text = "Скачиваю…";
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var setup = Updater.Download(info, pct => { if (IsHandleCreated) BeginInvoke(new Action(() => update.Text = "Скачиваю " + pct + " %")); });
                    BeginInvoke(new Action(() => { update.Text = "Устанавливаю…"; Updater.InstallAndExit(setup); }));
                }
                catch (Exception ex)
                {
                    BeginInvoke(new Action(() =>
                    {
                        updating = false;
                        update.Text = "Обновить до " + info.VersionText;
                        MessageBox.Show(FindForm(), "Не удалось скачать обновление:\n" + ex.Message, "Обновление", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }));
                }
            });
        }
    }

    /// <summary>Small floating bar over the map: stages on the left, counters on the right.</summary>
    public class StageBar : FlatControl
    {
        private readonly PlanController ctl;
        private readonly List<(RectangleF r, Action a, string tip)> hits = new List<(RectangleF, Action, string)>();
        private readonly ToolTip tip = new ToolTip();
        private string tipShown;

        public StageBar(PlanController ctl)
        {
            this.ctl = ctl;
            Height = 34;
            Width = 160; // настоящая ширина считается при рисовании; с нулевой шириной полоса не рисовалась вовсе
            BackColor = Theme.Rail;
            ctl.Changed += () => { if (IsHandleCreated) BeginInvoke(new Action(Invalidate)); };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Prep(e);
            hits.Clear();
            float x = 6;
            var plan = ctl.Plan;
            for (int i = 0; i < plan.Stages.Count; i++)
            {
                int idx = i;
                string t = $"{i + 1}  {plan.Stages[i].Name}";
                var sz = TextRenderer.MeasureText(t, Theme.Label);
                var r = new RectangleF(x, 5, sz.Width + 16, Height - 10);
                bool on = i == ctl.StageIndex;
                using (var p = Theme.Round(r, 6)) using (var b = new SolidBrush(on ? Theme.Hover : Theme.Rail)) g.FillPath(b, p);
                TextRenderer.DrawText(g, t, on ? Theme.Label : Theme.Body, Rectangle.Round(r), on ? Theme.Fg : Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                hits.Add((r, () => ctl.SelectStage(idx), "Двойной щелчок — переименовать"));
                x = r.Right + 4;
            }
            var add = new RectangleF(x, 5, 24, Height - 10);
            bool full = plan.Stages.Count >= PlanController.MaxStages;
            TextRenderer.DrawText(g, "+", Theme.Title, Rectangle.Round(add), full ? Theme.Faint : Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            hits.Add((add, () => ctl.AddStage(), full ? $"Этапов уже {PlanController.MaxStages} — больше нельзя" : "Новый этап (копия текущего)"));
            x = add.Right + 4;
            if (plan.Stages.Count > 1)
            {
                var del = new RectangleF(x, 5, 24, Height - 10);
                TextRenderer.DrawText(g, "−", Theme.Title, Rectangle.Round(del), Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                hits.Add((del, () => ctl.RemoveStage(), "Удалить этот этап"));
                x = del.Right + 4;
            }
            if (plan.Stages.Count > 1)
            {
                // ▶ проигрывание этапов и скорость
                x += 6;
                var play = new RectangleF(x, 5, 30, Height - 10);
                using (var p = Theme.Round(play, 6)) using (var b = new SolidBrush(ctl.Playing ? Theme.Accent : Theme.Hover)) g.FillPath(b, p);
                TextRenderer.DrawText(g, ctl.Playing ? "■" : "▶", Theme.Label, Rectangle.Round(play), Theme.Fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                hits.Add((play, () => ctl.TogglePlay(), ctl.Playing ? "Остановить (пробел)" : "Проиграть этапы по порядку (пробел)"));
                x = play.Right + 4;
                string st = "×" + ctl.PlaySpeed.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                var ssz = TextRenderer.MeasureText(st, Theme.Label);
                var spd = new RectangleF(x, 5, ssz.Width + 12, Height - 10);
                TextRenderer.DrawText(g, st, Theme.Label, Rectangle.Round(spd), Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                hits.Add((spd, () => ctl.CyclePlaySpeed(), "Скорость проигрывания"));
                x = spd.Right + 4;
            }
            int want = (int)x + 4;
            if (Width != want) Width = want;
        }

        private int HitAt(Point p) { for (int i = 0; i < hits.Count; i++) if (hits[i].r.Contains(p)) return i; return -1; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = HitAt(e.Location);
            string t = i >= 0 ? hits[i].tip : null;
            if (t != tipShown) { tipShown = t; tip.SetToolTip(this, t); }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int i = HitAt(e.Location);
            if (i >= 0) hits[i].a();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            int i = HitAt(e.Location);
            if (i >= 0 && i < ctl.Plan.Stages.Count)
            {
                var n = PlannerPanel.Prompt(FindForm(), "Название этапа", ctl.Stage.Name);
                if (n != null) ctl.RenameStage(n);
            }
        }
    }

    /// <summary>Counters in the top-right corner of the map.</summary>
    public class CountersBar : FlatControl
    {
        private readonly PlanController ctl;
        public CountersBar(PlanController ctl)
        {
            this.ctl = ctl;
            Height = 34; Width = 200;
            BackColor = Theme.Rail;
            Cursor = Cursors.Default;
            ctl.Changed += () => { if (IsHandleCreated) BeginInvoke(new Action(Invalidate)); };
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Prep(e);
            int players = ctl.CountKind(PlanElementKind.Player), cars = ctl.CountKind(PlanElementKind.Car);
            string t = $"{players} {Plural(players, "метка", "метки", "меток")}  ·  {cars} {Plural(cars, "машина", "машины", "машин")}";
            TextRenderer.DrawText(g, t, Theme.Label, ClientRectangle, Theme.Fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        private static string Plural(int n, string one, string few, string many)
        {
            int m10 = n % 10, m100 = n % 100;
            if (m10 == 1 && m100 != 11) return one;
            if (m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14)) return few;
            return many;
        }
    }
}
