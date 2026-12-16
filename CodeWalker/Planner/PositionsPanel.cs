using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CodeWalker.Planner
{
    /// <summary>
    /// "Позиции Семьи": editor for the position labels of a capt map. Floats over the map to the right of
    /// the planner column, toggled by the "Позиции" button in the top bar.
    /// </summary>
    public class PositionsPanel : Panel
    {
        private const int Pad = 14;
        private const int PanelW = 284;

        private readonly PlanController ctl;
        private readonly PositionLabelStore store;
        private readonly Control leftPanel;
        private readonly int top;
        private readonly Action focusMap;

        private Label stateLabel, hint;
        private ComboBox mapBox;
        private ListBox list;
        private TextBox nameBox;
        private FlatSlider sizeSlider, heightSlider;
        private FlatButton addBtn, delBtn;
        private FlatButton toggleBtn;
        private bool updating;

        public PositionsPanel(PlanController ctl, Control leftPanel, int top, Action focusMap)
        {
            this.ctl = ctl;
            store = ctl.LabelStore;
            this.leftPanel = leftPanel;
            this.top = top;
            this.focusMap = focusMap;

            Visible = false;
            BackColor = Theme.Bg;
            Width = PanelW;
            Height = 660;
            Top = top;
            DoubleBuffered = true;
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Bottom;

            Build();
            store.Changed += OnStoreChanged;
            if (leftPanel != null) leftPanel.VisibleChanged += (s, e) => Place();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) store.Changed -= OnStoreChanged;
            base.Dispose(disposing);
        }

        /// <summary>Adds a "Позиции" button to the top bar, to the left of the right-hand buttons already there.</summary>
        public void AttachButton(Control bar)
        {
            var btn = new FlatButton { Text = "Позиции", Width = 92, Top = 7, Anchor = AnchorStyles.Top | AnchorStyles.Right, BackColor = Theme.Rail };
            var right = new List<Control>();
            foreach (Control c in bar.Controls)
                if (c is FlatButton && (c.Anchor & AnchorStyles.Right) != 0) right.Add(c);
            btn.Click += (s, e) => Toggle();
            bar.Controls.Add(btn);
            EventHandler place = (s, e) =>
            {
                int left = bar.Width - 16;
                foreach (var c in right) left = Math.Min(left, c.Left);
                btn.Left = left - btn.Width - 8;
            };
            bar.Resize += place;
            place(null, EventArgs.Empty);
            toggleBtn = btn;
        }

        public void Toggle()
        {
            if (Visible) Close();
            else Open();
        }

        public void Open()
        {
            string map = ctl.ActiveMode == MapLocations.Modes[0] && !string.IsNullOrEmpty(ctl.ActiveMap) ? ctl.ActiveMap : store.EditMap;
            if (string.IsNullOrEmpty(map) && MapLocations.Lists[0].Length > 0) map = MapLocations.Lists[0][0].Name;
            lock (store.Sync) { store.EditMap = map; store.Selected = null; store.PanelOpen = true; }
            Place();
            Visible = true;
            BringToFront();
            RefreshAll();
            if (toggleBtn != null) { toggleBtn.Active = true; toggleBtn.Invalidate(); }
        }

        public void Close()
        {
            lock (store.Sync) { store.PanelOpen = false; store.Selected = null; }
            Visible = false;
            if (toggleBtn != null) { toggleBtn.Active = false; toggleBtn.Invalidate(); }
            focusMap();
        }

        private void Place()
        {
            Left = (leftPanel != null && leftPanel.Visible ? leftPanel.Width : 0) + 12;
            if (Parent != null) Height = Math.Max(520, Parent.ClientSize.Height - top - 12);
        }

        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);
            Place();
        }

        // ------------------------------------------------------------------ layout

        private int W => PanelW - Pad * 2;

        private T At<T>(T c, int y, int h, AnchorStyles anchor) where T : Control
        {
            c.Left = Pad; c.Top = y; c.Width = W; c.Height = h;
            c.Anchor = anchor | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(c);
            return c;
        }

        private void Build()
        {
            var T = AnchorStyles.Top;
            var B = AnchorStyles.Bottom;
            int y = 12;

            var title = At(new Label { Text = "Позиции Семьи", ForeColor = Theme.Fg, Font = Theme.Title, BackColor = Theme.Bg }, y, 24, T);
            title.Width = W - 28;
            var close = new Label { Text = "✕", ForeColor = Theme.Dim, Font = Theme.Title, BackColor = Theme.Bg, Cursor = Cursors.Hand, TextAlign = ContentAlignment.MiddleCenter, Width = 24, Height = 24, Top = y, Left = PanelW - Pad - 24, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            close.Click += (s, e) => Close();
            Controls.Add(close);
            y += 24;
            stateLabel = At(new Label { ForeColor = Theme.Faint, Font = Theme.Small, BackColor = Theme.Bg }, y, 16, T);
            y += 16 + 10;

            At(new Label { Text = "Карта капта", ForeColor = Theme.Dim, Font = Theme.Label, BackColor = Theme.Bg }, y, 18, T);
            y += 20;
            mapBox = At(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Raised, ForeColor = Theme.Fg, Font = Theme.Body }, y, 28, T);
            foreach (var l in MapLocations.Lists[0]) mapBox.Items.Add(l.Name);
            mapBox.SelectedIndexChanged += (s, e) =>
            {
                if (updating || mapBox.SelectedIndex < 0) return;
                lock (store.Sync) { store.EditMap = (string)mapBox.SelectedItem; store.Selected = null; }
                RefreshAll();
            };
            y += 28 + 10;

            // everything below the list hangs from the bottom edge, the list takes the rest
            int by = Height - Pad - 30;
            var restore = At(new FlatButton { Text = "Вернуть общие" }, by, 30, B);
            restore.Width = (W - 8) / 2;
            restore.Click += (s, e) =>
            {
                var map = store.EditMap;
                if (string.IsNullOrEmpty(map)) return;
                if (MessageBox.Show(FindForm(), "Вернуть общие подписи для карты «" + map + "»? Ваши правки этой карты пропадут после сохранения.",
                    "Позиции", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                store.RestoreDefaults(map);
            };
            var save = At(new FlatButton { Text = "Сохранить", Primary = true }, by, 30, B);
            save.Width = (W - 8) / 2;
            save.Left = Pad + W - save.Width;
            save.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            save.Click += (s, e) =>
            {
                try { store.Save(); }
                catch (Exception ex) { MessageBox.Show(FindForm(), "Не удалось сохранить подписи:\n" + ex.Message, "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            };

            by -= 12 + 1;
            At(new Panel { BackColor = Theme.Line }, by, 1, B);
            by -= 10 + 32;
            hint = At(new Label { Text = "Щелчок по карте — переставить выбранную подпись.\n↑ / ↓ — выбор в списке.", ForeColor = Theme.Faint, Font = Theme.Small, BackColor = Theme.Bg }, by, 32, B);
            by -= 4 + 44;
            heightSlider = At(new FlatSlider { Caption = "Высота над землёй", Minimum = 0, Maximum = 40, Format = v => v + " м" }, by, 44, B);
            heightSlider.ValueChanged += v => EditSelected(p => p.Height = v);
            by -= 4 + 44;
            sizeSlider = At(new FlatSlider { Caption = "Размер надписи", Minimum = 10, Maximum = 40, Format = v => v + " px" }, by, 44, B);
            sizeSlider.ValueChanged += v => EditSelected(p => p.Size = v);
            by -= 8 + 24;
            nameBox = At(new TextBox { BackColor = Theme.Raised, ForeColor = Theme.Fg, BorderStyle = BorderStyle.FixedSingle, Font = Theme.Body, CharacterCasing = CharacterCasing.Upper }, by, 24, B);
            nameBox.TextChanged += (s, e) => EditSelected(p => p.Name = nameBox.Text);
            nameBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; list.Focus(); } };
            by -= 2 + 18;
            At(new Label { Text = "Название", ForeColor = Theme.Dim, Font = Theme.Label, BackColor = Theme.Bg }, by, 18, B);
            by -= 12 + 1;
            At(new Panel { BackColor = Theme.Line }, by, 1, B);

            by -= 10 + 30;
            addBtn = At(new FlatButton { Text = "+ Добавить" }, by, 30, B);
            addBtn.Width = (W - 8) / 2;
            addBtn.Click += (s, e) => { ctl.AddLabelAtView(); };
            delBtn = At(new DangerButton { Text = "Удалить" }, by, 30, B);
            delBtn.Width = (W - 8) / 2;
            delBtn.Left = Pad + W - delBtn.Width;
            delBtn.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            delBtn.Click += (s, e) => { store.Remove(store.EditMap, store.Selected); list.Focus(); };

            by -= 8;
            list = At(new ListBox
            {
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 26,
                BackColor = Theme.Raised,
                ForeColor = Theme.Fg,
                BorderStyle = BorderStyle.None,
                IntegralHeight = false,
                Font = Theme.Body,
            }, y, Math.Max(60, by - y), T | B);
            list.DrawItem += DrawRow;
            list.SelectedIndexChanged += (s, e) =>
            {
                if (updating) return;
                var labels = store.Get(store.EditMap);
                lock (store.Sync)
                    store.Selected = labels != null && list.SelectedIndex >= 0 && list.SelectedIndex < labels.Count ? labels[list.SelectedIndex] : null;
                RefreshEditor();
            };
        }

        private void DrawRow(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= list.Items.Count) return;
            var g = e.Graphics;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(sel ? Theme.Accent : Theme.Raised)) g.FillRectangle(b, e.Bounds);
            var item = list.Items[e.Index] as Row;
            if (item == null) return;
            var r = new Rectangle(e.Bounds.X + 10, e.Bounds.Y, e.Bounds.Width - 20, e.Bounds.Height);
            string meta = item.Meta;
            var metaSize = TextRenderer.MeasureText(meta, Theme.Small);
            TextRenderer.DrawText(g, item.Name, Theme.Label, new Rectangle(r.X, r.Y, r.Width - metaSize.Width - 8, r.Height), sel ? Color.White : Theme.Fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, meta, Theme.Small, r, sel ? Color.White : Theme.Dim, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        }

        private class Row
        {
            public string Name, Meta;
            public override string ToString() => Name;
        }

        // ------------------------------------------------------------------ editing

        private void EditSelected(Action<PositionLabel> edit)
        {
            if (updating) return;
            var map = store.EditMap;
            lock (store.Sync)
            {
                if (store.Selected == null) return;
                edit(store.Selected);
            }
            store.MarkEdited(map);
        }

        private void OnStoreChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) BeginInvoke(new Action(RefreshAll));
            else RefreshAll();
        }

        private void RefreshAll()
        {
            if (!Visible && !store.PanelOpen) { RefreshState(); return; }
            updating = true;
            try
            {
                int mi = mapBox.Items.IndexOf(store.EditMap ?? "");
                if (mapBox.SelectedIndex != mi) mapBox.SelectedIndex = mi;

                var labels = store.Get(store.EditMap);
                var rows = new List<Row>();
                int selIndex = -1;
                lock (store.Sync)
                {
                    if (labels != null)
                        for (int i = 0; i < labels.Count; i++)
                        {
                            var p = labels[i];
                            rows.Add(new Row { Name = string.IsNullOrWhiteSpace(p.Name) ? "—" : p.Name.ToUpperInvariant(), Meta = $"{Math.Round(p.Size)} px · {Math.Round(p.Height)} м" });
                            if (p == store.Selected) selIndex = i;
                        }
                }
                bool same = rows.Count == list.Items.Count;
                if (same)
                {
                    // update in place so the list keeps its scroll position
                    for (int i = 0; i < rows.Count; i++)
                    {
                        var old = (Row)list.Items[i];
                        if (old.Name != rows[i].Name || old.Meta != rows[i].Meta) { old.Name = rows[i].Name; old.Meta = rows[i].Meta; }
                    }
                    list.Invalidate();
                }
                else
                {
                    list.BeginUpdate();
                    list.Items.Clear();
                    foreach (var r in rows) list.Items.Add(r);
                    list.EndUpdate();
                }
                if (list.SelectedIndex != selIndex) list.SelectedIndex = selIndex;
            }
            finally { updating = false; }
            RefreshEditor();
            RefreshState();
        }

        private void RefreshEditor()
        {
            updating = true;
            try
            {
                PositionLabel p;
                lock (store.Sync) p = store.Selected;
                bool has = p != null;
                nameBox.Enabled = has;
                sizeSlider.Enabled = has;
                heightSlider.Enabled = has;
                delBtn.Enabled = has;
                addBtn.Enabled = !string.IsNullOrEmpty(store.EditMap);
                if (has)
                {
                    var n = (p.Name ?? "").ToUpperInvariant();
                    if (nameBox.Text != n) nameBox.Text = n;
                    sizeSlider.Value = (int)Math.Round(p.Size);
                    heightSlider.Value = (int)Math.Round(p.Height);
                }
                else if (nameBox.Text.Length > 0) nameBox.Text = "";
                sizeSlider.Invalidate();
                heightSlider.Invalidate();
            }
            finally { updating = false; }
        }

        private void RefreshState()
        {
            stateLabel.Text = store.Dirty ? "не сохранено" : "сохранено";
        }

        /// <summary>Red "Удалить" button.</summary>
        private class DangerButton : FlatButton
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = Prep(e);
                var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
                Color fill = !Enabled ? Theme.Raised : pressed ? Color.FromArgb(150, 36, 36) : hot ? Color.FromArgb(214, 64, 64) : Color.FromArgb(190, 48, 48);
                using (var p = Theme.Round(r, 6)) using (var b = new SolidBrush(fill)) g.FillPath(b, p);
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, Enabled ? Color.White : Theme.Faint,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }
    }
}
