using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CodeWalker.Planner
{
    /// <summary>
    /// "Настройки" popup: a small dark window with tabs. For now one tab, "Слои",
    /// with a switch for every overlay the planner draws (see <see cref="Layers"/>).
    /// </summary>
    /// <summary>Время суток и погода карты: окно настроек не знает о WorldForm, поэтому тот подставляет сюда свои функции.</summary>
    public static class WorldHooks
    {
        public static Func<int> GetMinutes;        // 0..1440
        public static Action<int> SetMinutes;
        public static Func<string[]> Weathers;
        public static Func<string> GetWeather;
        public static Action<string> SetWeather;

        private static readonly Dictionary<string, string> Ru = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "EXTRASUNNY", "Ясно, солнце" }, { "CLEAR", "Ясно" }, { "CLOUDS", "Облачно" }, { "SMOG", "Смог" },
            { "FOGGY", "Туман" }, { "OVERCAST", "Пасмурно" }, { "RAIN", "Дождь" }, { "THUNDER", "Гроза" },
            { "CLEARING", "Проясняется" }, { "NEUTRAL", "Нейтральная" }, { "SNOW", "Снег" }, { "BLIZZARD", "Метель" },
            { "SNOWLIGHT", "Лёгкий снег" }, { "XMAS", "Новогодняя" }, { "HALLOWEEN", "Хэллоуин" },
        };
        public static string Title(string w) => w != null && Ru.TryGetValue(w, out var t) ? t : w;
    }

    public class SettingsPanel : Form
    {
        private const int Pad = 16;
        private const int FormW = 300;

        private static SettingsPanel open;
        private static DateTime closedAt;

        private readonly Segmented tabs;
        private readonly Panel body;
        private readonly List<Panel> pages = new List<Panel>();
        private readonly List<string> pageNames = new List<string>();
        private readonly List<KeyValuePair<string, FlatToggle>> toggles = new List<KeyValuePair<string, FlatToggle>>();
        private Point dragFrom;

        /// <summary>Adds a "Настройки" button to the top bar, to the left of its right-hand buttons.</summary>
        public static void AttachButton(Control bar, Action focusMap)
        {
            var btn = new FlatButton { Text = "Настройки", Width = 100, Top = 7, Anchor = AnchorStyles.Top | AnchorStyles.Right, BackColor = Theme.Rail };
            var right = new List<Control>();
            foreach (Control c in bar.Controls)
                if (c is FlatButton && (c.Anchor & AnchorStyles.Right) != 0) right.Add(c);
            btn.Click += (s, e) => { Toggle(btn, focusMap); };
            bar.Controls.Add(btn);
            EventHandler place = (s, e) =>
            {
                int left = bar.Width - 16;
                foreach (var c in right) left = Math.Min(left, c.Left);
                btn.Left = left - btn.Width - 8;
            };
            bar.Resize += place;
            place(null, EventArgs.Empty);
        }

        private static void Toggle(Control anchor, Action focusMap)
        {
            if (open != null && !open.IsDisposed) { open.Close(); return; }
            // a click on the button first deactivates (and closes) the popup: don't reopen it right away
            if ((DateTime.UtcNow - closedAt).TotalMilliseconds < 250) return;
            var owner = anchor.FindForm();
            open = new SettingsPanel();
            var pt = anchor.PointToScreen(new Point(anchor.Width, anchor.Height + 6));
            var wa = Screen.FromControl(anchor).WorkingArea;
            open.Location = new Point(Math.Max(wa.Left, Math.Min(pt.X - open.Width, wa.Right - open.Width)), Math.Max(wa.Top, Math.Min(pt.Y, wa.Bottom - open.Height)));
            open.FormClosed += (s, e) => focusMap?.Invoke();
            open.Show(owner);
        }

        public SettingsPanel()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            BackColor = Theme.Line; // 1px border around the inner panel
            Padding = new Padding(1);
            Font = Theme.Body;
            ForeColor = Theme.Fg;

            var inner = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            Controls.Add(inner);

            var title = new Label { Text = "Настройки", Font = Theme.Title, ForeColor = Theme.Fg, BackColor = Theme.Bg, AutoSize = true, Left = Pad, Top = 12 };
            var close = new Label { Text = "×", Font = Theme.Label, ForeColor = Theme.Dim, BackColor = Theme.Bg, AutoSize = false, Width = 28, Height = 28, Top = 8, Left = FormW - 2 - 28 - 8, TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand };
            close.Click += (s, e) => Close();
            close.MouseEnter += (s, e) => close.ForeColor = Theme.Fg;
            close.MouseLeave += (s, e) => close.ForeColor = Theme.Dim;
            inner.Controls.Add(title);
            inner.Controls.Add(close);
            foreach (Control c in new Control[] { inner, title })
            {
                c.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) dragFrom = e.Location; };
                c.MouseMove += (s, e) => { if (e.Button == MouseButtons.Left) Location = new Point(Location.X + e.X - dragFrom.X, Location.Y + e.Y - dragFrom.Y); };
            }

            tabs = new Segmented { Left = Pad, Top = 46, Width = FormW - 2 - Pad * 2, Height = 30 };
            tabs.SelectedChanged += ShowPage;
            inner.Controls.Add(tabs);

            body = new Panel { Left = 0, Top = 84, Width = FormW - 2, BackColor = Theme.Bg, AutoScroll = true };
            inner.Controls.Add(body);

            BuildWorldPage();
            BuildLayersPage();
            BuildGraphicsPage();
            BuildCursorPage();

            tabs.Items = pageNames.ToArray();
            tabs.SelectedIndex = 0;
            int h = 0;
            foreach (var p in pages) h = Math.Max(h, p.Height);
            body.Height = h;
            ClientSize = new Size(FormW, body.Bottom + 2 + 8);
            ShowPage(0);

            Layers.Changed += SyncToggles;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Layers.Changed -= SyncToggles;
            if (open == this) { open = null; closedAt = DateTime.UtcNow; }
            base.Dispose(disposing);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            // behaves like a popup: clicking back on the map closes it
            if (!IsDisposed) BeginInvoke(new Action(() => { if (!IsDisposed && !ContainsFocus) Close(); }));
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; return; }
            base.OnKeyDown(e);
        }

        private void ShowPage(int index)
        {
            for (int i = 0; i < pages.Count; i++) pages[i].Visible = i == index;
        }

        // ------------------------------------------------------------------ pages

        private int y;

        private Panel NewPage(string name)
        {
            var p = new Panel { Left = 0, Top = 0, Width = body.Width, BackColor = Theme.Bg };
            body.Controls.Add(p);
            pages.Add(p);
            pageNames.Add(name);
            y = 4;
            return p;
        }

        private void Section(Panel page, string text)
        {
            if (y > 4)
            {
                page.Controls.Add(new Panel { Left = Pad, Top = y + 4, Width = page.Width - Pad * 2, Height = 1, BackColor = Theme.Line });
                y += 14;
            }
            page.Controls.Add(new Label { Text = text, ForeColor = Theme.Dim, Font = Theme.Label, BackColor = Theme.Bg, Left = Pad, Top = y, Width = page.Width - Pad * 2, Height = 18 });
            y += 22;
        }

        private void Row(Panel page, string text, string field)
        {
            var t = new FlatToggle { Text = text, Checked = Layers.Get(field), Left = Pad, Top = y, Width = page.Width - Pad * 2, Height = 28 };
            t.Toggled += on => Layers.Set(field, on);
            page.Controls.Add(t);
            toggles.Add(new KeyValuePair<string, FlatToggle>(field, t));
            y += 30;
        }

        private void BuildWorldPage()
        {
            var p = NewPage("Мир");

            Section(p, "Время суток");
            var slider = new FlatSlider
            {
                Caption = "Время", Minimum = 0, Maximum = 1440, Left = Pad, Top = y, Width = p.Width - Pad * 2,
                Format = v => $"{v / 60 % 24:00}:{v % 60:00}",
                Value = WorldHooks.GetMinutes?.Invoke() ?? 720,
            };
            FlatToggle clock = null;
            slider.ValueChanged += v =>
            {
                if (Prefs.TimeFollowsClock) { Prefs.Set(nameof(Prefs.TimeFollowsClock), false); clock.Checked = false; }
                WorldHooks.SetMinutes?.Invoke(v);
            };
            p.Controls.Add(slider);
            y += 50;
            int bw = (p.Width - Pad * 2 - 3 * 6) / 4;
            int[] presets = { 7 * 60, 12 * 60, 19 * 60, 23 * 60 };
            for (int i = 0; i < presets.Length; i++)
            {
                int m = presets[i];
                var b = new FlatButton { Text = $"{m / 60:00}:00", Left = Pad + i * (bw + 6), Top = y, Width = bw, Height = 28 };
                b.Click += (s, e) =>
                {
                    if (Prefs.TimeFollowsClock) { Prefs.Set(nameof(Prefs.TimeFollowsClock), false); clock.Checked = false; }
                    slider.Value = m; WorldHooks.SetMinutes?.Invoke(m);
                };
                p.Controls.Add(b);
            }
            y += 36;
            clock = new FlatToggle { Text = "Как в моей игре (по часам ПК)", Checked = Prefs.TimeFollowsClock, Left = Pad, Top = y, Width = p.Width - Pad * 2, Height = 28 };
            clock.Toggled += on =>
            {
                Prefs.Set(nameof(Prefs.TimeFollowsClock), on);
                if (on) { var now = DateTime.Now; int m = now.Hour * 60 + now.Minute; slider.Value = m; WorldHooks.SetMinutes?.Invoke(m); clock.Checked = true; Prefs.Set(nameof(Prefs.TimeFollowsClock), true); }
            };
            p.Controls.Add(clock);
            y += 32;
            var rmbTime = new FlatToggle { Text = "Правая кнопка мыши меняет время (солнце)", Checked = Prefs.RightDragTime, Left = Pad, Top = y, Width = p.Width - Pad * 2, Height = 28 };
            rmbTime.Toggled += on => Prefs.Set(nameof(Prefs.RightDragTime), on);
            p.Controls.Add(rmbTime);
            y += 32;

            Section(p, "Погода");
            var names = WorldHooks.Weathers?.Invoke() ?? new string[0];
            if (names.Length == 0)
            {
                p.Controls.Add(new Label { Text = "Погода ещё загружается…", ForeColor = Theme.Faint, Font = Theme.Small, BackColor = Theme.Bg, Left = Pad, Top = y, AutoSize = true });
                y += 26;
            }
            else
            {
                var combo = new ComboBox
                {
                    DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, Left = Pad, Top = y,
                    Width = p.Width - Pad * 2, BackColor = Theme.Raised, ForeColor = Theme.Fg, Font = Theme.Body,
                };
                foreach (var n in names) combo.Items.Add(new KeyValuePair<string, string>(n, WorldHooks.Title(n)));
                combo.DisplayMember = "Value";
                string cur = WorldHooks.GetWeather?.Invoke();
                for (int i = 0; i < names.Length; i++) if (names[i] == cur) combo.SelectedIndex = i;
                combo.SelectedIndexChanged += (s, e) =>
                {
                    if (combo.SelectedItem is KeyValuePair<string, string> kv) WorldHooks.SetWeather?.Invoke(kv.Key);
                };
                p.Controls.Add(combo);
                y += 34;
            }

            Section(p, "Обновления · версия " + Updater.CurrentText);
            PrefToggle(p, "Проверять при запуске", nameof(Prefs.CheckUpdates), Prefs.CheckUpdates);
            var upd = new FlatButton { Text = "Проверить обновления", Left = Pad, Top = y, Width = p.Width - Pad * 2, Height = 28 };
            upd.Click += (s, e) => Updater.CheckManually(this);
            p.Controls.Add(upd);
            y += 34;
            p.Height = y + 4;
        }

        private void BuildLayersPage()
        {
            var p = NewPage("Слои");

            Section(p, "Зоны карты");
            Row(p, "Круги капта", nameof(Layers.CaptZones));
            Row(p, "Сетки и зоны МСЛ", nameof(Layers.Mcl));
            Row(p, "Зоны ВЗЗ", nameof(Layers.Vzz));
            Row(p, "Запретки", nameof(Layers.Forbidden));
            Row(p, "Прострелы", nameof(Layers.Shoot));
            Row(p, "Залазы", nameof(Layers.Climb));
            Row(p, "Спавны", nameof(Layers.Spawns));
            Row(p, "Метки Redux", nameof(Layers.ReduxMarks));

            Section(p, "Элементы плана");
            Row(p, "Игроки", nameof(Layers.Players));
            Row(p, "Сектор стрельбы", nameof(Layers.Sectors));
            Row(p, "Машины", nameof(Layers.Cars));
            Row(p, "Номера", nameof(Layers.Numbers));
            Row(p, "Стрелки и линии", nameof(Layers.Lines));
            Row(p, "Круги", nameof(Layers.Circles));
            Row(p, "Подписи", nameof(Layers.PositionLabels));
            Row(p, "Подписи карты Allegri", nameof(Layers.AllegriLabels));

            p.Height = y + 4;
        }

        private void Slider(Panel p, string caption, int min, int max, int value, Func<int, string> fmt, Action<int> set)
        {
            var s = new FlatSlider { Caption = caption, Minimum = min, Maximum = max, Left = Pad, Top = y, Width = p.Width - Pad * 2, Format = fmt, Value = value };
            s.ValueChanged += set;
            p.Controls.Add(s);
            y += 50;
        }

        private void PrefToggle(Panel p, string text, string field, bool value)
        {
            var t = new FlatToggle { Text = text, Checked = value, Left = Pad, Top = y, Width = p.Width - Pad * 2, Height = 28 };
            t.Toggled += on => Prefs.Set(field, on);
            p.Controls.Add(t);
            y += 30;
        }

        private void BuildGraphicsPage()
        {
            var p = NewPage("Графика");
            Section(p, "Изображение");
            if (GraphicsHooks.GetFov != null)
                Slider(p, "Угол обзора", 40, 110, GraphicsHooks.GetFov(), v => v + "°", v => GraphicsHooks.SetFov?.Invoke(v));
            if (GraphicsHooks.GetDetail != null)
                Slider(p, "Дальность прорисовки", 0, 20, GraphicsHooks.GetDetail(), v => v.ToString(), v => GraphicsHooks.SetDetail?.Invoke(v));
            Section(p, "Эффекты");
            foreach (var it in GraphicsHooks.Items)
            {
                var item = it;
                var t = new FlatToggle { Text = item.Title, Checked = item.Get(), Left = Pad, Top = y, Width = p.Width - Pad * 2, Height = 28 };
                t.Toggled += on => item.Set(on);
                p.Controls.Add(t);
                y += 30;
            }
            p.Controls.Add(new Label { Text = "Если тормозит — выключите тени, траву и HDR.", ForeColor = Theme.Faint, Font = Theme.Small, BackColor = Theme.Bg, Left = Pad, Top = y + 2, AutoSize = true });
            y += 24;
            p.Height = y + 4;
        }

        private void BuildCursorPage()
        {
            var p = NewPage("Курсор");
            Section(p, "Курсор на карте");
            PrefToggle(p, "Кольцо под курсором", nameof(Prefs.CursorShow), Prefs.CursorShow);
            Slider(p, "Размер кольца", 50, 300, Prefs.CursorSize, v => v + " %", v => Prefs.Set(nameof(Prefs.CursorSize), v));

            Section(p, "Тренировка — мышь");
            Slider(p, "Обзор", 20, 300, Prefs.TrainLookSens, v => v + " %", v => Prefs.Set(nameof(Prefs.TrainLookSens), v));
            Slider(p, "В прицеле (ПКМ)", 20, 300, Prefs.TrainAimSens, v => v + " %", v => Prefs.Set(nameof(Prefs.TrainAimSens), v));

            Section(p, "Прицел");
            Slider(p, "Размер прицела", 50, 300, Prefs.CrosshairSize, v => v + " %", v => Prefs.Set(nameof(Prefs.CrosshairSize), v));
            var colors = new Segmented { Left = Pad, Top = y, Width = p.Width - Pad * 2, Height = 30, Items = Prefs.CrosshairNames };
            colors.SelectedIndex = Math.Max(0, Math.Min(Prefs.CrosshairNames.Length - 1, Prefs.CrosshairColor));
            colors.SelectedChanged += i => Prefs.Set(nameof(Prefs.CrosshairColor), i);
            p.Controls.Add(colors);
            y += 38;
            p.Height = y + 4;
        }

        private void SyncToggles()
        {
            if (IsDisposed) return;
            foreach (var kv in toggles) kv.Value.Checked = Layers.Get(kv.Key);
        }
    }
}
